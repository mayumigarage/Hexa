using Hexa.Native;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Hexa.Services;

/// <summary>
/// ウィンドウを受け持つ。オーバーレイは物理モニターごとに 1 つずつで、マウスのあるモニターのものを出し入れする。
/// ふつうのウィンドウ (Ctrl+N) はいくつでも開け、閉じると消える。どちらも同じタブの組を見る。
/// </summary>
public sealed class WindowManager
{
    // キーは DisplayArea.DisplayId.Value。モニターを初めて使うときに作る。
    readonly Dictionary<ulong, MainWindow> _overlays = [];
    readonly List<MainWindow> _normals = [];

    /// <summary>ホットキー: 隠れていれば最前面に出し、すでに最前面なら隠す。</summary>
    public void ToggleOnCursorMonitor()
    {
        var area = AreaAtCursor();
        var window = GetOrCreateOverlay(area);
        if (window.IsShown && Win32.GetForegroundWindow() == window.Hwnd)
        {
            window.HideWindow();
        }
        else
        {
            window.ShowAndActivate(area);
        }
    }

    /// <summary>端のホットキー: その端に寄せて出す。同じ端ですでに最前面なら隠す。</summary>
    public void ToggleDockedOnCursorMonitor(DockSide side)
    {
        var area = AreaAtCursor();
        GetOrCreateOverlay(area).ToggleDocked(area, side);
    }

    public MainWindow ShowOnCursorMonitor()
    {
        var area = AreaAtCursor();
        var window = GetOrCreateOverlay(area);
        window.ShowAndActivate(area);
        return window;
    }

    /// <summary>起動したとき (と、もう一度起動されたとき) に出すウィンドウ (「設定」→「全般」)。出したウィンドウを返す。</summary>
    public MainWindow ShowStartupWindow()
    {
        if (SettingsStore.Current.LaunchWindow != StartupWindow.Normal)
        {
            return ShowOnCursorMonitor();
        }
        if (_normals.Count > 0)
        {
            var window = _normals[^1];
            window.ShowAndActivate(DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest));
            return window;
        }
        return OpenNormalWindow();
    }

    /// <summary>マウスのあるモニター (設定画面などを出す場所)。</summary>
    public static DisplayArea CursorArea() => AreaAtCursor();


    /// <summary>ふつうのウィンドウを、マウスのあるモニターに開く (開いているものがあれば少しずらす)。</summary>
    public MainWindow OpenNormalWindow()
    {
        var area = AreaAtCursor();
        var window = new MainWindow(WindowKind.Normal, area, _normals.Count);
        _normals.Add(window);
        window.Closed += (_, _) => _normals.Remove(window);
        window.ShowAndActivate(area);
        return window;
    }

    public void CloseAll()
    {
        foreach (var window in _overlays.Values.Concat(_normals).ToList()) window.CloseForExit();
        _overlays.Clear();
        _normals.Clear();
    }

    MainWindow GetOrCreateOverlay(DisplayArea area)
    {
        ulong key = area.DisplayId.Value;
        if (!_overlays.TryGetValue(key, out var window))
        {
            window = new MainWindow(WindowKind.Overlay, area);
            _overlays[key] = window;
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
