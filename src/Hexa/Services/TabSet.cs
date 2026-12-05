using Hexa.Models;
using Microsoft.UI.Dispatching;

namespace Hexa.Services;

public sealed class TabEventArgs(TabState tab, int index) : EventArgs
{
    public TabState Tab { get; } = tab;
    public int Index { get; } = index;
}

public sealed class PaneChangedEventArgs(TabState tab, NavigationState pane, string? selectPath, bool folderChanged) : EventArgs
{
    public TabState Tab { get; } = tab;
    public NavigationState Pane { get; } = pane;
    public string? SelectPath { get; } = selectPath;
    /// <summary>別のフォルダーへ移った (同じフォルダーの読み直しなら false)。</summary>
    public bool FolderChanged { get; } = folderChanged;
}

public sealed class PaneErrorEventArgs(TabState tab, NavigationState pane, string message) : EventArgs
{
    public TabState Tab { get; } = tab;
    public NavigationState Pane { get; } = pane;
    public string Message { get; } = message;
}

/// <summary>
/// 全モニターのウィンドウで共有するタブの組。タブの追加・閉じる・各タブの区画 (分割) とフォルダーは全ウィンドウで同じになる。
/// どのタブ・どの区画を選んで見ているかは、各ウィンドウが自分で持つ。UI スレッドからだけ使う。
/// </summary>
public sealed class TabSet
{
    public static TabSet Instance { get; } = new();

    readonly List<TabState> _tabs = [];
    /// <summary>区画がどのタブにあるか (区画のイベントをタブのイベントにするため)。</summary>
    readonly Dictionary<NavigationState, TabState> _owners = [];
    DispatcherQueue? _dispatcher;

    public IReadOnlyList<TabState> Tabs => _tabs;
    public IReadOnlyList<FileEntry> Drives { get; private set; } = [];

    /// <summary>どこかのウィンドウで最後に選ばれたタブ。新しく作るウィンドウはこれを選ぶ。</summary>
    public TabState? LastActive { get; set; }

    public event EventHandler<TabEventArgs>? TabAdded;
    public event EventHandler<TabEventArgs>? TabRemoved;
    /// <summary>区画のフォルダー (か、その中身) が変わった。</summary>
    public event EventHandler<PaneChangedEventArgs>? PaneChanged;
    public event EventHandler<PaneErrorEventArgs>? PaneError;
    /// <summary>タブの区画の組・並び・大きさの比が変わった。</summary>
    public event EventHandler<TabState>? LayoutChanged;
    public event EventHandler? DrivesChanged;
    /// <summary>タブの並びが変わった (どこかのウィンドウでタブをドラッグして並べ替えた)。</summary>
    public event EventHandler? TabsReordered;
    /// <summary>タブの固定が変わった (タブの見た目を変える)。</summary>
    public event EventHandler<TabState>? TabChanged;

    /// <summary>閉じたタブ (新しいものが後ろ)。Ctrl+Shift+T で開き直す。区画の並びごと覚える。</summary>
    readonly List<(TabLayoutSetting Setting, int Index)> _closed = [];
    const int MaxClosed = 25;

    public bool CanReopenClosed => _closed.Count > 0;

    public void Initialize(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _ = ReloadDrivesAsync();

        // USB メモリの抜き差しやネットワーク ドライブの割り当てに合わせて、ドライブの一覧を読み直す。
        // ドライブ文字の組 (GetLogicalDrives) を見るだけなので、数秒おきに調べても軽い。
        _driveMask = Native.Win32.GetLogicalDrives();
        var timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += (_, _) =>
        {
            uint mask = Native.Win32.GetLogicalDrives();
            if (mask == _driveMask) return;
            _driveMask = mask;
            ReloadDrives();
        };
        timer.Start();
    }

    uint _driveMask;

    /// <summary>すべてのタブのすべての区画。</summary>
    public IEnumerable<NavigationState> AllPanes => _tabs.SelectMany(t => t.Panes);

