using Hexa.Native;
using Hexa.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Hexa;

public partial class App : Application
{
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hexa", "error.log");

    /// <summary>表示 / 隠すのホットキーの ID。端に寄せるホットキーは (int)DockSide + 1。</summary>
    const int ToggleHotkeyId = 0;

    HotkeyService? _hotkey;
    TrayIcon? _tray;

    public static WindowManager WindowManager { get; private set; } = null!;

    /// <summary>ステータスバー右端に出す、ホットキーの案内 (登録に失敗したときはその旨)。</summary>
    public static string HotkeyHint { get; private set; } = "";
    public static bool HotkeyFailed { get; private set; }
    /// <summary>ホットキーの案内が変わった (すべてのウィンドウに反映する)。</summary>
    public static event Action? HotkeyChanged;

    public App()
    {
        InitializeComponent();
        // 日本語環境で作られた ZIP (Shift_JIS) やテキストのプレビューのため、コード ページを使えるようにする
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        // ウィンドウはすべて「隠す」だけなので、終了は明示的に行う
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            Log(e.Exception);
            e.Handled = true;
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        SettingsStore.Load();
        ThemeService.Initialize();

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var tabs = TabSet.Instance;
        tabs.Initialize(dispatcher);
        JobService.Initialize(dispatcher);
        WindowManager = new WindowManager();

        // 前回のタブを開き直す。なければ前回のフォルダー、それもなければホーム。
        // 「設定」→「全般」で、ホーム・PC・決まったフォルダーから始めることもできる
        var s = SettingsStore.Current;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string>? saved = s.StartupFolder switch
        {
            StartupFolder.Home => [home],
            StartupFolder.Computer => [NavigationState.ComputerPath],
            StartupFolder.Custom when Directory.Exists(s.StartupPath) => [s.StartupPath],
            _ => null,
        };
        if (saved is null && s.Tabs.Count > 0 && s.TabLayouts.Count == s.Tabs.Count)
        {
            // 前回のタブを、分割した区画ごと開き直す
            foreach (var layout in s.TabLayouts) await tabs.RestoreAsync(layout);
        }
        else
        {
            saved ??= s.Tabs.Count > 0 ? s.Tabs.ToList() : [s.LastPath ?? home];
            foreach (var path in saved) await tabs.AddAsync(path);
        }
        tabs.LastActive = tabs.Tabs[0];

        _hotkey = new HotkeyService();
        _hotkey.HotkeyPressed += id =>
        {
            Trace($"hotkey {id}");
            if (id == ToggleHotkeyId) WindowManager.ToggleOnCursorMonitor();
            else WindowManager.ToggleDockedOnCursorMonitor((DockSide)(id - 1));
        };
        _hotkey.ShowRequested += () => WindowManager.ShowStartupWindow();
        _hotkey.OpenPathRequested += OpenExternalPath;

        _tray = new TrayIcon();
        _tray.ShowRequested += () => WindowManager.ShowStartupWindow();
        _tray.NewWindowRequested += () => WindowManager.OpenNormalWindow();
        _tray.SettingsRequested += () => SettingsWindow.Open(SettingsPage.General, WindowManager.CursorArea());
        _tray.ExitRequested += Shutdown;
        ApplyTrayIcon();
        RestoreHotkey();
        // Hexa を別の場所へ移したときのため、Explorer の「Hexa で開く」を今の場所で登録し直す
        ExplorerIntegration.Refresh();
        // 新しい版を裏で確認する (1 日に 1 回まで)
        UpdateService.CheckInBackground();

        // 起動時に渡されたパス (Explorer の「Hexa で開く」など) は、新しいタブで開く
        var external = Program.ExternalPaths(Environment.GetCommandLineArgs().Skip(1));
        foreach (var path in external) OpenExternalPath(path);

        // 隠したまま起動するのは、ホットキーで呼び出せるときだけ
        if (external.Count == 0 && (SettingsStore.Current.ShowOnStartup || HotkeyFailed)) WindowManager.ShowStartupWindow();
    }

    /// <summary>外から渡されたパスを、出したウィンドウの新しいタブで開く。</summary>
    void OpenExternalPath(string path)
    {
        Trace($"open external: {path}");
        WindowManager.ShowStartupWindow().OpenPathInNewTab(path);
    }

    /// <summary>タスクトレイのアイコンを、設定に合わせて出す / 消す。</summary>
    public void ApplyTrayIcon()
    {
        _tray?.SetVisible(SettingsStore.Current.ShowTrayIcon);
        _tray?.SetToolTip($"Hexa - {HotkeyHint}");
    }

    /// <summary>キーを入力してもらう間は、今のホットキーを外しておく。</summary>
    public void SuspendHotkey() => _hotkey?.UnregisterAll();

    /// <summary>保存してあるホットキーを登録する。</summary>
    public void RestoreHotkey()
    {
        var s = SettingsStore.Current;
        var toggle = new Hotkey(s.HotkeyModifiers, s.HotkeyKey);
        var failed = RegisterHotkeys(toggle, s.DockHotkeys);
        HotkeyFailed = failed.Count > 0;
        HotkeyHint = HotkeyFailed
            ? $"{string.Join("、", failed.Select(HotkeyText.Format))} を登録できませんでした (他のアプリが使用中)"
            : $"{HotkeyText.Format(toggle)} で表示 / 隠す";
        _tray?.SetToolTip($"Hexa - {HotkeyHint}");
        HotkeyChanged?.Invoke();
    }

    /// <summary>登録し直して、登録できなかったものを返す。</summary>
    List<Hotkey> RegisterHotkeys(Hotkey toggle, IReadOnlyDictionary<DockSide, Hotkey> docks)
    {
        _hotkey?.UnregisterAll();
        var failed = new List<Hotkey>();
        if (_hotkey?.Register(ToggleHotkeyId, toggle) != true) failed.Add(toggle);
        foreach (var (side, hotkey) in docks)
        {
            if (_hotkey?.Register((int)side + 1, hotkey) != true) failed.Add(hotkey);
        }
        return failed;
    }

    /// <summary>
    /// 新しいホットキーを登録して保存する。1 つでも登録できなければ、保存せず、すべて外したままにして、
    /// 登録できなかったものを返す。
    /// </summary>
    public List<Hotkey> TryChangeHotkeys(Hotkey toggle, Dictionary<DockSide, Hotkey> docks)
    {
        var failed = RegisterHotkeys(toggle, docks);
        if (failed.Count > 0)
        {
            SuspendHotkey();
            return failed;
        }
        SettingsStore.Current.HotkeyModifiers = toggle.Modifiers;
        SettingsStore.Current.HotkeyKey = toggle.Key;
        SettingsStore.Current.DockHotkeys = docks;
        SettingsStore.Save();
        RestoreHotkey();
        return failed;
    }

    public void Shutdown()
    {
        TabSet.Instance.SaveTabs();
        SettingsStore.Current.LastPath = null;
        SettingsStore.Save();
        JobService.CancelAll();
        _hotkey?.Dispose();
        _tray?.Dispose();

        WindowManager.CloseAll();
        Exit();
    }

    /// <summary>デバッグ ビルドだけ、動作の記録を debug.log に残す。</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    public static void Trace(string message)
    {
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(LogPath)!, "debug.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}");
        }
        catch { }
    }
}
