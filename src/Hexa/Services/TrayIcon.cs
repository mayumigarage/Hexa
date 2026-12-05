using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>
/// タスクトレイ (通知領域) のアイコン。Hexa が動いていることが分かり、クリックでウィンドウを出す。
/// 右クリックで「表示・新しいウィンドウ・設定・終了」。メッセージ専用ウィンドウを UI スレッドに作るので、イベントは UI スレッドで起きる。
/// Explorer が再起動したとき (TaskbarCreated) は、アイコンを入れ直す。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const string ClassName = "Hexa.TrayWindow";
    const uint WM_TRAY = Win32.WM_APP + 20;
    const uint TrayId = 1;

    const int CmdShow = 1, CmdNewWindow = 2, CmdSettings = 3, CmdExit = 4;

    readonly Win32.WndProc _wndProc;
    readonly uint _taskbarCreated;
    IntPtr _hwnd;
    IntPtr _icon;
    bool _added;

    public event Action? ShowRequested;
    public event Action? NewWindowRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _wndProc = WndProc;
        var wc = new Win32.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Win32.GetModuleHandle(null),
            lpszClassName = ClassName,
        };
        Win32.RegisterClassEx(ref wc);
        // 右クリックのメニューを閉じられるよう、メッセージ専用ではないふつうの (見えない) ウィンドウにする
        _hwnd = Win32.CreateWindowEx(0, ClassName, "Hexa", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _icon = LoadAppIcon(GetSystemMetrics(SM_CXSMICON));
    }

    /// <summary>アイコンの絵 (Assets\Hexa.ico)。なければ Windows のアプリの既定のアイコン。</summary>
    static IntPtr LoadAppIcon(int size)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Hexa.ico");
        IntPtr icon = File.Exists(path) ? LoadImage(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE) : IntPtr.Zero;
        return icon != IntPtr.Zero ? icon : LoadIcon(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */);
    }

    /// <summary>出す / 消す (設定の「タスクトレイにアイコンを出す」)。</summary>
    public void SetVisible(bool visible)
    {
        if (visible == _added) return;
        if (visible) Add();
        else Remove();
    }

    void Add()
    {
        if (_hwnd == IntPtr.Zero) return;
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = WM_TRAY;
        data.hIcon = _icon;
        data.szTip = _tip;
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_added)
        {
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref data);
        }
    }

    void Remove()
    {
        if (!_added) return;
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
    }

    /// <summary>アイコンにかざしたときの文字 (ホットキーの案内など)。</summary>
    public void SetToolTip(string text)
    {
        _tip = text.Length > 127 ? text[..127] : text;
        if (!_added) return;
        var data = NewData();
        data.uFlags = NIF_TIP | NIF_SHOWTIP;
        data.szTip = _tip;

        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>最後に出したツールチップ (Explorer の再起動で入れ直すとき・出し直すときに使う)。</summary>
    string _tip = "Hexa";

    NOTIFYICONDATA NewData() => new()
    {

        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = TrayId,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_TRAY)
            {
                // NOTIFYICON_VERSION_4 では、下位ワードが通知の種類
                switch ((uint)(lParam.ToInt64() & 0xFFFF))
                {
                    case WM_LBUTTONUP:
                    case NIN_SELECT:
                    case NIN_KEYSELECT:
                        ShowRequested?.Invoke();
                        break;
                    case WM_CONTEXTMENU:
                    case WM_RBUTTONUP:
                        ShowMenu();
                        break;
                }
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated && _taskbarCreated != 0 && _added)
            {
                _added = false;
                Add();
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            // ネイティブのコールバックから例外を外に出すとプロセスが落ちる
            App.Log(ex);
        }
        return Win32.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        try
        {
            AppendMenu(menu, MF_STRING, CmdShow, "Hexa を表示");
            AppendMenu(menu, MF_STRING, CmdNewWindow, "新しいウィンドウ");
            AppendMenu(menu, MF_STRING, CmdSettings, "設定…");
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, CmdExit, "Hexa を終了");
            SetMenuDefaultItem(menu, CmdShow, 0);
            Win32.GetCursorPos(out var p);
            // 前面にしておかないと、メニューの外をクリックしても閉じない
            Win32.SetForegroundWindow(_hwnd);
            int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, p.X, p.Y, _hwnd, IntPtr.Zero);
            Win32.PostMessage(_hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
            switch (cmd)
            {
                case CmdShow: ShowRequested?.Invoke(); break;
                case CmdNewWindow: NewWindowRequested?.Invoke(); break;
                case CmdSettings: SettingsRequested?.Invoke(); break;
                case CmdExit: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        Remove();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        if (_hwnd != IntPtr.Zero) Win32.DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }

    // ---- Win32 ----

    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    // NOTIFYICON_VERSION_4 では、NIF_SHOWTIP がないとツールチップが出ない
    const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_SHOWTIP = 0x80;
    const uint NOTIFYICON_VERSION_4 = 4;
    const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const uint NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401;
    const uint MF_STRING = 0x0, MF_SEPARATOR = 0x800;
    const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;
    const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    const int SM_CXSMICON = 49;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll")]
    static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr name);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool AppendMenu(IntPtr menu, uint flags, nint id, string? text);

    [DllImport("user32.dll")]
    static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPos);

    [DllImport("user32.dll")]
    static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    static extern bool DestroyMenu(IntPtr menu);
}
