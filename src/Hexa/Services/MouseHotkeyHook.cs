using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>
/// マウスのボタン (中ボタン・サイドボタン) のホットキー。RegisterHotKey では受け取れないので、低レベル フックを使う。
/// フックが遅いとマウス全体が引っかかるので、UI とは別の専用スレッドに置く。割り当てがないときはフックしない。
/// 割り当てたボタンは、ほかのアプリには渡さない。管理者権限のアプリが前面のときは届かない。
/// </summary>
sealed class MouseHotkeyHook(Action<int> pressed)
{
    const int WH_MOUSE_LL = 14;
    const uint WM_QUIT = 0x0012;
    const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208, WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
    const uint VK_MBUTTON = 0x04, VK_XBUTTON1 = 0x05, VK_XBUTTON2 = 0x06;

    volatile Dictionary<Hotkey, int> _bindings = []; // 書き換えず、丸ごと差し替える
    readonly HashSet<uint> _swallowed = []; // 押したのを横取りしたボタン (離すのも渡さない)。フックのスレッドだけが使う
    Thread? _thread;
    uint _threadId;

    public static bool IsMouseButton(uint key) => key is VK_MBUTTON or VK_XBUTTON1 or VK_XBUTTON2;

    public bool Add(int id, Hotkey hotkey)
    {
        _bindings = new(_bindings) { [hotkey] = id };
        if (_thread is not null) return true;

        using var ready = new ManualResetEventSlim();
        bool hooked = false;
        var thread = new Thread(() =>
        {
            HookProc proc = Callback;
            var hook = SetWindowsHookEx(WH_MOUSE_LL, proc, Win32.GetModuleHandle(null), 0);
            _threadId = Win32.GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // WM_QUIT を受け取れるよう、メッセージ キューを先に作る
            hooked = hook != IntPtr.Zero;
            ready.Set();
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook);
            GC.KeepAlive(proc);
        }) { IsBackground = true, Name = "Hexa.MouseHook" };
        thread.Start();
        ready.Wait();
        if (hooked) _thread = thread;
        return hooked;
    }

    public void Clear()
    {
        _bindings = [];
        if (_thread is null) return;
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _thread = null;
        _swallowed.Clear();
    }

    IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = (int)wParam;
            if (message is WM_MBUTTONDOWN or WM_MBUTTONUP or WM_XBUTTONDOWN or WM_XBUTTONUP)
            {
                // MSLLHOOKSTRUCT の mouseData (pt の後ろ) の上位ワードが、サイドボタンの番号
                uint key = message is WM_MBUTTONDOWN or WM_MBUTTONUP ? VK_MBUTTON
                    : (Marshal.ReadInt32(lParam, 8) >> 16) == 1 ? VK_XBUTTON1 : VK_XBUTTON2;
                if (message is WM_MBUTTONUP or WM_XBUTTONUP)
                {
                    if (_swallowed.Remove(key)) return 1;
                }
                else if (_bindings.TryGetValue(new Hotkey(Modifiers(), key), out int id))
                {
                    _swallowed.Add(key);
                    pressed(id);
                    return 1;
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    static uint Modifiers()
    {
        static bool Down(int vk) => GetAsyncKeyState(vk) < 0;
        uint mods = 0;
        if (Down(0x11)) mods |= Win32.MOD_CONTROL;
        if (Down(0x12)) mods |= Win32.MOD_ALT;
        if (Down(0x10)) mods |= Win32.MOD_SHIFT;
        if (Down(0x5B) || Down(0x5C)) mods |= Win32.MOD_WIN;
        return mods;
    }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    static extern int GetMessage(out Win32.MSG msg, IntPtr hWnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    static extern bool PeekMessage(out Win32.MSG msg, IntPtr hWnd, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
}
