using Hexa.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Hexa;

public static class Program
{
    const string MutexName = "Hexa.SingleInstance.6f1c9a52";

    [STAThread]
    static void Main(string[] args)
    {
        // Hexa は 1 つだけ動かす。2 つ目は、動いている方にウィンドウを出させて終わる。
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            HotkeyService.SignalRunningInstance();
            return;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
