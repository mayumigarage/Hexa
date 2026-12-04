using Hexa.Native;
using Hexa.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Hexa;

// 画面の端に寄せる配置、幅に合わせた表示、ホットキーの登録。
public sealed partial class MainWindow
{
    /// <summary>左右に寄せたときの幅と、上下に寄せたときの高さ (拡大率 100% でのピクセル)。</summary>
    const double DefaultDockWidth = 460, DefaultDockHeight = 380;

    // 手で大きさを変えたら、次に出すときもその大きさにする (終了するまで)
    double _dockWidth = DefaultDockWidth, _dockHeight = DefaultDockHeight;
    string _monitorKey = "";
    RectInt32 _dockRect;
    DockSide _placedSide;

    bool _narrowColumns;
    bool IsNarrowWindow => Root.ActualWidth is > 0 and < 800;

    static string MonitorKey(DisplayArea area)
    {
        var b = area.OuterBounds;
        return $"{b.X},{b.Y},{b.Width}x{b.Height}";
    }

    DockSide Side => SettingsStore.Current.DockSides.GetValueOrDefault(_monitorKey, DockSide.Right);

    static bool IsVertical(DockSide side) => side is DockSide.Left or DockSide.Right;

    void PlaceOn(DisplayArea area)
    {
        _monitorKey = MonitorKey(area);
        var side = _placedSide = Side;
        var work = area.WorkArea;

        // DPI が違うモニターへ移ると大きさが変わるので、先に移動してから大きさを決める
        AppWindow.Move(new PointInt32(work.X, work.Y));
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        int width = IsVertical(side) ? Math.Min(work.Width, (int)(_dockWidth * scale)) : work.Width;
        int height = IsVertical(side) ? work.Height : Math.Min(work.Height, (int)(_dockHeight * scale));
        int x = side == DockSide.Right ? work.X + work.Width - width : work.X;
        int y = side == DockSide.Bottom ? work.Y + work.Height - height : work.Y;
        _dockRect = new RectInt32(x, y, width, height);
        AppWindow.MoveAndResize(_dockRect);
    }

    /// <summary>
    /// ウィンドウの枠には見えない余白があり、そのままだと端との間にすき間ができるので、その分を広げる。
    /// 余白は表示してからでないと分からない。
    /// </summary>
    void SnapToEdge()
    {
        if (!TryGetFrame(out var frame) || !Win32.GetWindowRect(Hwnd, out var window)) return;
        int left = frame.Left - window.Left, top = frame.Top - window.Top;
        int right = window.Right - frame.Right, bottom = window.Bottom - frame.Bottom;
        AppWindow.MoveAndResize(new RectInt32(_dockRect.X - left, _dockRect.Y - top,
            _dockRect.Width + left + right, _dockRect.Height + top + bottom));
    }

    bool TryGetFrame(out Win32.RECT frame) =>
        Win32.DwmGetWindowAttribute(Hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out frame,
            System.Runtime.InteropServices.Marshal.SizeOf<Win32.RECT>()) == 0;

    void RememberThickness()
    {
        if (!IsShown || AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        if (!TryGetFrame(out var frame)) return;
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        if (IsVertical(_placedSide)) _dockWidth = (frame.Right - frame.Left) / scale;
        else _dockHeight = (frame.Bottom - frame.Top) / scale;
    }

    void InitializeDockMenu()
    {
        (DockSide Side, string Text)[] sides =
            [(DockSide.Right, "右"), (DockSide.Left, "左"), (DockSide.Top, "上"), (DockSide.Bottom, "下")];
        foreach (var (side, text) in sides)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, Tag = side };
            item.Click += (_, _) => DockTo(side);
            DockMenu.Items.Add(item);
        }
        ((MenuFlyout)MoreButton.Flyout).Opening += (_, _) =>
        {
            foreach (var item in DockMenu.Items.OfType<ToggleMenuFlyoutItem>()) item.IsChecked = Equals(item.Tag, Side);
        };
    }

    /// <summary>このモニターで寄せる端を変えて、すぐに寄せ直す。</summary>
    void DockTo(DockSide side)
    {
        // ほかのモニターへ手で動かしていたら、いまあるモニターの設定にする
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        RememberThickness();
        SettingsStore.Current.DockSides[MonitorKey(area)] = side;
        SettingsStore.Save();
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored } presenter)
        {
            presenter.Restore();
        }
        PlaceOn(area);
        SnapToEdge();
    }

    void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplySidebarWidth();
        if (NeedsNarrowColumns() != _narrowColumns) ApplyColumns();
    }

    bool NeedsNarrowColumns() => Root.ActualWidth > 0 && Root.ActualWidth - SidebarColumn.Width.Value < 640;

    // ---- ホットキーの登録 ----

    void UpdateHotkeyHint()
    {
        HintText.Text = App.HotkeyHint;
        if (App.HotkeyFailed) HintText.Foreground = new SolidColorBrush(Colors.OrangeRed);
        else HintText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
    }

    async void HotkeyMenu_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        var s = SettingsStore.Current;
        uint modifiers = s.HotkeyModifiers, key = s.HotkeyKey;

        var box = new TextBox { Text = HotkeyText.Format(modifiers, key), IsReadOnly = true, MinWidth = 320 };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        const string guide = "使いたいキーを押してください (Ctrl / Alt / Win と組み合わせるか、F1～F24)。";
        message.Text = guide;
        var dialog = new ContentDialog
        {
            Title = "ホットキーを登録",
            Content = new StackPanel { Spacing = 8, Children = { message, box } },
            PrimaryButtonText = "登録",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        box.PreviewKeyDown += (_, args) =>
        {
            var pressed = args.Key;
            if (pressed is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu
                or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;

            uint mods = 0;
            if (IsDown(VirtualKey.Control)) mods |= Win32.MOD_CONTROL;
            if (IsDown(VirtualKey.Menu)) mods |= Win32.MOD_ALT;
            if (IsDown(VirtualKey.Shift)) mods |= Win32.MOD_SHIFT;
            if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) mods |= Win32.MOD_WIN;

            // 修飾キーなしの Tab / Enter / Esc などは、ダイアログの操作のままにする
            bool functionKey = pressed is >= VirtualKey.F1 and <= VirtualKey.F24;
            if (!functionKey && (mods & ~Win32.MOD_SHIFT) == 0) return;

            args.Handled = true;
            modifiers = mods;
            key = (uint)pressed;
            box.Text = HotkeyText.Format(modifiers, key);
            message.Text = guide;
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (app.TryChangeHotkey(modifiers, key)) return;
            args.Cancel = true;
            app.SuspendHotkey();
            message.Text = $"{HotkeyText.Format(modifiers, key)} は他で使われていて登録できません。別のキーを押してください。";
        };

        app.SuspendHotkey();
        try
        {
            await ShowDialogAsync(dialog);
        }
        finally
        {
            app.RestoreHotkey();
        }
    }
}
