using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>
/// グローバル ホットキーと、2 つ目に起動された Hexa からの「表示して」の合図を受け取る。
/// メッセージ専用ウィンドウを UI スレッドに作るので、イベントは UI スレッドで発生する。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    const string ClassName = "Hexa.MessageWindow";
    const uint WM_SHOW_REQUEST = Win32.WM_APP + 1;
    const uint WM_MOUSE_HOTKEY = Win32.WM_APP + 2;

    readonly Win32.WndProc _wndProc; // GC に回収されないよう保持する
    IntPtr _hwnd;
    readonly HashSet<int> _registered = []; // RegisterHotKey で登録した ID
    readonly MouseHotkeyHook _mouse;

    /// <summary>登録したホットキーが押された (引数は登録したときの ID)。</summary>
    public event Action<int>? HotkeyPressed;
    public event Action? ShowRequested;
    /// <summary>2 つ目に起動された Hexa (Explorer の「Hexa で開く」など) から、パスを開くよう頼まれた。</summary>
    public event Action<string>? OpenPathRequested;

    const uint WM_COPYDATA = 0x004A;
    /// <summary>WM_COPYDATA で送るパスの印 ("HEXA")。</summary>
    const nint OpenPathTag = 0x41584548;

    public HotkeyService()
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
        _hwnd = Win32.CreateWindowEx(0, ClassName, "", 0, 0, 0, 0, 0,
            Win32.HWND_MESSAGE, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        _mouse = new MouseHotkeyHook(id => Win32.PostMessage(_hwnd, WM_MOUSE_HOTKEY, id, IntPtr.Zero));
    }

    /// <summary>ホットキーを 1 つ足す。キーボードは RegisterHotKey、マウスのボタンはフックで受け取る。</summary>
    public bool Register(int id, Hotkey hotkey)
    {
        if (_hwnd == IntPtr.Zero) return false;
        if (MouseHotkeyHook.IsMouseButton(hotkey.Key)) return _mouse.Add(id, hotkey);
        if (!Win32.RegisterHotKey(_hwnd, id, hotkey.Modifiers | Win32.MOD_NOREPEAT, hotkey.Key)) return false;
        _registered.Add(id);
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _registered) Win32.UnregisterHotKey(_hwnd, id);
        _registered.Clear();
        _mouse.Clear();
    }

    /// <summary>すでに起動している Hexa に、ウィンドウを表示するよう伝える。</summary>
    public static bool SignalRunningInstance()
    {
        var hwnd = Win32.FindWindowEx(Win32.HWND_MESSAGE, IntPtr.Zero, ClassName, null);
        if (hwnd == IntPtr.Zero) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        Win32.AllowSetForegroundWindow(pid);
        return Win32.PostMessage(hwnd, WM_SHOW_REQUEST, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>すでに起動している Hexa に、path を新しいタブで開くよう伝える。届かなければ false。</summary>
    public static bool SendPathToRunningInstance(string path)
    {
        var hwnd = Win32.FindWindowEx(Win32.HWND_MESSAGE, IntPtr.Zero, ClassName, null);
        if (hwnd == IntPtr.Zero) return false;
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        Win32.AllowSetForegroundWindow(pid);
        IntPtr text = Marshal.StringToHGlobalUni(path);
        try
        {
            var data = new COPYDATASTRUCT { dwData = OpenPathTag, cbData = (path.Length + 1) * 2, lpData = text };
            return SendMessageTimeout(hwnd, WM_COPYDATA, IntPtr.Zero, ref data, 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out _) != IntPtr.Zero;
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT
    {
        public nint dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, ref COPYDATASTRUCT lParam, uint flags, uint timeout, out IntPtr result);

    IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_COPYDATA)
            {
                var data = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                if (data.dwData != OpenPathTag || data.lpData == IntPtr.Zero || data.cbData <= 0) return IntPtr.Zero;
                string path = Marshal.PtrToStringUni(data.lpData, data.cbData / 2).TrimEnd('\0');
                // 送り手を待たせないよう、受け取ったら後で開く
                var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                dispatcher.TryEnqueue(() => OpenPathRequested?.Invoke(path));
                return 1;
            }

            if (msg is Win32.WM_HOTKEY or WM_MOUSE_HOTKEY)
            {
                HotkeyPressed?.Invoke(wParam.ToInt32());
                return IntPtr.Zero;
            }
            if (msg == WM_SHOW_REQUEST)
            {
                ShowRequested?.Invoke();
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

    public void Dispose()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterAll();
        Win32.DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }
}
