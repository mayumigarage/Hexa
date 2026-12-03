using Hexa.Native;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Hexa.Services;

/// <summary>物理モニターごとに 1 つずつウィンドウを持ち、マウスのあるモニターのものを出し入れする。</summary>
public sealed class WindowManager
{
    // キーは DisplayArea.DisplayId.Value。モニターを初めて使うときに作る。
    readonly Dictionary<ulong, MainWindow> _windows = [];

    /// <summary>ホットキー: 隠れていれば最前面に出し、すでに最前面なら隠す。</summary>
    public void ToggleOnCursorMonitor()
    {
        var area = AreaAtCursor();
        var window = GetOrCreate(area);
        if (window.IsShown && Win32.GetForegroundWindow() == window.Hwnd)
        {
            window.HideWindow();
        }
        else
        {
            window.ShowAndActivate(area);
        }
    }

    public void ShowOnCursorMonitor()
    {
        var area = AreaAtCursor();
        GetOrCreate(area).ShowAndActivate(area);
    }

    public void CloseAll()
    {
        foreach (var window in _windows.Values.ToList()) window.CloseForExit();
        _windows.Clear();
    }

    MainWindow GetOrCreate(DisplayArea area)
    {
        ulong key = area.DisplayId.Value;
        if (!_windows.TryGetValue(key, out var window))
        {
            window = new MainWindow(area);
            _windows[key] = window;
        }
        return window;
    }

    static DisplayArea AreaAtCursor()
    {
        Win32.GetCursorPos(out var p);
        var area = DisplayArea.GetFromPoint(new PointInt32(p.X, p.Y), DisplayAreaFallback.Nearest);
        App.Trace($"cursor=({p.X},{p.Y}) area={area.OuterBounds.X},{area.OuterBounds.Y} {area.OuterBounds.Width}x{area.OuterBounds.Height}");
        return area;
    }
}
