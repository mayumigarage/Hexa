using Hexa.Native;
using Hexa.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Hexa;

public partial class App : Application
{
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hexa", "error.log");

    HotkeyService? _hotkey;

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

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        var tabs = TabSet.Instance;
        tabs.Initialize(dispatcher);
        JobService.Initialize(dispatcher);
        WindowManager = new WindowManager();

        // 前回のタブを開き直す。なければ前回のフォルダー、それもなければホーム。
        var saved = SettingsStore.Current.Tabs.Count > 0
            ? SettingsStore.Current.Tabs.ToList()
            : [SettingsStore.Current.LastPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];
        foreach (var path in saved)
        {
            await tabs.AddAsync(path);
        }
        tabs.LastActive = tabs.Tabs[0];

        _hotkey = new HotkeyService();
        _hotkey.HotkeyPressed += () => WindowManager.ToggleOnCursorMonitor();
        _hotkey.ShowRequested += () => WindowManager.ShowOnCursorMonitor();
        RestoreHotkey();

        WindowManager.ShowOnCursorMonitor();
    }

    /// <summary>キーを入力してもらう間は、今のホットキーを外しておく。</summary>
    public void SuspendHotkey() => _hotkey?.Unregister();

    /// <summary>保存してあるホットキーを登録する。</summary>
    public void RestoreHotkey()
    {
        var s = SettingsStore.Current;
        string name = HotkeyText.Format(s.HotkeyModifiers, s.HotkeyKey);
        HotkeyFailed = _hotkey?.Register(s.HotkeyModifiers, s.HotkeyKey) != true;
        HotkeyHint = HotkeyFailed ? $"{name} を登録できませんでした (他のアプリが使用中)" : $"{name} で表示 / 隠す";
        HotkeyChanged?.Invoke();
    }

    /// <summary>新しいホットキーを登録して保存する。登録できなければ false (保存しない)。</summary>
    public bool TryChangeHotkey(uint modifiers, uint key)
    {
        if (_hotkey?.Register(modifiers, key) != true) return false;
        SettingsStore.Current.HotkeyModifiers = modifiers;
        SettingsStore.Current.HotkeyKey = key;
        SettingsStore.Save();
        RestoreHotkey();
        return true;
    }

    public void Shutdown()
    {
        TabSet.Instance.SaveTabs();
        SettingsStore.Current.LastPath = null;
        SettingsStore.Save();
        JobService.CancelAll();
        _hotkey?.Dispose();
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