    public TabState? OwnerOf(NavigationState pane) => _owners.GetValueOrDefault(pane);

    /// <summary>ドライブの一覧を読み直す。PC を開いている区画も読み直す。</summary>
    public void ReloadDrives()
    {
        _ = ReloadDrivesAsync();
        foreach (var pane in AllPanes.Where(t => t.IsComputer).ToList()) _ = pane.RefreshAsync();
    }

    /// <summary>root のドライブの中を開いている区画を、PC へ移す (取り出しやフォーマットの前に、Hexa がつかんでいるのを離す)。</summary>
    public async Task LeaveDriveAsync(string root)
    {
        foreach (var pane in AllPanes.ToList())
        {
            if (pane.CurrentPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) await pane.NavigateAsync(NavigationState.ComputerPath);
        }
    }

    NavigationState CreatePane()
    {
        var pane = new NavigationState(this, _dispatcher ?? throw new InvalidOperationException("TabSet が初期化されていません"));
        pane.Changed += (_, e) =>
        {
            if (e.FolderChanged && !pane.IsVirtual) SettingsStore.AddRecentFolder(pane.CurrentPath);

            if (_owners.TryGetValue(pane, out var tab)) PaneChanged?.Invoke(this, new PaneChangedEventArgs(tab, pane, e.SelectPath, e.FolderChanged));
        };
        pane.ErrorOccurred += (_, message) =>
        {
            if (_owners.TryGetValue(pane, out var tab)) PaneError?.Invoke(this, new PaneErrorEventArgs(tab, pane, message));
        };
        return pane;
    }

    /// <summary>新しいタブを index の位置 (省略時は末尾) に作る。まだ何も開いていない (呼び出し側で移動する)。</summary>
    public TabState Create(int? index = null)
    {
        var pane = CreatePane();
        var tab = new TabState(pane);
        _owners[pane] = tab;
        Insert(tab, index);
        return tab;
    }

    void Insert(TabState tab, int? index)
    {
        // 固定したタブは先頭のまとまりに、固定していないタブはその後ろに置く
        int pinnedCount = _tabs.Count(t => t.IsPinned);
        int at = Math.Clamp(index ?? _tabs.Count, 0, _tabs.Count);
        at = tab.IsPinned ? Math.Min(at, pinnedCount) : Math.Max(at, pinnedCount);
        _tabs.Insert(at, tab);
        TabAdded?.Invoke(this, new TabEventArgs(tab, at));
    }

    /// <summary>新しいタブを作って path を開く。開けなければホームを開く。</summary>
    public async Task<TabState> AddAsync(string path, int? index = null)
    {
        var tab = Create(index);
        await OpenOrHomeAsync(tab.Primary, path);
        return tab;
    }

    /// <summary>保存した分割ごとタブを作り直す (起動時・閉じたタブを開き直すとき・複製)。index を省くと末尾。</summary>
    public async Task<TabState> RestoreAsync(TabLayoutSetting setting, int? index = null)
    {
        var paths = setting.Panes.Take(TabState.MaxPanes).ToList();
        if (paths.Count == 0) paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var panes = paths.Select(_ => CreatePane()).ToList();
        var tab = new TabState(TabState.BuildRoot(setting.Layout, panes)) { IsPinned = setting.Pinned };
        foreach (var pane in panes) _owners[pane] = tab;
        Insert(tab, index);
        for (int i = 0; i < panes.Count; i++) await OpenOrHomeAsync(panes[i], paths[i]);
        return tab;
    }

    /// <summary>最後に閉じたタブを、閉じた位置に開き直す。なければ null。</summary>
    public async Task<TabState?> ReopenClosedAsync()
    {
        if (_closed.Count == 0) return null;
        var (setting, index) = _closed[^1];
        _closed.RemoveAt(_closed.Count - 1);
        var tab = await RestoreAsync(setting, index);
        SaveTabs();
        return tab;
    }

