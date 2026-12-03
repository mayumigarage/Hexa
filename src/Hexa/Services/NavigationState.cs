using Hexa.Models;
using Microsoft.UI.Dispatching;

namespace Hexa.Services;

public sealed class NavigationChangedEventArgs(string? selectPath) : EventArgs
{
    /// <summary>移動後に選択しておく項目 (「上へ」で元のフォルダーを選ぶ など)。</summary>
    public string? SelectPath { get; } = selectPath;
}

/// <summary>
/// 1 つのタブが開いているフォルダー。タブの組は全ウィンドウで共有するので、これも全ウィンドウで共有する。
/// 一覧の読み込み・履歴・フォルダーの変更監視をここで一度だけ行い、各ウィンドウは Changed を受けて表示する。
/// UI スレッドからだけ使う。
/// </summary>
public sealed class NavigationState : IDisposable
{
    /// <summary>ドライブ一覧 (PC) を表す特別なパス。</summary>
    public const string ComputerPath = "";

    enum HistoryMode { None, Push, Back, Forward }

    readonly TabSet _owner;
    readonly List<string> _back = [];
    readonly List<string> _forward = [];
    readonly DispatcherQueue _dispatcher;
    readonly DispatcherQueueTimer _refreshTimer;
    FileSystemWatcher? _watcher;
    int _loadVersion;
    bool _hasLoaded;
    bool _disposed;

    public string CurrentPath { get; private set; } = ComputerPath;
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    public bool IsComputer => CurrentPath.Length == 0;
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    public bool CanGoUp => !IsComputer;
    public string DisplayPath => IsComputer ? "PC" : CurrentPath;
    public string DisplayName =>
        IsComputer ? "PC" : Path.GetFileName(CurrentPath) is { Length: > 0 } name ? name : CurrentPath;

    public event EventHandler<NavigationChangedEventArgs>? Changed;
    public event EventHandler<string>? ErrorOccurred;

    internal NavigationState(TabSet owner, DispatcherQueue dispatcher)
    {
        _owner = owner;
        _dispatcher = dispatcher;
        _refreshTimer = dispatcher.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(300);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
    }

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

    public Task<bool> GoBackAsync() =>
        CanGoBack ? LoadAsync(_back[^1], HistoryMode.Back, null) : Task.FromResult(false);

    public Task<bool> GoForwardAsync() =>
        CanGoForward ? LoadAsync(_forward[^1], HistoryMode.Forward, null) : Task.FromResult(false);

    public Task<bool> GoUpAsync()
    {
        if (IsComputer) return Task.FromResult(false);
        string parent = Directory.GetParent(CurrentPath)?.FullName ?? ComputerPath;
        return LoadAsync(parent, HistoryMode.Push, CurrentPath);
    }

    /// <summary>読み直す。selectPath を渡すと、読み直した後にその項目を選ぶ (名前の変更の後など)。</summary>
    public async Task<bool> RefreshAsync(string? selectPath = null)
    {
        if (IsComputer)
        {
            return await LoadAsync(ComputerPath, HistoryMode.None, selectPath);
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
        IReadOnlyList<FileEntry> entries;
        try
        {
            entries = await Task.Run(() => List(path));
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
        _hasLoaded = true;
        CurrentPath = path;
        Entries = entries;
        if (folderChanged) WatchCurrentFolder();
        if (path.Length == 0) _owner.SetDrives(entries);
        Changed?.Invoke(this, new NavigationChangedEventArgs(selectPath));
        return true;
    }

    void ReportError(string message) => ErrorOccurred?.Invoke(this, message);

    public void Dispose()
    {
        _disposed = true;
        _refreshTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }

    // ---- 一覧の読み込み (バックグラウンド スレッドで実行) ----

    static IReadOnlyList<FileEntry> List(string path)
    {
        if (path.Length == 0) return TabSet.ListDrives();

        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new DirectoryNotFoundException(path);

        var options = new EnumerationOptions
        {
            // 開こうとしたフォルダー自体に入れないときは、空の一覧ではなくエラーにする
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            RecurseSubdirectories = false,
        };
        var list = new List<FileEntry>();
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            list.Add(FileEntry.FromInfo(info));
        }
        list.Sort(FileEntryComparer.Instance);
        return list;
    }

    static (string? Path, string? SelectPath) Resolve(string input, string current)
    {
        string s = input.Trim().Trim('"');
        if (s.Length == 0 || s.Equals("PC", StringComparison.OrdinalIgnoreCase)) return (ComputerPath, null);

        s = Environment.ExpandEnvironmentVariables(s);
        if (s.Length == 2 && s[1] == ':') s += "\\";
        try
        {
            if (!Path.IsPathFullyQualified(s) && current.Length > 0) s = Path.Combine(current, s);
            s = Path.GetFullPath(s);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return (null, null);
        }

        if (Directory.Exists(s)) return (Path.TrimEndingDirectorySeparator(s), null);
        if (File.Exists(s)) return (Path.GetDirectoryName(s), s);
        return (null, null);
    }

    public static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- フォルダーの変更監視 ----

    void WatchCurrentFolder()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (IsComputer) return;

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

    /// <summary>変更が続く間はまとめて、落ち着いてから 1 回だけ読み直す。</summary>
    void ScheduleRefresh() => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    });
}
