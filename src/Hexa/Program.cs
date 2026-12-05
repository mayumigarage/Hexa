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
            // パスを渡されたら (Explorer の「Hexa で開く」など)、動いている方の新しいタブで開かせる
            var paths = ExternalPaths(args);
            if (paths.Count == 0 || !paths.All(HotkeyService.SendPathToRunningInstance)) HotkeyService.SignalRunningInstance();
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

    /// <summary>起動時に渡された、開くフォルダー (かファイル) のパス。オプション (- や / で始まるもの) は除く。</summary>
    public static List<string> ExternalPaths(IEnumerable<string> args) =>
        args.Select(a => a.Trim().Trim('"'))
            .Where(a => a.Length > 0 && !a.StartsWith('-') && !(a.StartsWith('/') && !a.StartsWith("//")))
            .ToList();

}
