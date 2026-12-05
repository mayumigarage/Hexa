using Hexa.Models;
using Microsoft.UI.Dispatching;

namespace Hexa.Services;

public sealed class NavigationChangedEventArgs(string? selectPath, bool folderChanged) : EventArgs
{
    /// <summary>移動後に選択しておく項目 (「上へ」で元のフォルダーを選ぶ など)。</summary>
    public string? SelectPath { get; } = selectPath;
    /// <summary>別のフォルダーへ移った (同じフォルダーの読み直しなら false)。</summary>
    public bool FolderChanged { get; } = folderChanged;
}

/// <summary>
/// 1 つの区画 (タブ、またはタブを分割した 1 つ) が開いているフォルダー。タブの組は全ウィンドウで共有するので、これも全ウィンドウで共有する。
/// 一覧の読み込み・履歴・フォルダーの変更監視をここで一度だけ行い、各ウィンドウは Changed を受けて表示する。
/// UI スレッドからだけ使う。
/// </summary>
public sealed class NavigationState : IDisposable
{
    /// <summary>ドライブ一覧 (PC) を表す特別なパス。</summary>
    public const string ComputerPath = "";

    /// <summary>ごみ箱を表す特別なパス (Explorer のアドレス バーにも入れられる書き方)。</summary>
    public const string RecycleBinPath = "shell:RecycleBinFolder";
    public const string RecycleBinName = "ごみ箱";

    /// <summary>サブフォルダーまで名前で探した結果を表すパスの頭 (Explorer の検索と同じ書き方。Explorer のアドレス バーにも入れられる)。</summary>
    public const string SearchPrefix = "search-ms:";
    /// <summary>検索で出す項目の数の上限。</summary>
    public const int MaxSearchResults = 3000;

    enum HistoryMode { None, Push, Back, Forward }

    readonly TabSet _owner;
    readonly List<string> _back = [];
    readonly List<string> _forward = [];
    readonly DispatcherQueue _dispatcher;
    readonly DispatcherQueueTimer _refreshTimer;
    FileSystemWatcher? _watcher;
    /// <summary>ごみ箱を開いている間、中身が変わったかを見る (ごみ箱は FileSystemWatcher で見られない)。</summary>
    DispatcherQueueTimer? _binTimer;
    (long, long) _binState;
    int _loadVersion;
    CancellationTokenSource? _loadCts;
    bool _hasLoaded;
    bool _disposed;

    public string CurrentPath { get; private set; } = ComputerPath;
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    public bool IsComputer => CurrentPath.Length == 0;
    public bool IsRecycleBin => IsRecycleBinPath(CurrentPath);
    /// <summary>サブフォルダーまで探した結果 (SearchRoot の下で、名前が SearchQuery に合うもの)。</summary>
    public bool IsSearch => TryParseSearch(CurrentPath, out _, out _);
    public string SearchRoot => TryParseSearch(CurrentPath, out var root, out _) ? root : "";
    public string SearchQuery => TryParseSearch(CurrentPath, out _, out var query) ? query : "";
    /// <summary>シェルの場所 (スマホ・ネットワーク・ライブラリ・ギャラリー・ホーム・ZIP の中など)。</summary>
    public bool IsShell => ShellFolders.IsShellPath(CurrentPath);
    /// <summary>ファイル システムのフォルダーではない場所 (PC・ごみ箱・検索結果・シェルの場所)。ファイルを作る・貼り付けるなどはできない。</summary>
    public bool IsVirtual => IsComputer || IsRecycleBin || IsSearch || IsShell;
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    /// <summary>検索結果の「上へ」は、探したフォルダーへ戻る。</summary>
    public bool CanGoUp => !IsComputer && !IsRecycleBin;
    public string DisplayPath => IsComputer ? "PC" : IsRecycleBin ? RecycleBinName
        : IsShell ? ShellFolders.AddressOf(CurrentPath) ?? ShellFolders.ToParsing(CurrentPath)
        : CurrentPath;
    public string DisplayName =>
        IsComputer ? "PC" : IsRecycleBin ? RecycleBinName
        : IsShell ? ShellFolders.NameOf(CurrentPath) ?? ShellFolders.ToParsing(CurrentPath)
        : TryParseSearch(CurrentPath, out _, out var query) ? $"「{query}」の検索結果"
        : Path.GetFileName(CurrentPath) is { Length: > 0 } name ? name : CurrentPath;

