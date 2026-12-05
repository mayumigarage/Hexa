using Hexa.Native;
using Hexa.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Hexa;

// オーバーレイの画面の端に寄せる配置 (マウスで動かした・大きさを変えたら、その形を覚えて寄せ直す)、
// ふつうのウィンドウの配置、幅に合わせた表示、ホットキーの登録。
public sealed partial class MainWindow
{
    // 幅・高さ・長さ・余白などは設定 (「設定」→「ウィンドウ」) から読む
    string _monitorKey = "";
    RectInt32 _dockRect;
    DockSide _placedSide;
    /// <summary>ふつうのウィンドウを、初めて出すときに最大化する。</summary>
    bool _maximizeOnShow;

    bool IsNarrowWindow => Root.ActualWidth is > 0 and < 800;

    /// <summary>ウィンドウの種類ごとの初めの設定。オーバーレイは出すたびに PlaceOn で置く。</summary>
    void InitializeWindowKind(DisplayArea area, int cascade)
    {
        _monitorKey = MonitorKey(area);
        if (IsOverlay)
        {
            // オーバーレイは設定で決めた大きさで出すので、最大化・最小化はしない (ふつうのウィンドウと役目を分ける)
            if (AppWindow.Presenter is OverlappedPresenter overlay)
            {
                overlay.IsMaximizable = false;
                overlay.IsMinimizable = false;
            }
            InstallWindowHook();
            ApplyWindowStyle();
            return;
        }
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
        }
        PlaceNormal(area, cascade);
        _maximizeOnShow = SettingsStore.Current.NormalMaximized && cascade == 0;
        ApplyWindowStyle();
    }

    /// <summary>ふつうのウィンドウの置き場所: 前に閉じたときの位置と大きさ。なければ画面の中央。2 つ目からは少しずらす。</summary>
    void PlaceNormal(DisplayArea area, int cascade)
    {
        var s = SettingsStore.Current;
        var work = area.WorkArea;
        AppWindow.Move(new PointInt32(work.X, work.Y));
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        RectInt32 rect;
        var saved = new RectInt32(s.NormalX, s.NormalY, s.NormalWidth, s.NormalHeight);
        if (s.NormalWidth > 0 && s.NormalHeight > 0 && DisplayArea.GetFromRect(saved, DisplayAreaFallback.None) is not null)
        {
            rect = saved;
            work = DisplayArea.GetFromRect(saved, DisplayAreaFallback.Nearest).WorkArea;
        }
        else
        {
            int w = Math.Min(work.Width - 40, (int)(1100 * scale)), h = Math.Min(work.Height - 40, (int)(720 * scale));
            rect = new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
        }
        int step = (int)(32 * scale) * (cascade % 8);
        rect.X = Math.Clamp(rect.X + step, work.X, Math.Max(work.X, work.X + work.Width - rect.Width));
        rect.Y = Math.Clamp(rect.Y + step, work.Y, Math.Max(work.Y, work.Y + work.Height - rect.Height));
        AppWindow.MoveAndResize(rect);
    }

    /// <summary>ふつうのウィンドウの位置と大きさを覚える (次に開くときに使う)。</summary>
    void RememberNormalBounds()
    {
        if (IsOverlay || AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var s = SettingsStore.Current;
        s.NormalMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (presenter.State == OverlappedPresenterState.Restored)
        {
            s.NormalX = AppWindow.Position.X;
            s.NormalY = AppWindow.Position.Y;
            s.NormalWidth = AppWindow.Size.Width;
            s.NormalHeight = AppWindow.Size.Height;
        }
        SettingsStore.Save();
    }

    internal static string MonitorKey(DisplayArea area)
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
        var s = SettingsStore.Current;

        // DPI が違うモニターへ移ると大きさが変わるので、先に移動してから大きさを決める
        AppWindow.Move(new PointInt32(work.X, work.Y));
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        int margin = (int)(s.DockMargin * scale);
        // 余白を引いた残り。端に沿った向きは、長さ (%) と置き場所で決める
        int availW = Math.Max(200, work.Width - margin * 2), availH = Math.Max(200, work.Height - margin * 2);
        double length = s.DockLength / 100;
        int width, height;
        if (IsVertical(side))
        {
            width = Math.Min(availW, (int)(s.DockWidth * scale));
            height = (int)(availH * length);
        }
        else
        {
            width = (int)(availW * length);
            height = Math.Min(availH, (int)(s.DockHeight * scale));
        }
        int Along(int avail, int size) => s.DockAlign switch
        {
            DockAlign.Start => 0,
            DockAlign.End => avail - size,
            DockAlign.Custom => (int)Math.Round((avail - size) * s.DockOffset / 100),
            _ => (avail - size) / 2,
        };
        int x = side switch
        {
            DockSide.Right => work.X + work.Width - margin - width,
            DockSide.Left => work.X + margin,
            _ => work.X + margin + Along(availW, width),
        };
        int y = side switch
        {
            DockSide.Bottom => work.Y + work.Height - margin - height,
            DockSide.Top => work.Y + margin,
            _ => work.Y + margin + Along(availH, height),
        };
        _dockRect = new RectInt32(x, y, width, height);
        AppWindow.MoveAndResize(_dockRect);
        ApplyWindowStyle();
    }

    /// <summary>
    /// 角の形・不透明度・最前面・大きさの変更 (「設定」→「ウィンドウ」)。不透明度はオーバーレイとふつうのウィンドウで別。
    /// 角の形・最前面・大きさの変更の可否は、オーバーレイだけ。
    /// </summary>
    void ApplyWindowStyle()
    {
        var s = SettingsStore.Current;
        int corner = IsOverlay ? (int)s.Corner : 0;
        Win32.DwmSetWindowAttribute(Hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        double opacity = IsOverlay ? s.Opacity : s.NormalOpacity;
        long ex = Win32.GetWindowLongPtr(Hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if (opacity < 100)
        {
            if ((ex & Win32.WS_EX_LAYERED) == 0) Win32.SetWindowLongPtr(Hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex | Win32.WS_EX_LAYERED));
            Win32.SetLayeredWindowAttributes(Hwnd, 0, (byte)Math.Round(opacity * 255 / 100), Win32.LWA_ALPHA);
        }
        else if ((ex & Win32.WS_EX_LAYERED) != 0)
        {
            Win32.SetWindowLongPtr(Hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex & ~Win32.WS_EX_LAYERED));
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = IsOverlay && s.OverlayOnTop;
            presenter.IsResizable = !IsOverlay || s.Resizable;
        }
    }

    /// <summary>設定でウィンドウの形が変わったら、出ているオーバーレイをすぐ置き直す。</summary>
    void SettingsStore_WindowChanged(object? sender, EventArgs e)
    {
        ApplyWindowStyle();
        if (!IsOverlay || !IsShown || _inSizeMove) return;
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored } presenter) presenter.Restore();
        PlaceOn(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        SnapToEdge();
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

    /// <summary>手で変えた幅 (高さ) を設定に残す (「手で変えた大きさを覚える」のとき)。</summary>
    void RememberThickness()
    {
        if (!SettingsStore.Current.RememberResize) return;
        if (!IsShown || AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        if (!TryGetFrame(out var frame)) return;
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        var s = SettingsStore.Current;
        if (IsVertical(_placedSide))
        {
            double width = Math.Round((frame.Right - frame.Left) / scale);
            if (Math.Abs(width - Math.Min(s.DockWidth, _dockRect.Width / scale)) < 3) return;
            s.DockWidth = width;
        }
        else
        {
            double height = Math.Round((frame.Bottom - frame.Top) / scale);
            if (Math.Abs(height - Math.Min(s.DockHeight, _dockRect.Height / scale)) < 3) return;
            s.DockHeight = height;
        }
        s.Clamp();
        SettingsStore.Save();
    }

    // ---- オーバーレイをマウスで動かす・大きさを変える ----

    Win32.SubclassProc? _subclass;
    Win32.RECT _sizeMoveStart;
    bool _inSizeMove;

    void InstallWindowHook()
    {
        _subclass = WindowSubclassProc;
        Win32.SetWindowSubclass(Hwnd, _subclass, 1, 0);
    }

    void RemoveWindowHook()
    {
        if (_subclass is null) return;
        Win32.RemoveWindowSubclass(Hwnd, _subclass, 1);
        _subclass = null;
    }

    IntPtr WindowSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == Win32.WM_ENTERSIZEMOVE)
        {
            _inSizeMove = true;
            if (TryGetFrame(out var frame)) _sizeMoveStart = frame;
        }
        else if (msg == Win32.WM_EXITSIZEMOVE)
        {
            _inSizeMove = false;
            DispatcherQueue.TryEnqueue(Overlay_SizeMoveEnded);
        }
        return Win32.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// オーバーレイをマウスで動かした・大きさを変えたあと。端との間の厚み (幅・高さ)、端に沿った長さ (%) と位置を覚え、
    /// 端へ寄せ直す。別の端の近くへ動かしたら、このモニターで寄せる端をそちらに変える。
    /// </summary>
    void Overlay_SizeMoveEnded()
    {
        if (!IsOverlay || !IsShown || !SettingsStore.Current.RememberResize) return;
        if (AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        if (!TryGetFrame(out var frame)) return;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        var work = area.WorkArea;
        var s = SettingsStore.Current;
        double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
        int margin = (int)(s.DockMargin * scale);
        int availW = Math.Max(200, work.Width - margin * 2), availH = Math.Max(200, work.Height - margin * 2);
        int width = frame.Right - frame.Left, height = frame.Bottom - frame.Top;
        bool resized = Math.Abs(width - (_sizeMoveStart.Right - _sizeMoveStart.Left)) > 2
            || Math.Abs(height - (_sizeMoveStart.Bottom - _sizeMoveStart.Top)) > 2;
        bool moved = Math.Abs(frame.Left - _sizeMoveStart.Left) > 2 || Math.Abs(frame.Top - _sizeMoveStart.Top) > 2;
        if (!resized && !moved) return;

        string key = MonitorKey(area);
        var side = s.DockSides.GetValueOrDefault(key, DockSide.Right);
        if (!resized)
        {
            // 動かしただけなら、一番近い端へ寄せる。今の端から大きく離したときだけ、寄せる端を変える
            var distances = new (DockSide Side, int Distance)[]
            {
                (DockSide.Left, frame.Left - work.X), (DockSide.Right, work.X + work.Width - frame.Right),
                (DockSide.Top, frame.Top - work.Y), (DockSide.Bottom, work.Y + work.Height - frame.Bottom),
            };
            int current = distances.First(d => d.Side == side).Distance;
            var nearest = distances.MinBy(d => d.Distance);
            if (nearest.Side != side && current > 96 * scale) side = nearest.Side;
        }

        SettingsStore.ChangeWindow(settings =>
        {
            if (side != settings.DockSides.GetValueOrDefault(key, DockSide.Right))
            {
                settings.DockSides[key] = side;
                return; // 端を変えたときは、その端での前の形で寄せる
            }
            bool vertical = IsVertical(side);
            int along = vertical ? height : width;
            int avail = vertical ? availH : availW;
            if (resized)
            {
                if (vertical) settings.DockWidth = Math.Round(width / scale);
                else settings.DockHeight = Math.Round(height / scale);
                settings.DockLength = Math.Clamp(Math.Round(Math.Min(avail, along) * 100.0 / avail), 20, 100);
            }
            int length = (int)(avail * Math.Clamp(settings.DockLength, 20, 100) / 100);
            int free = avail - length;
            if (free > 1)
            {
                int start = vertical ? frame.Top - work.Y - margin : frame.Left - work.X - margin;
                settings.DockAlign = DockAlign.Custom;
                settings.DockOffset = Math.Clamp(Math.Round(start * 100.0 / free), 0, 100);
            }
        });
        // 形が変わらなくても、端にぴったり寄せ直す
        PlaceOn(area);
        SnapToEdge();
    }

    void InitializeDockMenu()
    {
        // ウィンドウの中では Ctrl+Alt+矢印 で寄せる端を変えられる (AddKeyboardShortcuts)
        (DockSide Side, string Text, string Key)[] sides =
        [
            (DockSide.Right, "右", "Ctrl+Alt+→"), (DockSide.Left, "左", "Ctrl+Alt+←"),
            (DockSide.Top, "上", "Ctrl+Alt+↑"), (DockSide.Bottom, "下", "Ctrl+Alt+↓"),
        ];
        foreach (var (side, text, key) in sides)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, Tag = side, KeyboardAcceleratorTextOverride = key };
            item.Click += (_, _) => DockTo(side);
            DockMenu.Items.Add(item);
        }
        DockMenu.Items.Add(new MenuFlyoutSeparator());
        var resizable = new ToggleMenuFlyoutItem { Text = "マウスで大きさを変える" };
        ToolTipService.SetToolTip(resizable, "ウィンドウの縁をドラッグして大きさを、タブの右の空きを掴んで位置を変えられます。変えた形は覚えます。");
        resizable.Click += (_, _) => SettingsStore.ChangeWindow(s => s.Resizable = resizable.IsChecked);
        DockMenu.Items.Add(resizable);
        var reset = new MenuFlyoutItem { Text = "大きさと位置を元に戻す" };
        reset.Click += (_, _) => SettingsStore.ChangeWindow(s =>
        {
            var defaults = new AppSettings();
            s.DockWidth = defaults.DockWidth;
            s.DockHeight = defaults.DockHeight;
            s.DockLength = defaults.DockLength;
            s.DockAlign = defaults.DockAlign;
            s.DockOffset = defaults.DockOffset;
        });
        DockMenu.Items.Add(reset);
        ((MenuFlyout)MoreButton.Flyout).Opening += (_, _) =>
        {
            foreach (var item in DockMenu.Items.OfType<ToggleMenuFlyoutItem>())
            {
                if (item.Tag is DockSide side) item.IsChecked = side == Side;
            }
            resizable.IsChecked = SettingsStore.Current.Resizable;
        };
    }

    /// <summary>端のホットキー。寄せる端はメニューで選んだときと同じように、このモニターの設定として覚える。</summary>
    public void ToggleDocked(DisplayArea area, DockSide side)
    {
        string key = MonitorKey(area);
        bool sameSide = SettingsStore.Current.DockSides.GetValueOrDefault(key, DockSide.Right) == side;
        if (sameSide && IsShown && Win32.GetForegroundWindow() == Hwnd)
        {
            HideWindow();
            return;
        }
        if (!sameSide)
        {
            RememberThickness();
            SettingsStore.Current.DockSides[key] = side;
            SettingsStore.Save();
        }
        ShowAndActivate(area);
    }

    /// <summary>このモニターで寄せる端を変えて、すぐに寄せ直す (オーバーレイだけ)。</summary>
    void DockTo(DockSide side)
    {
        if (!IsOverlay) return;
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
        UpdateSearchLayout();
    }

    // ---- ホットキーの登録 ----

    void UpdateHotkeyHint()
    {
        HintText.Text = App.HotkeyHint;
        if (App.HotkeyFailed) HintText.Foreground = new SolidColorBrush(Colors.OrangeRed);
        else HintText.ClearValue(TextBlock.ForegroundProperty); // スタイルの色 (ウィンドウの明暗に従う) に戻す
    }

    async void HotkeyMenu_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        app.SuspendHotkey();
        try
        {
            await ShowDialogAsync(CreateHotkeyDialog());
        }
        finally
        {
            app.RestoreHotkey();
        }
    }

    /// <summary>
    /// 「ホットキーを登録」の画面を、ほかのウィンドウ (設定画面) から出す。
    /// 出している間は今のホットキーを外しておく。
    /// </summary>
    internal static async Task ShowHotkeyDialogAsync(XamlRoot root, ElementTheme theme)
    {
        var app = (App)Application.Current;
        var dialog = CreateHotkeyDialog();
        dialog.XamlRoot = root;
        dialog.RequestedTheme = theme;
        app.SuspendHotkey();
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            app.RestoreHotkey();
        }
    }

    /// <summary>表示 / 隠すと、左右上下に寄せるホットキーを入力してもらう画面。「登録」で登録して保存する。</summary>
    static ContentDialog CreateHotkeyDialog()
    {
        var app = (App)Application.Current;
        var s = SettingsStore.Current;
        (DockSide? Side, string Text)[] targets =
        [
            (null, "表示 / 隠す"), (DockSide.Left, "左に寄せる"), (DockSide.Right, "右に寄せる"),
            (DockSide.Top, "上に寄せる"), (DockSide.Bottom, "下に寄せる"),
        ];
        var values = new Hotkey?[targets.Length];
        var boxes = new TextBox[targets.Length];
        int active = 0; // マウスのボタンを割り当てる行 (最後に入力欄を選んだ行)

        const string guide = "割り当てる欄を選んで、キーかマウスのサイドボタン・中ボタンを押してください。";
        const string bareWarning = "修飾キーなしの割り当ては、ほかのアプリでもそのキー (ボタン) が使えなくなります。";
        var message = new TextBlock { Text = guide, TextWrapping = TextWrapping.Wrap };
        var rows = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        void Assign(int row, Hotkey? hotkey)
        {
            values[row] = hotkey;
            boxes[row].Text = hotkey is null ? "" : HotkeyText.Format(hotkey);
            bool bare = hotkey is { Modifiers: 0 } && hotkey.Key is < (uint)VirtualKey.F1 or > (uint)VirtualKey.F24;
            message.Text = bare ? bareWarning : guide;
        }

        for (int i = 0; i < targets.Length; i++)
        {
            int row = i;
            var (side, text) = targets[i];
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            var box = boxes[i] = new TextBox { IsReadOnly = true, MinWidth = 180, PlaceholderText = "なし" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, text);
            box.GotFocus += (_, _) => active = row;
            box.PreviewKeyDown += (_, args) =>
            {
                // 修飾キーなしの Tab / Enter / Esc (と Shift+Tab) は、ダイアログの操作のままにする
                uint mods = CurrentModifiers();
                var pressed = args.Key;
                if (pressed is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu
                    or VirtualKey.LeftWindows or VirtualKey.RightWindows
                    or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift or VirtualKey.RightShift
                    or VirtualKey.LeftMenu or VirtualKey.RightMenu
                    || (int)pressed == 229) return; // 229 は IME が処理中のキー
                if (mods == 0 && pressed is VirtualKey.Tab or VirtualKey.Enter or VirtualKey.Escape) return;
                if (mods == Win32.MOD_SHIFT && pressed == VirtualKey.Tab) return;
                args.Handled = true;
                Assign(row, new Hotkey(mods, (uint)pressed));
            };
            // PrintScreen はキーを離したときしか届かない
            box.PreviewKeyUp += (_, args) =>
            {
                if (args.Key != VirtualKey.Snapshot) return;
                args.Handled = true;
                Assign(row, new Hotkey(CurrentModifiers(), (uint)args.Key));
            };
            Grid.SetRow(label, i);
            Grid.SetRow(box, i);
            Grid.SetColumn(box, 1);
            rows.Children.Add(label);
            rows.Children.Add(box);

            if (side is null)
            {
                Assign(row, new Hotkey(s.HotkeyModifiers, s.HotkeyKey));
                continue; // 表示 / 隠すは、外せない
            }
            Assign(row, s.DockHotkeys.GetValueOrDefault(side.Value));
            var clear = new Button { Content = "解除" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(clear, $"{text}の割り当てを解除");
            clear.Click += (_, _) => Assign(row, null);
            Grid.SetRow(clear, i);
            Grid.SetColumn(clear, 2);
            rows.Children.Add(clear);
        }
        message.Text = guide;

        var dialog = new ContentDialog
        {
            Title = "ホットキーを登録",
            Content = new StackPanel { Spacing = 10, MinWidth = 340, Children = { message, rows } },
            PrimaryButtonText = "登録",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };
        boxes[0].Loaded += (_, _) => boxes[0].Focus(FocusState.Programmatic);
        dialog.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            var props = args.GetCurrentPoint(dialog).Properties;
            VirtualKey? button = props.PointerUpdateKind switch
            {
                PointerUpdateKind.MiddleButtonPressed => VirtualKey.MiddleButton,
                PointerUpdateKind.XButton1Pressed => VirtualKey.XButton1,
                PointerUpdateKind.XButton2Pressed => VirtualKey.XButton2,
                _ => null,
            };
            if (button is null) return;
            args.Handled = true;
            Assign(active, new Hotkey(CurrentModifiers(), (uint)button.Value));
        }), true);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var toggle = values[0]!;
            var docks = new Dictionary<DockSide, Hotkey>();
            for (int i = 1; i < targets.Length; i++)
            {
                if (values[i] is { } hotkey) docks[targets[i].Side!.Value] = hotkey;
            }
            var duplicate = values.OfType<Hotkey>().GroupBy(h => h).FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
            {
                args.Cancel = true;
                message.Text = $"{HotkeyText.Format(duplicate.Key)} が重なっています。別のキーにしてください。";
                return;
            }
            var failed = app.TryChangeHotkeys(toggle, docks);
            if (failed.Count == 0) return;
            args.Cancel = true;
            message.Text = $"{string.Join("、", failed.Select(HotkeyText.Format))} は他で使われていて登録できません。別のキーにしてください。";
        };
        return dialog;
    }

    internal static uint CurrentModifiers()
    {
        uint mods = 0;
        if (IsDown(VirtualKey.Control)) mods |= Win32.MOD_CONTROL;
        if (IsDown(VirtualKey.Menu)) mods |= Win32.MOD_ALT;
        if (IsDown(VirtualKey.Shift)) mods |= Win32.MOD_SHIFT;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) mods |= Win32.MOD_WIN;
        return mods;
    }
}