    /// <summary>タブを (区画の並びごと) 複製して、すぐ右に置く。履歴は引き継がない。</summary>
    public async Task<TabState> DuplicateAsync(TabState tab)
    {
        var setting = tab.ToSetting();
        setting.Pinned = false;
        var created = await RestoreAsync(setting, _tabs.IndexOf(tab) + 1);
        SaveTabs();
        return created;
    }

    /// <summary>タブを固定する / 外す。固定したタブは先頭のまとまりへ動かす。</summary>
    public void SetPinned(TabState tab, bool pinned)
    {
        if (tab.IsPinned == pinned || !_tabs.Contains(tab)) return;
        tab.IsPinned = pinned;
        var order = _tabs.ToList();
        order.Remove(tab);
        int pinnedCount = order.Count(t => t.IsPinned);
        // 固定したタブは固定のまとまりの末尾へ、外したタブは固定していないまとまりの先頭へ
        order.Insert(pinnedCount, tab);
        TabChanged?.Invoke(this, tab);
        ApplyOrder(order);
        SaveTabs();
    }

    public static async Task OpenOrHomeAsync(NavigationState pane, string path)
    {
        if (!await pane.NavigateAsync(path) && path.Length > 0)
        {
            await pane.NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
    }

    /// <summary>タブを閉じる。最後の 1 つは閉じない。閉じたタブは Ctrl+Shift+T で開き直せるよう覚える。</summary>
    public bool Remove(TabState tab)
    {
        if (_tabs.Count <= 1) return false;
        int index = _tabs.IndexOf(tab);
        if (index < 0) return false;
        _closed.Add((tab.ToSetting(), index));
        if (_closed.Count > MaxClosed) _closed.RemoveAt(0);
        _tabs.RemoveAt(index);
        if (LastActive == tab) LastActive = _tabs[Math.Min(index, _tabs.Count - 1)];
        foreach (var pane in tab.Panes) _owners.Remove(pane);
        TabRemoved?.Invoke(this, new TabEventArgs(tab, index));
        foreach (var pane in tab.Panes) pane.Dispose();
        SaveTabs();
        return true;
    }

    /// <summary>
    /// タブを order の並びにする。order は今のタブを並べ替えたものでなければならない。
    /// 固定したタブは先頭のまとまりから出さない (ドラッグで動かしても、まとまりの中に戻す)。
    /// </summary>
    public void Reorder(IReadOnlyList<TabState> order)
    {
        if (order.Count != _tabs.Count || !order.All(_tabs.Contains)) return;
        var fixedOrder = order.Where(t => t.IsPinned).Concat(order.Where(t => !t.IsPinned)).ToList();
        if (fixedOrder.SequenceEqual(_tabs))
        {
            // 並びは前と同じでも、ドラッグしたウィンドウの見た目を戻させる
            if (!fixedOrder.SequenceEqual(order)) TabsReordered?.Invoke(this, EventArgs.Empty);
            return;
        }
        ApplyOrder(fixedOrder);
        SaveTabs();
    }

    void ApplyOrder(List<TabState> order)
    {
        _tabs.Clear();
        _tabs.AddRange(order);
        TabsReordered?.Invoke(this, EventArgs.Empty);
    }

    // ---- 区画 (分割) ----

    /// <summary>
    /// タブに区画を足して path を開く (4 つまで)。target を渡すと、その区画の side 側に足す。足せなければ null。
    /// </summary>
    public async Task<NavigationState?> AddPaneAsync(TabState tab, string path, NavigationState? target = null, DropSide side = DropSide.Right)
    {
        if (!tab.CanAddPane || !_tabs.Contains(tab)) return null;
        var pane = CreatePane();
        _owners[pane] = tab;
        tab.Add(pane, target, side);
        LayoutChanged?.Invoke(this, tab);
        await OpenOrHomeAsync(pane, path);
        SaveTabs();
        return pane;
    }

    /// <summary>区画を閉じる。タブの最後の区画は閉じない。</summary>
    public bool RemovePane(TabState tab, NavigationState pane)
    {
        if (!tab.Remove(pane)) return false;
        _owners.Remove(pane);
        LayoutChanged?.Invoke(this, tab);
        pane.Dispose();
        SaveTabs();
        return true;
    }

    /// <summary>区画をタブから外して、すぐ右の新しいタブにする (フォルダーと履歴はそのまま)。</summary>
    public TabState? DetachPane(TabState tab, NavigationState pane)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0 || !tab.Remove(pane)) return null;
        var created = new TabState(pane);
        _owners[pane] = created;
        // 先に新しいタブを知らせる (区画の表示を、閉じたものとして捨てないように)
        Insert(created, index + 1);
        LayoutChanged?.Invoke(this, tab);
        SaveTabs();
        return created;
    }

    public void MovePane(TabState tab, NavigationState pane, NavigationState target, DropSide side)
    {
        if (!tab.Move(pane, target, side)) return;
        LayoutChanged?.Invoke(this, tab);
        SaveTabs();
    }

    public void ApplyPreset(TabState tab, LayoutPreset preset)
    {
        tab.ApplyPreset(preset);
        LayoutChanged?.Invoke(this, tab);
        SaveTabs();
    }

    public void EqualizePanes(TabState tab)
    {
        tab.EqualizeWeights();
        LayoutChanged?.Invoke(this, tab);
        SaveTabs();
    }

    /// <summary>境目のドラッグで変えた大きさの比を、全ウィンドウにそろえる。</summary>
    public void SetWeights(TabState tab, PaneNode split, IReadOnlyList<double> weights)
    {
        TabState.SetWeights(split, weights);
        LayoutChanged?.Invoke(this, tab);
        SaveTabs();
    }

    /// <summary>すべての区画を読み直す (隠しファイルの表示や色を切り替えたときなど。行も作り直す)。</summary>
    public void RefreshAll()
    {
        foreach (var pane in AllPanes.ToList()) _ = pane.RefreshAsync(force: true);
    }

    public void SaveTabs()
    {
        // 古い版でも読めるよう、タブごとの最初の区画のフォルダーも残す
        SettingsStore.Current.Tabs = _tabs.Select(t => t.Primary.CurrentPath).ToList();
        SettingsStore.Current.TabLayouts = _tabs.Select(t => t.ToSetting()).ToList();
    }

    internal void SetDrives(IReadOnlyList<FileEntry> drives)
    {
        // 同じ内容なら知らせない (左側の一覧を作り直さない)
        if (drives.Count == Drives.Count && drives.Zip(Drives).All(p => p.First.SameContent(p.Second))) return;
        Drives = drives;
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    async Task ReloadDrivesAsync()
    {
        try
        {
            // ネットワーク ドライブなどは応答に何十秒もかかることがあるので、先に名前だけを出し、詳しい情報は後で埋める
            // 前から知っているドライブは、前の詳しい情報のまま出しておく (容量の表示が一度消えないように)
            var infos = await Task.Run(DriveInfo.GetDrives);
            var known = Drives.GroupBy(d => d.FullPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var shown = infos.Select(d => known.GetValueOrDefault(d.Name) ?? FileEntry.FromDrive(d, queryDetails: false)).ToList();
            SetDrives(shown);
            // ドライブごとに問い合わせ、遅いドライブ (切れたネットワーク ドライブなど) を待たずに、答えたものから容量を出す
            var details = infos.Select(d => Task.Run(() => FileEntry.FromDrive(d))).ToArray();
            List<FileEntry> Merge() => shown.Select((entry, i) => details[i].IsCompletedSuccessfully ? details[i].Result : entry).ToList();
            await Task.WhenAny(Task.WhenAll(details), Task.Delay(1500));
            SetDrives(Merge());
            if (details.All(t => t.IsCompleted)) return;
            await Task.WhenAll(details);
            SetDrives(Merge());
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    internal static IReadOnlyList<FileEntry> ListDrives() =>
        DriveInfo.GetDrives().Select(d => FileEntry.FromDrive(d)).ToList();
}