    public static bool IsRecycleBinPath(string path) => string.Equals(path, RecycleBinPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>root の下を、名前が query に合うもので探すパス。</summary>
    public static string SearchPath(string root, string query) =>
        $"{SearchPrefix}query={Uri.EscapeDataString(query.Trim())}&crumb=location:{Uri.EscapeDataString(root)}";

    /// <summary>検索のパス (search-ms:query=…&amp;crumb=location:…) を読む。</summary>
    public static bool TryParseSearch(string path, out string root, out string query)
    {
        root = query = "";
        if (!path.StartsWith(SearchPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var part in path[SearchPrefix.Length..].Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq];
            string value = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            if (key.Equals("query", StringComparison.OrdinalIgnoreCase)) query = value;
            else if (key.Equals("crumb", StringComparison.OrdinalIgnoreCase) && value.StartsWith("location:", StringComparison.OrdinalIgnoreCase))
            {
                root = value["location:".Length..];
            }
        }
        return root.Length > 0 && query.Trim().Length > 0;
    }

    public event EventHandler<NavigationChangedEventArgs>? Changed;
    public event EventHandler<string>? ErrorOccurred;

    internal NavigationState(TabSet owner, DispatcherQueue dispatcher)
    {
        _owner = owner;
        _dispatcher = dispatcher;
        _refreshTimer = dispatcher.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(300);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += async (_, _) =>
        {
            _lastRefresh = Environment.TickCount64;
            await RefreshAsync();
        };
    }

    /// <summary>変更の自動反映で最後に読み直した時刻 (書き込みが続くフォルダーで、読み直しが続きすぎないように)。</summary>
    long _lastRefresh;

    /// <summary>入力されたパスへ移動する。ファイルを指定した場合は、その場所へ移動して選択する。</summary>
    public async Task<bool> NavigateAsync(string input)
    {
        string current = CurrentPath;
        var (path, selectPath) = await Task.Run(() => Resolve(input, current));
        if (path is null)
        {
            ReportError($"見つかりません: {input}");
            return false;
        }
        var mode = _hasLoaded && !SamePath(path, CurrentPath) ? HistoryMode.Push : HistoryMode.None;
        return await LoadAsync(path, mode, selectPath);
    }

    /// <summary>folder を開いて、その中の selectPath を選ぶ (カラム表示で、選んだフォルダーの中の項目をクリックしたときなど)。</summary>
    public Task<bool> NavigateAndSelectAsync(string folder, string selectPath)
    {
        var mode = _hasLoaded && !SamePath(folder, CurrentPath) ? HistoryMode.Push : HistoryMode.None;
        return LoadAsync(folder, mode, selectPath);
    }

    public Task<bool> GoBackAsync() =>
        CanGoBack ? LoadAsync(_back[^1], HistoryMode.Back, null) : Task.FromResult(false);

    public Task<bool> GoForwardAsync() =>
        CanGoForward ? LoadAsync(_forward[^1], HistoryMode.Forward, null) : Task.FromResult(false);

    public Task<bool> GoUpAsync()
    {
        if (IsSearch) return LoadAsync(SearchRoot, HistoryMode.Push, null);
        if (IsShell) return GoUpFromShellAsync();
        if (IsVirtual) return Task.FromResult(false);
        string parent = Directory.GetParent(CurrentPath)?.FullName ?? ComputerPath;
        return LoadAsync(parent, HistoryMode.Push, CurrentPath);
    }

    async Task<bool> GoUpFromShellAsync()
    {
        string current = CurrentPath;
        string parent = ShellFolders.ParentOf(current) ?? await ShellFolders.ParentAsync(current) ?? ComputerPath;
        return await LoadAsync(parent, HistoryMode.Push, null);
    }

    /// <summary>
    /// 読み直す。selectPath を渡すと、読み直した後にその項目を選ぶ (名前の変更の後など)。
    /// ふだんは変わっていない項目を前のまま使い、何も変わっていなければ知らせない。
    /// force なら、すべての項目を作り直す (色や縮小表示の設定を変えたとき)。
    /// </summary>
    public async Task<bool> RefreshAsync(string? selectPath = null, bool force = false)
    {
        if (force) _forceNext = true;
        if (IsVirtual)
        {
            return await LoadAsync(CurrentPath, HistoryMode.None, selectPath);
        }

        // 開いていたフォルダーが消された場合は、残っている親フォルダーへ移る
        string path = CurrentPath;
        string existing = await Task.Run(() =>
        {
            string? p = path;
            while (p is not null && !Directory.Exists(p)) p = Directory.GetParent(p)?.FullName;
            return p ?? ComputerPath;
        });
        return await LoadAsync(existing, HistoryMode.None, selectPath);
    }

    async Task<bool> LoadAsync(string path, HistoryMode mode, string? selectPath)
    {
        if (_disposed) return false;
        int version = ++_loadVersion;
        // 前の読み込み (時間のかかる検索など) は止める
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IReadOnlyList<FileEntry> entries;
        try
        {
            entries = await Task.Run(() => List(path, cts.Token));
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            if (version == _loadVersion)
            {
                ReportError(ex is UnauthorizedAccessException
                    ? $"アクセスが拒否されました: {path}"
                    : $"開けませんでした: {path} ({ex.Message})");
            }
            return false;
        }

        // 読み込み中に別の移動が始まっていたら、こちらは捨てる
        if (version != _loadVersion || _disposed) return false;

        string previous = CurrentPath;
        switch (mode)
        {
            case HistoryMode.Push:
                if (!SamePath(previous, path))
                {
                    _back.Add(previous);
                    _forward.Clear();
                }
                break;
            case HistoryMode.Back:
                _back.RemoveAt(_back.Count - 1);
                _forward.Add(previous);
                break;
            case HistoryMode.Forward:
                _forward.RemoveAt(_forward.Count - 1);
                _back.Add(previous);
                break;
        }

        bool folderChanged = !SamePath(previous, path) || !_hasLoaded;
        bool force = _forceNext;
        _forceNext = false;
        if (!folderChanged && !force)
        {
            // 同じフォルダーの読み直し: 変わっていない項目は前のものを使い、何も変わっていなければ一覧を出し直さない
            entries = Reuse(Entries, entries, out bool unchanged);
            if (unchanged && selectPath is null)
            {
                if (path.Length == 0) _owner.SetDrives(entries.Where(e => e.IsDrive).ToList());
                return true;
            }
        }
        _hasLoaded = true;
        CurrentPath = path;
        Entries = entries;
        if (folderChanged) WatchCurrentFolder();
        if (path.Length == 0) _owner.SetDrives(entries.Where(e => e.IsDrive).ToList());
        Changed?.Invoke(this, new NavigationChangedEventArgs(selectPath, folderChanged));
        return true;
    }

    bool _forceNext;

    /// <summary>fresh の項目のうち、old に同じ内容のものがあれば old の方を使う。unchanged は、すべて前と同じだったか。</summary>
    static IReadOnlyList<FileEntry> Reuse(IReadOnlyList<FileEntry> old, IReadOnlyList<FileEntry> fresh, out bool unchanged)
    {
        var byPath = new Dictionary<string, FileEntry>(old.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in old) byPath.TryAdd(entry.FullPath, entry);
        unchanged = old.Count == fresh.Count;
        var result = new List<FileEntry>(fresh.Count);
        foreach (var entry in fresh)
        {
            if (byPath.TryGetValue(entry.FullPath, out var previous) && previous.SameContent(entry))
            {
                result.Add(previous);
            }
            else
            {
                result.Add(entry);
                unchanged = false;
            }
        }
        return result;
    }

    void ReportError(string message) => ErrorOccurred?.Invoke(this, message);

    public void Dispose()
    {
        _disposed = true;
        _loadCts?.Cancel();
        _refreshTimer.Stop();
        _binTimer?.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }

    // ---- 一覧の読み込み (バックグラウンド スレッドで実行) ----

    /// <summary>フォルダーの中身を読む (バックグラウンド スレッドで呼ぶ)。カラム表示の上のフォルダーの列でも使う。</summary>
    internal static IReadOnlyList<FileEntry> List(string path, CancellationToken token = default)
    {
        if (path.Length == 0) return TabSet.ListDrives().Concat(Devices(token)).ToList();
        if (TryParseSearch(path, out var searchRoot, out var query)) return Search(searchRoot, query, token);
        if (ShellFolders.IsShellPath(path))
        {
            bool showHidden = SettingsStore.Current.ShowHidden;
            var shellEntries = ShellFolders.List(path, token)
                .Where(c => c.Name.Length > 0 && (showHidden || !c.IsHidden))

                .Select(FileEntry.FromShell)
                .ToList();
            shellEntries.Sort(FileEntryComparer.Instance);
            return shellEntries;
        }
        if (IsRecycleBinPath(path))
        {
            // ごみ箱は Shell.Application で読むので、STA のスレッドで読む
            var items = StaWorker.Run(RecycleBin.List).GetAwaiter().GetResult();
            var entries = items.Select(FileEntry.FromRecycled).ToList();
            entries.Sort(FileEntryComparer.Instance);
            return entries;
        }

        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new DirectoryNotFoundException(path);

        var options = new EnumerationOptions
        {
            // 開こうとしたフォルダー自体に入れないときは、空の一覧ではなくエラーにする
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            RecurseSubdirectories = false,
        };
        var settings = SettingsStore.Current;
        var list = new List<FileEntry>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            if (settings.IsVisible(info.Attributes)) list.Add(FileEntry.FromInfo(info));
        }
        list.Sort(FileEntryComparer.Instance);
        return list;
    }

