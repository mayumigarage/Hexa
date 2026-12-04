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
    const int HotkeyId = 1;
    const uint WM_SHOW_REQUEST = Win32.WM_APP + 1;

    readonly Win32.WndProc _wndProc; // GC に回収されないよう保持する
    IntPtr _hwnd;
    bool _registered;

    public event Action? HotkeyPressed;
    public event Action? ShowRequested;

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
    }

    public bool Register(uint modifiers, uint virtualKey)
    {
        if (_hwnd == IntPtr.Zero) return false;
        Unregister();
        _registered = Win32.RegisterHotKey(_hwnd, HotkeyId, modifiers | Win32.MOD_NOREPEAT, virtualKey);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) Win32.UnregisterHotKey(_hwnd, HotkeyId);
        _registered = false;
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

    IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                HotkeyPressed?.Invoke();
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
        Unregister();
        Win32.DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }
}
