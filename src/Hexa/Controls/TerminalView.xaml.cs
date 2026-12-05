using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hexa.Native;
using Hexa.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Hexa.Controls;

/// <summary>
/// ウィンドウに組み込むターミナル。PowerShell を ConPTY で動かし、WebView2 の上の xterm.js で表示する。
/// ウィンドウごとに 1 つのシェルを持つ。隠しても閉じてもシェルは動いたまま (「起動し直す」かアプリの終了まで)。
/// </summary>
public sealed partial class TerminalView : UserControl, IDisposable
{
    const string HostName = "hexa-terminal.local";

    PseudoConsole? _console;
    bool _initStarted;
    bool _ready;
    bool _exited;
    int _columns = 120, _rows = 30;
    readonly StringBuilder _pending = new();
    readonly object _pendingGate = new();
    bool _flushQueued;
    DispatcherQueue? _dispatcher;

    /// <summary>シェルを起動するフォルダー (開いているフォルダー)。</summary>
    public Func<string?>? CurrentFolder { get; set; }

    /// <summary>閉じるボタン・Ctrl+@ で、外側にターミナルを閉じてもらう。</summary>
    public event EventHandler? CloseRequested;

    public TerminalView()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => SendTheme();
        ThemeService.Changed += SendTheme;
    }

    /// <summary>表示したときに呼ぶ。初回は WebView2 を用意してシェルを起動する。</summary>
    public async void Activate()
    {
        _dispatcher ??= DispatcherQueue.GetForCurrentThread();
        if (_ready)
        {
            Post(new JsonObject { ["t"] = "focus" });
            Web.Focus(FocusState.Programmatic);
            return;
        }
        if (_initStarted) return;
        _initStarted = true;

        try
        {
            var options = new CoreWebView2EnvironmentOptions();
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null,
                Path.Combine(SettingsStore.Folder, "WebView2"), options);
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(HostName, Path.Combine(AppContext.BaseDirectory, "Terminal"),
                CoreWebView2HostResourceAccessKind.Deny);
            core.WebMessageReceived += Core_WebMessageReceived;
            core.Navigate($"https://{HostName}/index.html");
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowError($"ターミナルを表示できませんでした。WebView2 ランタイムが必要です。({ex.Message})");
        }
    }

    void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        JsonNode? message;
        try { message = JsonNode.Parse(args.WebMessageAsJson); }
        catch (JsonException) { return; }
        if (message is null) return;

        switch ((string?)message["t"])
        {
            case "ready":
                _columns = (int?)message["cols"] ?? _columns;
                _rows = (int?)message["rows"] ?? _rows;
                _ready = true;
                SendTheme();
                StartShell();
                Post(new JsonObject { ["t"] = "focus" });
                Web.Focus(FocusState.Programmatic);
                break;
            case "in":
                string data = (string?)message["d"] ?? "";
                if (_exited)
                {
                    // シェルが終わった後は、Enter で起動し直す
                    if (data.Contains('\r')) StartShell();
                }
                else
                {
                    _console?.Write(data);
                }
                break;
            case "resize":
                _columns = (int?)message["cols"] ?? _columns;
                _rows = (int?)message["rows"] ?? _rows;
                _console?.Resize(_columns, _rows);
                break;
            case "toggle":
                CloseRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    void StartShell()
    {
        _console?.Dispose();
        _console = null;
        _exited = false;
        string? folder = CurrentFolder?.Invoke();
        if (string.IsNullOrEmpty(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            var console = PseudoConsole.Start(ShellCommand(), folder, _columns, _rows);
            console.Output += Console_Output;
            console.Exited += () => _dispatcher?.TryEnqueue(() =>
            {
                if (_console != console) return;
                _exited = true;
                AppendOutput("\r\n\x1b[90m[シェルが終了しました。Enter で起動し直します]\x1b[0m\r\n");
            });
            _console = console;
            TitleText.Text = $"ターミナル - {ShellName()}";
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _exited = true;
            AppendOutput($"\x1b[31mシェルを起動できませんでした: {ex.Message}\x1b[0m\r\n");
        }
    }

    static string? _shell;

    /// <summary>PowerShell 7 (pwsh) があればそれ、なければ Windows PowerShell。</summary>
    static string ShellCommand()
    {
        _shell ??= FindOnPath("pwsh.exe") is string pwsh ? $"\"{pwsh}\" -NoLogo" : "powershell.exe -NoLogo";
        return _shell;
    }

    static string ShellName() => ShellCommand().Contains("pwsh", StringComparison.OrdinalIgnoreCase) ? "PowerShell 7" : "Windows PowerShell";

    static string? FindOnPath(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string path = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    /// <summary>出力は細かく届くので、まとめて画面へ送る。</summary>
    void Console_Output(string text) => AppendOutput(text);

    void AppendOutput(string text)
    {
        lock (_pendingGate)
        {
            _pending.Append(text);
            if (_flushQueued) return;
            _flushQueued = true;
        }
        _dispatcher?.TryEnqueue(DispatcherQueuePriority.Low, Flush);
    }

    void Flush()
    {
        string text;
        lock (_pendingGate)
        {
            text = _pending.ToString();
            _pending.Clear();
            _flushQueued = false;
        }
        if (text.Length > 0) Post(new JsonObject { ["t"] = "out", ["d"] = text });
    }

    void Post(JsonObject message)
    {
        if (!_ready || Web.CoreWebView2 is null) return;
        try { Web.CoreWebView2.PostWebMessageAsJson(message.ToJsonString()); }
        catch (Exception ex) { App.Log(ex); }
    }

    void SendTheme()
    {
        bool dark = ActualTheme == ElementTheme.Dark;
        var preset = ThemeService.Current;
        var theme = !preset.IsStandard
            ? PresetTheme(preset)
            : dark
            ? new JsonObject
            {
                ["background"] = "#121212", ["foreground"] = "#d6d6d6", ["cursor"] = "#d6d6d6",
                ["selectionBackground"] = "#264f78",
            }
            : new JsonObject
            {
                ["background"] = "#eeeeee", ["foreground"] = "#1f1f1f", ["cursor"] = "#1f1f1f",
                ["selectionBackground"] = "#add6ff",
                // 明るい背景で読めるよう、白と黄色を濃くする
                ["white"] = "#6e6e6e", ["brightWhite"] = "#4a4a4a", ["yellow"] = "#946b00", ["brightYellow"] = "#a37500",
            };
        Post(new JsonObject { ["t"] = "theme", ["theme"] = theme });
    }

    /// <summary>配色プリセットに合わせた色 (背景はファイル一覧と見分けられるよう、ウィンドウの地の色)。</summary>
    static JsonObject PresetTheme(ThemePreset p)
    {
        static string Hex(Windows.UI.Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        var theme = new JsonObject
        {
            ["background"] = Hex(p.Background), ["foreground"] = Hex(p.Text), ["cursor"] = Hex(p.AccentText),
            ["selectionBackground"] = Hex(p.Accent) + "55",
        };
        if (!p.IsDark)
        {
            theme["white"] = "#6e6e6e";
            theme["brightWhite"] = "#4a4a4a";
            theme["yellow"] = "#946b00";
            theme["brightYellow"] = "#a37500";
        }
        return theme;
    }

    /// <summary>開いているフォルダーへ cd する (入力中の行は Ctrl+C で捨ててから)。</summary>
    public void ChangeDirectory(string folder)
    {
        if (_console is null || _exited || string.IsNullOrEmpty(folder)) return;
        _console.Write("\x03");
        _console.Write($"Set-Location -LiteralPath '{folder.Replace("'", "''")}'\r");
    }

    void CdButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentFolder?.Invoke() is string folder) ChangeDirectory(folder);
        Post(new JsonObject { ["t"] = "focus" });
    }

    void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        AppendOutput("\x1b[2J\x1b[3J\x1b[H");
        StartShell();
        Post(new JsonObject { ["t"] = "focus" });
    }

    void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        Web.Visibility = Visibility.Collapsed;
    }

    public void Dispose()
    {
        ThemeService.Changed -= SendTheme;
        _console?.Dispose();
        _console = null;
        try { Web.Close(); } catch { }
    }
}