    /// <summary>
    /// root の下 (サブフォルダーも) から、名前が query (絞り込みと同じ書き方) に合うものを探す。
    /// 出さない設定の隠しフォルダーと、ジャンクションなど (同じ所を何度も回らないように) の中には入らない。
    /// </summary>
    static IReadOnlyList<FileEntry> Search(string root, string query, CancellationToken token)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        var filter = NameFilter.Create(query) ?? throw new IOException("検索する文字がありません");
        var settings = SettingsStore.Current;
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };
        var found = new System.IO.Enumeration.FileSystemEnumerable<FileSystemInfo>(root,
            (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFileSystemInfo(), options)
        {
            ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                (e.Attributes & FileAttributes.ReparsePoint) == 0 && settings.IsVisible(e.Attributes),
            ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                settings.IsVisible(e.Attributes) && filter.Matches(e.FileName.ToString()),
        };
        var list = new List<FileEntry>();
        foreach (var info in found)
        {
            token.ThrowIfCancellationRequested();
            list.Add(FileEntry.FromInfo(info, Path.GetDirectoryName(info.FullName)));
            if (list.Count >= MaxSearchResults) break;
        }
        token.ThrowIfCancellationRequested();
        list.Sort(FileEntryComparer.Instance);
        return list;
    }

    /// <summary>前に見つけたデバイス (PC を開くたびに待たないよう、時間がかかるときはこれを出す)。</summary>
    static IReadOnlyList<FileEntry> _devices = [];

    /// <summary>PC に出す、ドライブ文字のないデバイス (スマホ・カメラなど)。1.5 秒より長くかかるときは、前に見つけたものを出す。</summary>
    static IReadOnlyList<FileEntry> Devices(CancellationToken token)
    {
        var task = Task.Run(() => (IReadOnlyList<FileEntry>)ShellFolders.ListDevices(token).Select(FileEntry.FromDevice).ToList());
        try
        {
            if (task.Wait(1500, token)) _devices = task.Result;
        }
        catch (AggregateException)
        {
        }
        return _devices;
    }

    static (string? Path, string? SelectPath) Resolve(string input, string current)
    {
        string s = input.Trim().Trim('"');
        if (ShellFolders.IsShellPath(s))
        {
            // PC やごみ箱を指していれば、その特別な場所にする
            string parsing = ShellFolders.ToParsing(s);
            if (parsing.Equals(ShellFolders.ComputerParsing, StringComparison.OrdinalIgnoreCase)) return (ComputerPath, null);
            if (parsing.Equals(Native.ShellNative.RecycleBinParsingName, StringComparison.OrdinalIgnoreCase)) return (RecycleBinPath, null);
            return (s, null);
        }
        if (TryParseSearch(s, out var searchRoot, out _))
        {
            return Directory.Exists(searchRoot) ? (s, null) : (null, null);
        }
        if (s.Length == 0 || s.Equals("PC", StringComparison.OrdinalIgnoreCase)) return (ComputerPath, null);
        if (IsRecycleBinPath(s) || s == RecycleBinName || s.Equals("Recycle Bin", StringComparison.OrdinalIgnoreCase)
            || s.Equals(Native.ShellNative.RecycleBinParsingName, StringComparison.OrdinalIgnoreCase))
        {
            return (RecycleBinPath, null);
        }

        s = Environment.ExpandEnvironmentVariables(s);
        if (s.Length == 2 && s[1] == ':') s += "\\";
        try
        {
            if (!Path.IsPathFullyQualified(s) && current.Length > 0) s = Path.Combine(current, s);
            s = Path.GetFullPath(s);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (ShellFolders.Resolve(input.Trim().Trim('"')), null);
        }

        if (Directory.Exists(s)) return (Path.TrimEndingDirectorySeparator(s), null);
        if (File.Exists(s)) return (Path.GetDirectoryName(s), s);
        // ファイル システムにない場所 (shell:Libraries、\サーバー、PC\スマホ\…、ZIP の中など) は、Windows のシェルに聞く
        return (ShellFolders.Resolve(input.Trim().Trim('"')), null);

    }

    public static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- フォルダーの変更監視 ----

    void WatchCurrentFolder()
    {
        _watcher?.Dispose();
        _watcher = null;
        _binTimer?.Stop();
        if (IsRecycleBin)
        {
            WatchRecycleBin();
            return;
        }
        if (IsComputer || IsSearch || IsShell) return;


        try
        {
            var watcher = new FileSystemWatcher(CurrentPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
                               | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, _) => ScheduleRefresh();
            watcher.Deleted += (_, _) => ScheduleRefresh();
            watcher.Changed += (_, _) => ScheduleRefresh();
            watcher.Renamed += (_, _) => ScheduleRefresh();
            watcher.Error += (_, _) => ScheduleRefresh();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // 監視できない場所 (一部のネットワーク ドライブなど) は手動更新だけにする
        }
    }

    /// <summary>ごみ箱の項目の数と合計サイズを数秒おきに調べ、変わったら読み直す。</summary>
    void WatchRecycleBin()
    {
        if (_binTimer is null)
        {
            _binTimer = _dispatcher.CreateTimer();
            _binTimer.Interval = TimeSpan.FromSeconds(2);
            _binTimer.Tick += async (_, _) =>
            {
                if (_disposed || !IsRecycleBin) return;
                var state = await Task.Run(RecycleBin.QueryState);
                if (state == _binState) return;
                _binState = state;
                ScheduleRefresh();
            };
        }
        _binTimer.Start();
        _ = ReadBinStateAsync();
    }

    async Task ReadBinStateAsync() => _binState = await Task.Run(RecycleBin.QueryState);

    /// <summary>
    /// 変更が続く間はまとめて、落ち着いてから 1 回だけ読み直す。
    /// ダウンロード中のファイルのように書き込みが続くときは、落ち着くのを待ち続けず、2 秒に 1 回までにする。
    /// </summary>
    void ScheduleRefresh() => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        long sinceLast = Environment.TickCount64 - _lastRefresh;
        if (_refreshTimer.IsRunning && sinceLast > 2000) return; // 走っているタイマーで読み直す
        _refreshTimer.Stop();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(sinceLast < 2000 ? Math.Max(400, 2000 - sinceLast) : 400);
        _refreshTimer.Start();
    });
}
