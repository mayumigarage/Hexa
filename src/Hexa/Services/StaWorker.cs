namespace Hexa.Services;

/// <summary>
/// Shell.Application (Explorer のスクリプト用の窓口) や、待ちの長い Windows の画面を、UI スレッドを止めずに動かす。
/// どちらも STA のスレッドが要る。
/// </summary>
internal static class StaWorker
{
    public static Task<T> Run<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    /// <summary>このスレッドに来たメッセージを、milliseconds の間処理する (Shell の動詞は、メッセージを処理しないと進まない)。</summary>
    public static void PumpMessages(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            while (Native.Win32.PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
            {
                Native.Win32.TranslateMessage(ref msg);
                Native.Win32.DispatchMessage(ref msg);
            }
            Thread.Sleep(10);
        }
    }

    public static dynamic CreateShell() =>
        Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
}
