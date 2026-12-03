using Hexa.Models;
using Microsoft.UI.Dispatching;

namespace Hexa.Services;

public sealed class TabEventArgs(NavigationState tab, int index) : EventArgs
{
    public NavigationState Tab { get; } = tab;
    public int Index { get; } = index;
}

public sealed class TabChangedEventArgs(NavigationState tab, string? selectPath) : EventArgs
{
    public NavigationState Tab { get; } = tab;
    public string? SelectPath { get; } = selectPath;
}

public sealed class TabErrorEventArgs(NavigationState tab, string message) : EventArgs
{
    public NavigationState Tab { get; } = tab;
    public string Message { get; } = message;
}

/// <summary>
/// 全モニターのウィンドウで共有するタブの組。タブの追加・閉じる・各タブのフォルダーは全ウィンドウで同じになる。
/// どのタブを選んで見ているかは、各ウィンドウが自分で持つ。UI スレッドからだけ使う。
/// </summary>
public sealed class TabSet
{
    public static TabSet Instance { get; } = new();

    readonly List<NavigationState> _tabs = [];
    DispatcherQueue? _dispatcher;

    public IReadOnlyList<NavigationState> Tabs => _tabs;
    public IReadOnlyList<FileEntry> Drives { get; private set; } = [];

    /// <summary>どこかのウィンドウで最後に選ばれたタブ。新しく作るウィンドウはこれを選ぶ。</summary>
    public NavigationState? LastActive { get; set; }

    public event EventHandler<TabEventArgs>? TabAdded;
    public event EventHandler<TabEventArgs>? TabRemoved;
    public event EventHandler<TabChangedEventArgs>? TabChanged;
    public event EventHandler<TabErrorEventArgs>? TabError;
    public event EventHandler? DrivesChanged;

    public void Initialize(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _ = ReloadDrivesAsync();
    }

    /// <summary>新しいタブを index の位置 (省略時は末尾) に作る。まだ何も開いていない (呼び出し側で移動する)。</summary>
    public NavigationState Create(int? index = null)
    {
        var tab = new NavigationState(this, _dispatcher ?? throw new InvalidOperationException("TabSet が初期化されていません"));
        tab.Changed += (_, e) => TabChanged?.Invoke(this, new TabChangedEventArgs(tab, e.SelectPath));
        tab.ErrorOccurred += (_, message) => TabError?.Invoke(this, new TabErrorEventArgs(tab, message));

        int at = Math.Clamp(index ?? _tabs.Count, 0, _tabs.Count);
        _tabs.Insert(at, tab);
        TabAdded?.Invoke(this, new TabEventArgs(tab, at));
        return tab;
    }

    /// <summary>新しいタブを作って path を開く。開けなければホームを開く。</summary>
    public async Task<NavigationState> AddAsync(string path, int? index = null)
    {
        var tab = Create(index);
        await OpenOrHomeAsync(tab, path);
        return tab;
    }

    public static async Task OpenOrHomeAsync(NavigationState tab, string path)
    {
        if (!await tab.NavigateAsync(path) && path.Length > 0)
        {
            await tab.NavigateAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
    }

    /// <summary>タブを閉じる。最後の 1 つは閉じない。</summary>
    public bool Remove(NavigationState tab)
    {
        if (_tabs.Count <= 1) return false;
        int index = _tabs.IndexOf(tab);
        if (index < 0) return false;
        _tabs.RemoveAt(index);
        if (LastActive == tab) LastActive = _tabs[Math.Min(index, _tabs.Count - 1)];
        TabRemoved?.Invoke(this, new TabEventArgs(tab, index));
        tab.Dispose();
        SaveTabs();
        return true;
    }

    public void SaveTabs()
    {
        SettingsStore.Current.Tabs = _tabs.Select(t => t.CurrentPath).ToList();
    }

    internal void SetDrives(IReadOnlyList<FileEntry> drives)
    {
        Drives = drives;
        DrivesChanged?.Invoke(this, EventArgs.Empty);
    }

    async Task ReloadDrivesAsync()
    {
        try
        {
            // ネットワーク ドライブなどは応答に何十秒もかかることがあるので、先に名前だけを出し、詳しい情報は後で埋める
            SetDrives(await Task.Run(() => DriveInfo.GetDrives().Select(d => FileEntry.FromDrive(d, queryDetails: false)).ToList()));
            SetDrives(await Task.Run(ListDrives));
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    internal static IReadOnlyList<FileEntry> ListDrives() =>
        DriveInfo.GetDrives().Select(d => FileEntry.FromDrive(d)).ToList();
}
