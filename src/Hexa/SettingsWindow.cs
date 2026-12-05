using Hexa.Native;
using Hexa.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Hexa;

/// <summary>設定画面のページ。</summary>
public enum SettingsPage { General, Window, View, Behavior, Theme, Hotkeys, About }

/// <summary>
/// 設定画面 (1 つだけ。「その他」→「設定…」か Ctrl+,)。変えた値はその場で保存し、全ウィンドウに反映する。
/// 画面は項目が多いので、XAML ではなくコードで組み立てる (Card / ToggleCard などの部品を並べる)。
/// </summary>
public sealed partial class SettingsWindow : Window
{
    static SettingsWindow? _instance;

    /// <summary>設定画面を開く (開いていれば、そのページへ切り替えて前に出す)。</summary>
    public static void Open(SettingsPage page, DisplayArea near)
    {
        if (_instance is null)
        {
            _instance = new SettingsWindow(near);
            _instance.Closed += (_, _) => _instance = null;
        }
        _instance.Select(page);
        _instance.AppWindow.Show(true);
        _instance.Activate();
        Win32.ForceForeground(_instance._hwnd);
    }

    readonly IntPtr _hwnd;
    readonly Grid _root;
    readonly NavigationView _nav;
    readonly ScrollViewer _scroll;
    readonly StackPanel _content;
    readonly DispatcherQueueTimer _commitTimer;
    SettingsPage _page;

    // まとめて反映する変更 (スライダーを動かしている間に何度も保存しないように、少し待ってから)
    bool _pendingWindow, _pendingView, _pendingSave, _changingWindow;
    CustomThemeSetting? _pendingTheme;

    SettingsWindow(DisplayArea near)
    {
        Title = "Hexa の設定";
        _hwnd = WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Grid { Height = 40, Padding = new Thickness(16, 0, 0, 0), Background = new SolidColorBrush(Colors.Transparent) };
        titleBar.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE713", FontSize = 14 },
                new TextBlock { Text = "Hexa の設定", Style = Res<Style>("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center },
            },
        });
        _root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        _content = new StackPanel { Spacing = 4, MaxWidth = 920, Padding = new Thickness(28, 4, 28, 36) };
        _scroll = new ScrollViewer { Content = _content };
        _nav = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            IsPaneToggleButtonVisible = false,
            OpenPaneLength = 210,
            Content = _scroll,
        };
        (SettingsPage Page, string Text, string Glyph)[] pages =
        [
            (SettingsPage.General, "全般", "\uE80F"),
            (SettingsPage.Window, "ウィンドウの形と大きさ", "\uE7C4"),
            (SettingsPage.View, "表示", "\uE8FD"),
            (SettingsPage.Behavior, "操作", "\uE962"),
            (SettingsPage.Theme, "テーマ", "\uE790"),
            (SettingsPage.Hotkeys, "ホットキー", "\uE765"),
            (SettingsPage.About, "詳細", "\uE946"),
        ];
        foreach (var (page, text, glyph) in pages)
        {
            _nav.MenuItems.Add(new NavigationViewItem { Content = text, Icon = new FontIcon { Glyph = glyph }, Tag = page });
        }
        _nav.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem { Tag: SettingsPage page } && page != _page) Show(page);
        };
        Grid.SetRow(_nav, 1);
        _root.Children.Add(_nav);
        Content = _root;

        _commitTimer = DispatcherQueue.CreateTimer();
        _commitTimer.Interval = TimeSpan.FromMilliseconds(160);
        _commitTimer.IsRepeating = false;
        _commitTimer.Tick += (_, _) => Commit();

        MainWindow.SetAppIcon(AppWindow);
        // モニターの真ん中に、作業領域に収まる大きさで出す
        var work = near.WorkArea;

        AppWindow.Move(new PointInt32(work.X + 40, work.Y + 40));
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        int width = Math.Min(work.Width - 40, (int)(980 * scale)), height = Math.Min(work.Height - 40, (int)(760 * scale));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));

        ApplyTheme();
        ThemeService.Changed += ApplyTheme;
        App.HotkeyChanged += OnHotkeyChanged;
        SettingsStore.WindowChanged += SettingsStore_WindowChanged;
        Closed += (_, _) =>
        {
            Commit();
            ThemeService.Changed -= ApplyTheme;
            App.HotkeyChanged -= OnHotkeyChanged;
            SettingsStore.WindowChanged -= SettingsStore_WindowChanged;
        };
        _page = (SettingsPage)(-1);
    }

    void Select(SettingsPage page)
    {
        var item = _nav.MenuItems.OfType<NavigationViewItem>().First(i => Equals(i.Tag, page));
        if (!ReferenceEquals(_nav.SelectedItem, item)) _nav.SelectedItem = item; // SelectionChanged で Show
        else if (_page != page) Show(page);
    }

    void OnHotkeyChanged()
    {
        if (_page == SettingsPage.Hotkeys) Show(SettingsPage.Hotkeys);
    }

    void ApplyTheme()
    {
        var p = ThemeService.Current;
        if (p.IsStandard)
        {
            if (SystemBackdrop is not MicaBackdrop) SystemBackdrop = new MicaBackdrop();
            _root.ClearValue(Panel.BackgroundProperty);
            _root.RequestedTheme = ElementTheme.Default;
        }
        else
        {
            SystemBackdrop = null;
            _root.Background = new SolidColorBrush(p.Background);
            _root.RequestedTheme = p.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        }
        ThemeService.ApplyBrushes();
        MainWindow.ApplyCaptionButtonColors(AppWindow.TitleBar, p);
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = SettingsStore.Current.OverlayOnTop;
    }

    // ---- 変更の反映 ----

    void Commit()
    {
        _commitTimer.Stop();
        if (_pendingTheme is { } theme)
        {
            _pendingTheme = null;
            ThemeService.SaveCustom(theme);
        }
        if (_pendingWindow)
        {
            _pendingWindow = false;
            ChangeWindowHere(_ => { });
            if (_shapeDrag is null) UpdateShapePreview();
        }
        if (_pendingView)
        {
            _pendingView = false;
            SettingsStore.ChangeView(_ => { });
        }
        if (_pendingSave)
        {
            _pendingSave = false;
            SettingsStore.Save();
        }
    }

    void Later() { _commitTimer.Stop(); _commitTimer.Start(); }

    /// <summary>この画面からウィンドウの形を変える (自分で起こした WindowChanged では、ページを作り直さない)。</summary>
    void ChangeWindowHere(Action<AppSettings> change)
    {
        _changingWindow = true;
        try { SettingsStore.ChangeWindow(change); }
        finally { _changingWindow = false; }
    }

    /// <summary>
    /// ほかの所 (オーバーレイをマウスで動かす・大きさを変える、Ctrl+Alt+矢印、寄せる端のメニュー) でウィンドウの形が変わった。
    /// 「ウィンドウの形と大きさ」を開いていれば、今の値で作り直す (スクロールの位置はそのまま)。
    /// </summary>
    void SettingsStore_WindowChanged(object? sender, EventArgs e)
    {
        if (_changingWindow || _page != SettingsPage.Window) return;
        DispatcherQueue.TryEnqueue(RebuildWindowPage);
    }

    /// <summary>「ウィンドウの形と大きさ」を今の値で作り直す (スクロールの位置はそのまま)。</summary>
    void RebuildWindowPage()
    {
        if (_page != SettingsPage.Window) return;
        double offset = _scroll.VerticalOffset;
        Show(SettingsPage.Window);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,
            () => _scroll.ChangeView(null, offset, null, disableAnimation: true));
    }

    /// <summary>ウィンドウの形・大きさを変えた。</summary>
    void W(Action<AppSettings> change) { change(SettingsStore.Current); _pendingWindow = true; Later(); }
    /// <summary>一覧・サイドバーなどの見た目を変えた。</summary>
    void V(Action<AppSettings> change) { change(SettingsStore.Current); _pendingView = true; Later(); }
    /// <summary>見た目に関係しない設定 (保存だけ)。</summary>
    void P(Action<AppSettings> change) { change(SettingsStore.Current); _pendingSave = true; Later(); }

    /// <summary>一覧の項目を読み直す必要がある設定 (隠しファイル・色・縮小表示)。</summary>
    void Reload(Action<AppSettings> change)
    {
        SettingsStore.ChangeView(change);
        TabSet.Instance.RefreshAll();
    }

    // ---- ページ ----

    void Show(SettingsPage page)
    {
        Commit();
        _page = page;
        _content.Children.Clear();
        _shapePreview = null;
        switch (page)
        {
            case SettingsPage.General: BuildGeneral(); break;
            case SettingsPage.Window: BuildWindow(); break;
            case SettingsPage.View: BuildView(); break;
            case SettingsPage.Behavior: BuildBehavior(); break;
            case SettingsPage.Theme: BuildTheme(); break;
            case SettingsPage.Hotkeys: BuildHotkeys(); break;
            case SettingsPage.About: BuildAbout(); break;
        }
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    void BuildGeneral()
    {
        var s = SettingsStore.Current;
        PageTitle("全般");

        Section("起動");
        Add(ToggleCard("Windows にサインインしたら Hexa を起動する", "スタートアップに登録します (このユーザーだけ)。",
            "\uE7E8", StartupRegistration.IsEnabled, on =>
            {
                if (StartupRegistration.Set(on) is { } error) ShowMessage("スタートアップに登録できませんでした", error);
            }));
        Add(ToggleCard("起動したらウィンドウを表示する", "オフにすると、ホットキーを押すまで隠れたまま起動します。",
            "\uE7B3", s.ShowOnStartup, v => P(x => x.ShowOnStartup = v)));
        Add(ComboCard("起動したときに出すウィンドウ", "ホットキーで出すのは、いつもオーバーレイです。ふつうのウィンドウは「その他」→「新しいウィンドウ」か Ctrl+N でいくつでも開けます。", "\uE737",
            [(StartupWindow.Overlay, "オーバーレイ (画面の端に寄せる)"), (StartupWindow.Normal, "ふつうのウィンドウ")],
            s.LaunchWindow, v => P(x => x.LaunchWindow = v)));

        var pathBox = new TextBox { PlaceholderText = @"例: C:\Users\me\Work", Text = s.StartupPath, MinWidth = 300 };
        pathBox.LostFocus += (_, _) => P(x => x.StartupPath = pathBox.Text.Trim());
        var browse = new Button { Content = "参照…" };
        browse.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is { } folder)
            {
                pathBox.Text = folder;
                P(x => x.StartupPath = folder);
            }
        };
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pathBox, browse } };
        pathRow.Visibility = s.StartupFolder == StartupFolder.Custom ? Visibility.Visible : Visibility.Collapsed;
        Add(ComboCard("起動したときに開く場所", null, "\uE8B7",
            [(StartupFolder.LastTabs, "前回のタブ"), (StartupFolder.Home, "ホーム"), (StartupFolder.Computer, "PC"), (StartupFolder.Custom, "指定したフォルダー")],
            s.StartupFolder, v =>
            {
                P(x => x.StartupFolder = v);
                pathRow.Visibility = v == StartupFolder.Custom ? Visibility.Visible : Visibility.Collapsed;
            }, pathRow));

        Section("タブ");
        Add(ComboCard("新しいタブで開く場所", "Ctrl+T とタブの「+」のとき。", "\uE8A7",
            [(NewTabLocation.Current, "今のフォルダー"), (NewTabLocation.Home, "ホーム"), (NewTabLocation.Computer, "PC")],
            s.NewTabLocation, v => P(x => x.NewTabLocation = v)));
        Add(ToggleCard("最後のタブを閉じようとしたら、ウィンドウを隠す", "Ctrl+W をもう一度押すと隠れるようになります。",
            "\uE711", s.HideOnLastTabClose, v => P(x => x.HideOnLastTabClose = v)));

        Section("ウィンドウの出し入れ");
        Add(ToggleCard("ほかのアプリに切り替えたら隠す", "Explorer のポップアップのように、使い終わったら自動で引っ込めます。Hexa の中の画面 (設定・プロパティなど) へ移ったときは隠しません。",
            "\uE8A0", s.HideOnDeactivate, v => P(x => x.HideOnDeactivate = v)));
        Add(ToggleCard("タスクトレイにアイコンを出す", "Hexa が動いていることが分かります。クリックでウィンドウを出し、右クリックで設定・終了などを選べます。",
            "\uE9F5", s.ShowTrayIcon, v =>
            {
                P(x => x.ShowTrayIcon = v);
                ((App)Application.Current).ApplyTrayIcon();
            }));

        Section("Explorer との連携");
        Add(ToggleCard("Explorer の右クリックに「Hexa で開く」を出す", "フォルダー・フォルダーの何もない所・ドライブの右クリックに出し、選ぶと Hexa の新しいタブで開きます。"
            + "Windows 11 では「その他のオプションを確認」の中に出ます。このユーザーのレジストリ (HKCU) に登録します。",
            "\uE8A7", ExplorerIntegration.IsEnabled, on =>
            {
                if (ExplorerIntegration.Set(on) is { } error) ShowMessage("Explorer の右クリックに登録できませんでした", error);
            }));

    }

    // ---- ウィンドウの形と大きさ ----

    ShapePreviewCanvas? _shapePreview;

    void BuildWindow()
    {
        var s = SettingsStore.Current;
        PageTitle("ウィンドウの形と大きさ");
        Add(new TextBlock
        {
            Text = "ホットキーで出すオーバーレイ (各モニターに 1 つ) の置き方です。変えると、表示中のウィンドウにすぐ反映します。"
                + "オーバーレイの縁をドラッグすると大きさを、タブの右の空きを掴んで動かすと位置 (と、近くの端) を変えられ、その形を覚えます。",
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SecondaryTextStyle"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        // 見本: 作業領域と、寄せたウィンドウの位置
        _shapePreview = new ShapePreviewCanvas { Width = 320, Height = 180, Background = new SolidColorBrush(Colors.Transparent) };
        InitializeShapeDrag(_shapePreview);
        var previewSide = new ComboBox { MinWidth = 120 };
        foreach (var (side, text) in SideNames) previewSide.Items.Add(new ComboBoxItem { Content = text, Tag = side });
        previewSide.SelectedIndex = _previewSideIndex;
        previewSide.SelectionChanged += (_, _) => { _previewSideIndex = Math.Max(0, previewSide.SelectedIndex); UpdateShapePreview(); };
        _previewSideBox = previewSide;
        var previewCard = new Grid { ColumnSpacing = 20 };
        previewCard.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewCard.ColumnDefinitions.Add(new ColumnDefinition());
        previewCard.Children.Add(_shapePreview);
        var previewSideText = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "見本", Style = Res<Style>("BodyStrongTextBlockStyle") },
                new TextBlock { Text = "見本の四角をドラッグして大きさを変えられます。内側の縁で幅 (上下なら高さ)、両端で端に沿った長さ、真ん中を掴むと端に沿った位置が変わります。寄せる端を選ぶと、その形で表示します (端の選択は見本だけです)。", TextWrapping = TextWrapping.Wrap, Style = Res<Style>("SecondaryTextStyle") },
                previewSide,
            },
        };
        Grid.SetColumn(previewSideText, 1);
        previewCard.Children.Add(previewSideText);
        Add(CardBorder(previewCard));
        UpdateShapePreview();

        Section("寄せる端 (モニターごと)");
        var areas = DisplayArea.FindAll();
        ulong primary = DisplayArea.Primary?.DisplayId.Value ?? 0;
        for (int i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            string key = MainWindow.MonitorKey(area);
            var b = area.OuterBounds;
            string name = $"モニター {i + 1}" + (area.DisplayId.Value == primary ? " (メイン)" : "");
            Add(ComboCard(name, $"{b.Width} × {b.Height}、位置 ({b.X}, {b.Y})", "\uE7F4",
                SideNames, s.DockSides.GetValueOrDefault(key, DockSide.Right),
                v => W(x => x.DockSides[key] = v)));
        }
        Add(new TextBlock
        {
            Text = "ウィンドウの中では Ctrl+Alt+矢印キー で、そのモニターの寄せる端を変えられます。ホットキーで端を指定して出すこともできます (「ホットキー」)。",
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SecondaryCaptionTextStyle"),
            Margin = new Thickness(2, 2, 0, 0),
        });

        Section("大きさ");
        Add(NumberCard("幅 (左右に寄せたとき)", "拡大率 100% でのピクセル。モニターより広くはなりません。", "\uE76F",
            s.DockWidth, 240, 4000, 10, v => W(x => x.DockWidth = v)));
        Add(NumberCard("高さ (上下に寄せたとき)", "拡大率 100% でのピクセル。", "\uE76F",
            s.DockHeight, 200, 4000, 10, v => W(x => x.DockHeight = v)));
        Add(SliderCard("端に沿った長さ", "100% で端いっぱい。小さくすると、パネルのような形になります。", "\uE740",
            s.DockLength, 20, 100, 5, "%", v => W(x => x.DockLength = v)));
        Add(ComboCard("長さを縮めたときの位置", "左右に寄せたときは上・中央・下、上下に寄せたときは左・中央・右。", "\uE8E3",
            [(DockAlign.Start, "先頭 (上 / 左)"), (DockAlign.Center, "中央"), (DockAlign.End, "末尾 (下 / 右)"), (DockAlign.Custom, "マウスで決めた位置")],
            s.DockAlign, v => W(x => x.DockAlign = v)));
        Add(NumberCard("画面の端との間隔", "0 で端にぴったり付けます。間隔を空けると、浮いたパネルのようになります。", "\uE8A0",
            s.DockMargin, 0, 400, 2, v => W(x => x.DockMargin = v)));

        Section("形");
        Add(ComboCard("角の形", "Windows 11 の角の丸め。", "\uE71A",
            [(WindowCorner.Default, "Windows の既定"), (WindowCorner.Round, "丸くする"), (WindowCorner.RoundSmall, "少し丸くする"), (WindowCorner.Square, "丸めない (四角)")],
            s.Corner, v => W(x => x.Corner = v)));
        Add(SliderCard("不透明度 (オーバーレイ)", "下げると、後ろのウィンドウが透けて見えます。", "\uE706",
            s.Opacity, 30, 100, 5, "%", v => W(x => x.Opacity = v)));
        Add(SliderCard("不透明度 (ふつうのウィンドウ)", "Ctrl+N で開くウィンドウ。オーバーレイとは別に決められます。", "\uE706",
            s.NormalOpacity, 30, 100, 5, "%", v => W(x => x.NormalOpacity = v)));

        Section("動き");
        Add(ToggleCard("オーバーレイを常に手前に表示する", "最大化したウィンドウの上にも出て、ほかのウィンドウをクリックしても後ろに隠れません。", "\uE718",
            s.OverlayOnTop, v => { W(x => x.OverlayOnTop = v); ApplyTheme(); }));
        Add(ToggleCard("ウィンドウの縁をドラッグして大きさを変えられる", null, "\uE744",
            s.Resizable, v => W(x => x.Resizable = v)));
        Add(ToggleCard("マウスで変えた形を覚える", "オンにすると、縁をドラッグして変えた幅・高さ・長さと、動かした位置を、上の設定に書き戻します。", "\uE74E",
            s.RememberResize, v => W(x => x.RememberResize = v)));

        var reset = new Button { Content = "形と大きさを既定に戻す", Margin = new Thickness(0, 12, 0, 0) };
        reset.Click += (_, _) =>
        {
            var d = new AppSettings();
            ChangeWindowHere(x =>
            {
                x.DockWidth = d.DockWidth; x.DockHeight = d.DockHeight; x.DockLength = d.DockLength;
                x.DockAlign = d.DockAlign; x.DockOffset = d.DockOffset; x.DockMargin = d.DockMargin; x.Corner = d.Corner;
                x.Opacity = d.Opacity; x.NormalOpacity = d.NormalOpacity;
                x.OverlayOnTop = d.OverlayOnTop; x.Resizable = d.Resizable; x.RememberResize = d.RememberResize;
            });
            ApplyTheme();
            Show(SettingsPage.Window);
        };
        Add(reset);
    }

    ComboBox? _previewSideBox;

    static readonly (DockSide, string)[] SideNames =
        [(DockSide.Right, "右"), (DockSide.Left, "左"), (DockSide.Top, "上"), (DockSide.Bottom, "下")];

    void UpdateShapePreview()
    {
        if (_shapePreview is not { } canvas) return;
        var s = SettingsStore.Current;
        var side = (_previewSideBox?.SelectedItem as ComboBoxItem)?.Tag is DockSide picked ? picked : DockSide.Right;
        canvas.Children.Clear();
        // 1920×1080 のモニター (作業領域) を 1/6 にした見本
        const double k = 1 / 6.0, mw = 320, mh = 180;
        var screen = new Rectangle
        {
            Width = mw, Height = mh, RadiusX = 6, RadiusY = 6, StrokeThickness = 1,
            Stroke = Res<Brush>("CardStrokeColorDefaultBrush"), Fill = Res<Brush>("SubtleFillColorSecondaryBrush"),
        };
        canvas.Children.Add(screen);
        double margin = s.DockMargin * k;
        double availW = mw - margin * 2, availH = mh - margin * 2, len = s.DockLength / 100;
        bool vertical = side is DockSide.Left or DockSide.Right;
        double w = vertical ? Math.Min(availW, s.DockWidth * k) : availW * len;
        double h = vertical ? availH * len : Math.Min(availH, s.DockHeight * k);
        double Along(double avail, double size) => s.DockAlign switch
        {
            DockAlign.Start => 0,
            DockAlign.End => avail - size,
            DockAlign.Custom => (avail - size) * s.DockOffset / 100,
            _ => (avail - size) / 2,
        };
        double x = side switch { DockSide.Right => mw - margin - w, DockSide.Left => margin, _ => margin + Along(availW, w) };
        double y = side switch { DockSide.Bottom => mh - margin - h, DockSide.Top => margin, _ => margin + Along(availH, h) };
        double radius = s.Corner switch { WindowCorner.Square => 0, WindowCorner.RoundSmall => 2, _ => 4 };
        var window = new Rectangle
        {
            Width = Math.Max(4, w), Height = Math.Max(4, h), RadiusX = radius, RadiusY = radius,
            Fill = Res<Brush>("AccentFillColorDefaultBrush"), Opacity = 0.35 + 0.55 * (s.Opacity - 30) / 70,
            Stroke = Res<Brush>("AccentFillColorDefaultBrush"), StrokeThickness = 1.5,
        };
        Canvas.SetLeft(window, x);
        Canvas.SetTop(window, y);
        canvas.Children.Add(window);
        _shapeGeometry = new ShapeGeometry(side, k, mw, mh, margin, availW, availH, x, y, Math.Max(4, w), Math.Max(4, h));
    }

    // ---- 表示 ----

    void BuildView()
    {
        var s = SettingsStore.Current;
        PageTitle("表示");

        Section("ファイルの一覧");
        var clearModes = new Button { Content = "フォルダーごとの表示形式を消す" };
        void UpdateClearModes()
        {
            int count = SettingsStore.Current.FolderViewModes.Count;
            clearModes.IsEnabled = count > 0;
            ToolTipService.SetToolTip(clearModes, count > 0 ? $"{count} 個のフォルダーで、既定と違う表示形式を覚えています。" : "覚えているフォルダーはありません。");
        }
        UpdateClearModes();
        clearModes.Click += (_, _) =>
        {
            V(x => x.FolderViewModes.Clear());
            UpdateClearModes();
        };
        Add(ComboCard("表示形式の既定", "コマンド バーの「表示」で変えた形式は、そのフォルダーだけに覚えます (全ウィンドウ共通)。ここは、覚えていないフォルダーの形式です。", "\uE8A9",
            [(ViewMode.ExtraLargeIcons, "特大アイコン"), (ViewMode.LargeIcons, "大アイコン"), (ViewMode.MediumIcons, "中アイコン"),
             (ViewMode.SmallIcons, "小アイコン"), (ViewMode.Details, "詳細"), (ViewMode.Columns, "カラム")],
            s.ViewMode, v => V(x => x.ViewMode = v), clearModes));
        var editColumns = new Button { Content = "列の編集…" };
        editColumns.Click += async (_, _) => await MainWindow.ShowColumnEditorAsync(_root.XamlRoot, _root.ActualTheme);
        Add(Card("詳細表示の列", "出す列 (アクセス日時・拡張子・画像の大きさ・撮影日時・長さなど)、並び、幅を選びます。見出しの右クリックでも開けます。", "\uE8EF", editColumns));
        Add(ToggleCard("コンパクト表示", "行の高さと余白を詰めます。", "\uE8C4", s.Compact, v => V(x => x.Compact = v)));
        Add(ToggleCard("フォルダーをファイルより先に並べる", "オフにすると、フォルダーとファイルを混ぜて並べます。", "\uE8B7",
            s.FoldersFirst, v => V(x => x.FoldersFirst = v)));
        Add(ToggleCard("拡張子ごとにアイコンに色を付ける", "オフにすると、ファイルのアイコンは灰色になります (フォルダーとドライブはそのまま)。", "\uE790",
            s.ColorIcons, v => Reload(x => x.ColorIcons = v)));
        Add(ToggleCard("アイコンに拡張子の札を重ねる", "中アイコン以上のとき、ファイルのアイコンの下に「PNG」「DOCX」などの札を出します。縮小表示が出たものには出しません。", "",
            s.ShowExtensionBadges, v => V(x => x.ShowExtensionBadges = v)));
        Add(ToggleCard("画像などの縮小表示", "中アイコン以上のとき、画像・動画・PDF の中身を小さく出します。", "\uE8B9",
            s.ShowThumbnails, v => Reload(x => x.ShowThumbnails = v)));
        Add(ToggleCard("フォルダーの合計サイズ (ストレージ解析)", "「合計サイズ」の列を出し、中身の大きさを数えます。", "\uEDA2",
            s.ShowFolderSizes, v => V(x => x.ShowFolderSizes = v)));

        Section("隠しファイル");
        var systemCard = ToggleCard("保護されたシステム ファイルも表示する", "隠し属性とシステム属性の両方を持つもの (desktop.ini など)。", "\uE7BA",
            s.ShowSystem, v => Reload(x => x.ShowSystem = v));
        systemCard.IsHitTestVisible = s.ShowHidden;
        systemCard.Opacity = s.ShowHidden ? 1 : 0.5;
        Add(ToggleCard("隠しファイルを表示する", "Ctrl+H でも切り替えられます。", "\uED1A", s.ShowHidden, v =>
        {
            Reload(x => x.ShowHidden = v);
            systemCard.IsHitTestVisible = v;
            systemCard.Opacity = v ? 1 : 0.5;
        }));
        Add(systemCard);
        Add(ToggleCard("隠しファイルを薄く表示する", null, "\uE7B3", s.DimHidden, v => V(x => x.DimHidden = v)));

        Section("画面の部品");
        Add(ToggleCard("コマンド バー", "「新規作成・切り取り・コピー・貼り付け・名前の変更・共有・削除・並べ替え・表示」の段。", "\uE8B5",
            s.ShowCommandBar, v => V(x => x.ShowCommandBar = v)));
        Add(ToggleCard("ステータス バー", "項目の数と、選んでいる数を出す一番下の段。", "\uE8A1",
            s.ShowStatusBar, v => V(x => x.ShowStatusBar = v)));
        Add(ToggleCard("ステータス バーにホットキーの案内を出す", null, "\uE765",
            s.ShowHotkeyHint, v => V(x => x.ShowHotkeyHint = v)));
        Add(ToggleCard("「Explorer で開く」ボタン", "ツールバーの右側のボタン。", "\uE8A7",
            s.ShowExplorerButton, v => V(x => x.ShowExplorerButton = v)));
        Add(ToggleCard("アドレス バーをいつもパスの文字で出す", "オフのときは、フォルダーごとに区切って出します (クリックで文字に切り替え)。", "\uE8AC",
            s.ShowPathText, v => V(x => x.ShowPathText = v)));

        Section("サイドバー (ナビゲーション ウィンドウ)");
        Add(ToggleCard("サイドバーを表示する", "Ctrl+B でも切り替えられます。", "\uE700", s.SidebarOpen, v => V(x => x.SidebarOpen = v)));
        Add(ToggleCard("閉じたときもアイコンだけ残す", "サイドバーを閉じると、細い列にアイコンだけを並べます。オフにすると、すべて隠します。", "\uE8A0",
            s.SidebarIconsWhenClosed, v => V(x => x.SidebarIconsWhenClosed = v)));
        Add(NumberCard("サイドバーの幅", "ウィンドウが狭いときは 150 まで縮めます。", "\uE76F",
            s.SidebarWidth, 120, 600, 10, v => V(x => x.SidebarWidth = v)));
        Add(ToggleCard("クイック アクセス", "デスクトップ・ダウンロード・ドキュメントなどとごみ箱。", "\uE80F",
            s.ShowQuickAccess, v => V(x => x.ShowQuickAccess = v)));
        Add(ToggleCard("ピン留め", null, "\uE718", s.ShowPinned, v => V(x => x.ShowPinned = v)));
        Add(ToggleCard("「PC」の下にドライブを出す", "サイドバーの「PC」の横の矢印でも開閉できます。", "\uEDA2",
            s.SidebarDrivesExpanded, v => V(x => x.SidebarDrivesExpanded = v)));
        var resetIcons = new Button { Content = "すべて既定に戻す", IsEnabled = s.SidebarIcons.Count > 0 };
        resetIcons.Click += (_, _) =>
        {
            SettingsStore.ResetSidebarIcons();
            resetIcons.IsEnabled = false;
        };
        Add(Card("サイドバーのアイコン", "クイック アクセス・ピン留め・PC・ドライブの項目を右クリックして「アイコンを変更…」で、記号と色を変えられます。", "", resetIcons));

        Section("分割 (区画)");
        Add(new TextBlock
        {
            Text = "Alt を押しながら、タブの「+」・フォルダーのダブルクリック・サイドバーの項目をクリックすると、今のタブを分割して開きます (4 つまで)。"
                + "区画のバーを掴んで、別の区画の上下左右へ動かせます。",
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SecondaryTextStyle"),
            Margin = new Thickness(0, 0, 0, 4),
        });
        Add(NumberCard("区画の最小の幅", "これより狭くなるときは、使ってから長い区画 (同じなら右のもの) から細い帯に縮めます。帯をクリックすると広がります。", "\uE76F",
            s.MinPaneWidth, 120, 2000, 10, v => V(x => x.MinPaneWidth = v)));
        Add(NumberCard("区画の最小の高さ", "縦に並べたときの、縮めるまでの高さ。", "\uE76F",
            s.MinPaneHeight, 100, 2000, 10, v => V(x => x.MinPaneHeight = v)));
    }

    // ---- 操作 ----

    void BuildBehavior()
    {
        var s = SettingsStore.Current;
        PageTitle("操作");

        Section("開く");
        Add(ToggleCard("ZIP・7z・RAR を開いたら、その場に展開する", "オフにすると、関連付けられたアプリで開きます。右クリックの「すべて展開」はいつでも使えます。", "\uF012",
            s.ExtractOnOpen, v => P(x => x.ExtractOnOpen = v)));

        Section("キーボードとマウス");
        Add(ToggleCard("文字を打って、その名前の項目へ移る", "一覧で文字キーを押したとき。", "\uE765",
            s.TypeToSelect, v => P(x => x.TypeToSelect = v)));
        Add(ComboCard("Backspace キー", null, "\uE750",
            [(true, "前のフォルダーに戻る"), (false, "上のフォルダーへ")],
            s.BackspaceGoesBack, v => P(x => x.BackspaceGoesBack = v)));
        Add(ToggleCard("マウスの戻る・進むボタンでフォルダーを移る", "オフにすると、サイド ボタンを押しても何もしません (ホットキーに割り当てたボタンは別)。", "\uE962",
            s.MouseBackForward, v => P(x => x.MouseBackForward = v)));

        Section("プレビュー (Space)");
        Add(NumberCard("動画・音声で ← → を押したときに動かす秒数", null, "\uE768",
            s.MediaSeekSeconds, 1, 600, 1, v => P(x => x.MediaSeekSeconds = v)));

        Section("新規作成");
        var name = new TextBox { Text = s.NewFolderName, MinWidth = 220 };
        name.LostFocus += (_, _) => P(x => x.NewFolderName = string.IsNullOrWhiteSpace(name.Text) ? "新しいフォルダー" : name.Text.Trim());
        Add(Card("新しいフォルダーの名前", "Ctrl+Shift+N で作るときの、最初の名前。", "\uE8F4", name));
    }

    // ---- テーマ ----

    /// <summary>編集中の配色 (自分で作ったもの)。</summary>
    CustomThemeSetting? _editing;

    void BuildTheme()
    {
        PageTitle("テーマ");
        Add(new TextBlock
        {
            Text = "配色を選ぶか、自分で作って色を自由に変えられます。変えた色は、すべてのウィンドウにすぐ反映します。",
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SecondaryTextStyle"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        Section("配色");
        foreach (var preset in ThemeService.Presets) Add(ThemeRow(preset));

        var create = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = "\uE710", FontSize = 14 }, new TextBlock { Text = "今の配色をもとに新しいテーマを作る" } } },
            Margin = new Thickness(0, 8, 0, 0),
        };
        create.Click += (_, _) =>
        {
            int n = SettingsStore.Current.CustomThemes.Count + 1;
            var theme = ThemeService.ToCustom(ThemeService.Current, ThemeService.NewCustomId(), $"マイ テーマ {n}",
                _root.ActualTheme == ElementTheme.Dark);
            ThemeService.SaveCustom(theme);
            StartEditing(theme);
        };
        Add(create);

        if (_editing is { } editing && SettingsStore.Current.CustomThemes.Any(t => t.Id == editing.Id))
        {
            BuildThemeEditor(editing);
        }
    }

    void StartEditing(CustomThemeSetting theme)
    {
        _editing = theme.Clone();
        ThemeService.Change(theme.Id);
        Show(SettingsPage.Theme);
        // 編集欄まで送る
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _scroll.ChangeView(null, _scroll.ScrollableHeight, null));
    }

    FrameworkElement ThemeRow(ThemePreset preset)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var radio = new RadioButton { GroupName = "theme", IsChecked = ThemeService.Current.Id == preset.Id, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, preset.Name);
        radio.Checked += (_, _) =>
        {
            if (ThemeService.Current.Id == preset.Id) return;
            ThemeService.Change(preset.Id);
            if (_editing is not null && _editing.Id != preset.Id) _editing = null;
            Show(SettingsPage.Theme);
        };
        grid.Children.Add(radio);

        var swatch = Swatch(preset);
        Grid.SetColumn(swatch, 1);
        grid.Children.Add(swatch);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = preset.Name });
        text.Children.Add(new TextBlock
        {
            Text = preset.IsStandard ? "Windows の明暗・アクセント色と Mica の背景" : (preset.IsDark ? "暗い" : "明るい") + (preset.IsCustom ? "・自分で作った配色" : ""),
            Style = Res<Style>("SecondaryCaptionTextStyle"),
        });
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (preset.IsCustom)
        {
            var edit = new Button { Content = "編集" };
            edit.Click += (_, _) =>
            {
                if (SettingsStore.Current.CustomThemes.FirstOrDefault(t => t.Id == preset.Id) is { } theme) StartEditing(theme);
            };
            var delete = new Button { Content = "削除" };
            delete.Click += async (_, _) =>
            {
                if (!await ConfirmAsync($"「{preset.Name}」を削除しますか?", "この配色を使っていたときは「標準」に戻ります。", "削除")) return;
                ThemeService.DeleteCustom(preset.Id);
                if (_editing?.Id == preset.Id) _editing = null;
                Show(SettingsPage.Theme);
            };
            buttons.Children.Add(edit);
            buttons.Children.Add(delete);
        }
        else
        {
            var copy = new Button { Content = "複製して編集" };
            copy.Click += (_, _) =>
            {
                var theme = ThemeService.ToCustom(preset, ThemeService.NewCustomId(), $"{(preset.IsStandard ? "標準" : preset.Name)} のコピー",
                    _root.ActualTheme == ElementTheme.Dark);
                ThemeService.SaveCustom(theme);
                StartEditing(theme);
            };
            buttons.Children.Add(copy);
        }
        Grid.SetColumn(buttons, 3);
        grid.Children.Add(buttons);
        return CardBorder(grid);
    }

    static FrameworkElement Swatch(ThemePreset p)
    {
        if (p.IsStandard)
        {
            return new Border
            {
                Width = 72, Height = 32, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
                Child = new FontIcon { Glyph = "\uE7F8", FontSize = 16 },
            };
        }
        var panel = new Grid { Width = 72, Height = 32, CornerRadius = new CornerRadius(4) };
        for (int i = 0; i < 3; i++) panel.ColumnDefinitions.Add(new ColumnDefinition());
        Color[] colors = [p.Strip, p.Background, p.Surface];
        for (int i = 0; i < 3; i++)
        {
            var cell = new Border { Background = new SolidColorBrush(colors[i]) };
            Grid.SetColumn(cell, i);
            panel.Children.Add(cell);
        }
        var dot = new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(p.Accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumnSpan(dot, 3);
        panel.Children.Add(dot);
        return new Border { BorderThickness = new Thickness(1), BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"), CornerRadius = new CornerRadius(5), Child = panel };
    }

    void BuildThemeEditor(CustomThemeSetting theme)
    {
        Section($"「{theme.Name}」を編集");
        var name = new TextBox { Text = theme.Name, MinWidth = 240 };
        name.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) return;
            theme.Name = name.Text.Trim();
            QueueTheme(theme);
        };
        Add(Card("名前", null, "\uE8AC", name));
        Add(ToggleCard("暗いテーマ", "オンで暗い配色 (文字は白)、オフで明るい配色 (文字は黒)。本文の文字色は Windows の白 / 黒のままです。", "\uE708",
            theme.IsDark, v => { theme.IsDark = v; QueueTheme(theme); }));

        (string Label, string Desc, Func<string> Get, Action<string> Set)[] rows =
        [
            ("タブの段", "一番上のタブが並ぶ所。", () => theme.Strip, v => theme.Strip = v),
            ("背景", "ツールバー・コマンド バー・サイドバー・選んでいるタブ。", () => theme.Background, v => theme.Background = v),
            ("一覧の背景", "ファイルの一覧とターミナル。", () => theme.Surface, v => theme.Surface = v),
            ("浮いた部品", "メニュー・ダイアログ・プレビュー・ツールチップ。", () => theme.Raised, v => theme.Raised = v),
            ("ボタンの文字", "最小化・閉じるのボタンとターミナルの文字。", () => theme.Text, v => theme.Text = v),
            ("控えめな文字", "見出し・説明・ステータス バー。", () => theme.TextSecondary, v => theme.TextSecondary = v),
            ("さらに控えめな文字", "空のフォルダーの案内など。", () => theme.TextTertiary, v => theme.TextTertiary = v),
            ("アクセント", "選択・ボタン・入力欄の下線。", () => theme.Accent, v => theme.Accent = v),
            ("アクセントの文字", "グループの見出し・リンク。", () => theme.AccentText, v => theme.AccentText = v),
            ("アクセントの上の文字", "アクセント色のボタンの文字。", () => theme.OnAccent, v => theme.OnAccent = v),
            ("フォルダーのアイコン", "空にすると既定の黄色。", () => theme.Folder, v => theme.Folder = v),
        ];
        foreach (var row in rows) Add(ColorCard(row.Label, row.Desc, row.Get, row.Set, theme));

        var done = new Button { Content = "編集を終える", Margin = new Thickness(0, 12, 0, 0) };
        done.Click += (_, _) =>
        {
            Commit();
            _editing = null;
            Show(SettingsPage.Theme);
        };
        Add(done);
    }

    void QueueTheme(CustomThemeSetting theme)
    {
        _pendingTheme = theme;
        Later();
    }

    FrameworkElement ColorCard(string label, string desc, Func<string> get, Action<string> set, CustomThemeSetting theme)
    {
        var hex = new TextBox { Text = get(), Width = 110, FontFamily = new FontFamily("Cascadia Mono, Consolas"), PlaceholderText = "#RRGGBB" };
        var swatchFill = new SolidColorBrush(ThemeService.ParseColor(get(), Colors.Transparent));
        var swatch = new Border
        {
            Width = 40, Height = 24, CornerRadius = new CornerRadius(4), Background = swatchFill,
            BorderThickness = new Thickness(1), BorderBrush = Res<Brush>("ControlStrokeColorDefaultBrush"),
        };
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsMoreButtonVisible = true,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            Color = ThemeService.ParseColor(get(), Colors.Gray),
        };
        bool updating = false;
        void Apply(string value)
        {
            set(value);
            swatchFill.Color = ThemeService.ParseColor(value, Colors.Transparent);
            QueueTheme(theme);
        }
        picker.ColorChanged += (_, args) =>
        {
            if (updating) return;
            updating = true;
            string value = ThemeService.ToHex(args.NewColor);
            hex.Text = value;
            Apply(value);
            updating = false;
        };
        hex.TextChanged += (_, _) =>
        {
            if (updating) return;
            string text = hex.Text.Trim();
            if (text.Length == 0)
            {
                // 「フォルダーのアイコン」だけは空にできる (既定の色)
                if (label == "フォルダーのアイコン") Apply("");
                return;
            }
            var color = ThemeService.ParseColor(text, Colors.Transparent);
            if (color.A == 0) return;
            updating = true;
            picker.Color = color;
            Apply(ThemeService.ToHex(color));
            updating = false;
        };
        var button = new Button { Padding = new Thickness(4), Content = swatch, Flyout = new Flyout { Content = picker } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{label}の色を選ぶ");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hex, $"{label}の色");
        var control = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { button, hex } };
        return Card(label, desc, null, control);
    }

    // ---- ホットキー ----

    void BuildHotkeys()
    {
        var s = SettingsStore.Current;
        PageTitle("ホットキー");
        Add(new TextBlock
        {
            Text = "どのアプリを使っているときでも効くキーです。マウスのあるモニターにウィンドウを出します。キーのほか、マウスのサイド ボタン・中ボタンも割り当てられます。",
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SecondaryTextStyle"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        Section("割り当て");
        string Text(Hotkey? h) => h is null ? "なし" : HotkeyText.Format(h);
        Add(Card("表示 / 隠す", "押すと最前面に出し、もう一度押すと隠します。", "\uE7C4",
            new TextBlock { Text = Text(new Hotkey(s.HotkeyModifiers, s.HotkeyKey)), Style = Res<Style>("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center }));
        foreach (var (side, name) in new[] { (DockSide.Left, "左に寄せて出す"), (DockSide.Right, "右に寄せて出す"), (DockSide.Top, "上に寄せて出す"), (DockSide.Bottom, "下に寄せて出す") })
        {
            Add(Card(name, "そのモニターで寄せる端も変わります。同じ端で出ているときに押すと隠します。", side switch
            {
                DockSide.Left => "\uE76B", DockSide.Right => "\uE76C", DockSide.Top => "\uE70E", _ => "\uE70D",
            }, new TextBlock { Text = Text(s.DockHotkeys.GetValueOrDefault(side)), Style = Res<Style>("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center }));
        }
        if (App.HotkeyFailed)
        {
            Add(new InfoBar { Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false, Message = App.HotkeyHint });
        }
        var change = new Button { Content = "ホットキーを変更…", Style = Res<Style>("AccentButtonStyle"), Margin = new Thickness(0, 8, 0, 0) };
        change.Click += async (_, _) => await MainWindow.ShowHotkeyDialogAsync(_root.XamlRoot, _root.ActualTheme);
        Add(change);

        Section("ウィンドウの中のショートカット");
        (string Keys, string Action)[] shortcuts =
        [
            ("Ctrl+Alt+← / → / ↑ / ↓", "このモニターで寄せる端を変える"),
            ("Ctrl+,", "設定を開く"),
            ("Ctrl+T / Ctrl+W", "新しいタブ / タブを閉じる"),
            ("Ctrl+Tab / Ctrl+Shift+Tab", "次 / 前のタブ"),
            ("Alt+← / Alt+→ / Alt+↑", "戻る / 進む / 上へ"),
            ("Ctrl+L / Alt+D", "パスを入力"),
            ("Ctrl+F / Ctrl+E / F3", "このフォルダー内を絞り込み"),
            ("Ctrl+B", "サイドバーの表示 / 非表示"),
            ("Ctrl+H", "隠しファイルの表示 / 非表示"),
            ("Ctrl+@", "ターミナル"),
            ("Space", "プレビュー"),
            ("Ctrl+X / C / V", "切り取り / コピー / 貼り付け"),
            ("Ctrl+Z", "元に戻す"),
            ("F2", "名前の変更"),
            ("Delete / Shift+Delete", "ごみ箱へ / 完全に削除"),
            ("Ctrl+Shift+N", "新しいフォルダー"),
            ("Ctrl+Shift+C", "パスのコピー"),
            ("Alt+Enter", "プロパティ"),
            ("F5", "最新の情報に更新"),
        ];
        var table = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        table.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < shortcuts.Length; i++)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var keys = new TextBlock { Text = shortcuts[i].Keys, FontFamily = new FontFamily("Cascadia Mono, Consolas, Yu Gothic UI") };
            var action = new TextBlock { Text = shortcuts[i].Action, Style = Res<Style>("SecondaryTextStyle") };
            Grid.SetRow(keys, i);
            Grid.SetRow(action, i);
            Grid.SetColumn(action, 1);
            table.Children.Add(keys);
            table.Children.Add(action);
        }
        Add(CardBorder(table));
    }

    // ---- 詳細 ----

    void BuildAbout()
    {
        PageTitle("詳細");
        Section("設定ファイル");
        var openFolder = new Button { Content = "フォルダーを開く" };
        openFolder.Click += (_, _) => ShellLauncher.Open(SettingsStore.Folder);
        Add(Card("保存場所", SettingsStore.FilePathForDisplay, "\uE8B7", openFolder));

        var reset = new Button { Content = "既定に戻す" };
        reset.Click += async (_, _) =>
        {
            if (!await ConfirmAsync("設定を既定に戻しますか?",
                "表示・操作・ウィンドウの形とテーマが既定に戻ります。タブ・ピン留め・ホットキー・寄せる端・列・自分で作ったテーマは残ります。", "既定に戻す"))
            {
                return;
            }
            SettingsStore.ResetPreferences();
            ThemeService.Change(ThemeService.StandardId);
            TabSet.Instance.RefreshAll();
            ApplyTheme();
            Show(SettingsPage.About);
        };
        Add(Card("設定を既定に戻す", null, "\uE777", reset));

        BuildUpdateSection();

        Section("Hexa について");
        string version = UpdateService.CurrentVersion.ToString(3);
        Add(Card("Hexa", $"マルチモニター用ファイルマネージャー  バージョン {version}", "\uE946", new Border()));
        Add(Card("同梱しているもの", "7-Zip 26.06 の 7z.dll (LGPL + unRAR の制限)、xterm.js 6.0.0 (MIT)", "\uE8F1", new Border()));
    }

    // ---- アップデート ----

    void BuildUpdateSection()
    {
        var s = SettingsStore.Current;
        Section("アップデート");

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Res<Style>("SecondaryCaptionTextStyle") };
        status.Text = s.LastUpdateCheck == default ? "まだ確認していません。"
            : $"最後の確認: {s.LastUpdateCheck.ToLocalTime():yyyy/MM/dd HH:mm}";
        var check = new Button { Content = "更新を確認" };
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            status.Text = "確認しています…";
            try
            {
                var info = await UpdateService.CheckAsync();
                if (info is null)
                {
                    status.Text = $"最新の版です ({UpdateService.CurrentVersion.ToString(3)})。";
                    return;
                }
                status.Text = $"新しい版 {info.Version.ToString(3)} があります。";
                await Controls.UpdateDialog.ShowAsync(_root.XamlRoot, _root.ActualTheme, info);
            }
            catch (InvalidOperationException ex)
            {
                status.Text = ex.Message;
            }
            catch (Exception ex)
            {
                App.Log(ex);
                status.Text = $"確認できませんでした: {ex.Message}";
            }
            finally
            {
                check.IsEnabled = true;
            }
        };
        Add(Card($"Hexa {UpdateService.CurrentVersion.ToString(3)}", $"GitHub ({UpdateService.Repository}) の Releases の最新版と比べます。", "\uE895", check, status));
        Add(ToggleCard("起動したら新しい版を確認する", "1 日に 1 回まで。見つかったらウィンドウの上に案内を出します。", "\uE823",
            s.AutoCheckUpdates, v => P(x => x.AutoCheckUpdates = v)));

        // 非公開のリポジトリを読むためのトークン (Windows の資格情報に保存し、設定ファイルには書かない)
        var token = new PasswordBox { PlaceholderText = UpdateService.HasToken ? "保存済み (変えるときだけ入力)" : "github_pat_…", Width = 260 };
        var save = new Button { Content = "保存" };
        var remove = new Button { Content = "削除", IsEnabled = UpdateService.HasToken };
        save.Click += (_, _) =>
        {
            if (token.Password.Trim().Length == 0) return;
            UpdateService.SaveToken(token.Password);
            token.Password = "";
            token.PlaceholderText = "保存済み (変えるときだけ入力)";
            remove.IsEnabled = true;
        };
        remove.Click += (_, _) =>
        {
            UpdateService.SaveToken(null);
            token.PlaceholderText = "github_pat_…";
            remove.IsEnabled = false;
        };
        var tokenRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { token, save, remove } };
        Add(Card("GitHub のトークン", "リポジトリが非公開の間だけ必要です。そのリポジトリの Contents を読み取りにした fine-grained トークンを入れます。Windows の資格情報に保存します。", "\uE8D7", tokenRow));
    }

    // ---- 部品 ----

    static T Res<T>(string key) => (T)Application.Current.Resources[key];

    void Add(UIElement element) => _content.Children.Add(element);

    void PageTitle(string text) =>
        Add(new TextBlock { Text = text, Style = Res<Style>("TitleTextBlockStyle"), Margin = new Thickness(0, 12, 0, 12) });

    void Section(string text) =>
        Add(new TextBlock { Text = text, Style = Res<Style>("BodyStrongTextBlockStyle"), Margin = new Thickness(2, 18, 0, 6) });

    static Border CardBorder(UIElement child) => new()
    {
        Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(16, 12, 16, 12),
        Child = child,
    };

    /// <summary>設定 1 項目の枠: 左にアイコン、名前と説明、右に操作の部品。extra は下に足す部品。</summary>
    static Border Card(string title, string? description, string? glyph, FrameworkElement control, FrameworkElement? extra = null)
    {
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 40 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (glyph is not null) grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (description is not null)
        {
            text.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Style = Res<Style>("SecondaryCaptionTextStyle") });
        }
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 2);
        grid.Children.Add(control);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, title);
        if (extra is not null)
        {
            extra.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(extra, 1);
            Grid.SetColumn(extra, 1);
            Grid.SetColumnSpan(extra, 2);
            grid.Children.Add(extra);
        }
        return CardBorder(grid);
    }

    static Border ToggleCard(string title, string? description, string glyph, bool value, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsOn = value, MinWidth = 0, OnContent = "オン", OffContent = "オフ" };
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return Card(title, description, glyph, toggle);
    }

    static Border ComboCard<T>(string title, string? description, string glyph, (T Value, string Text)[] options, T value, Action<T> set,
        FrameworkElement? extra = null)
    {
        var combo = new ComboBox { MinWidth = 200 };
        foreach (var (v, text) in options)
        {
            combo.Items.Add(new ComboBoxItem { Content = text, Tag = v });
            if (EqualityComparer<T>.Default.Equals(v, value)) combo.SelectedIndex = combo.Items.Count - 1;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T picked }) set(picked);
        };
        return Card(title, description, glyph, combo, extra);
    }

    static Border NumberCard(string title, string? description, string glyph, double value, double min, double max, double step, Action<double> set)
    {
        var box = new NumberBox
        {
            Value = value, Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, MinWidth = 160,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
        };
        box.ValueChanged += (_, args) =>
        {
            if (double.IsNaN(args.NewValue)) return;
            set(Math.Clamp(Math.Round(args.NewValue), min, max));
        };
        return Card(title, description, glyph, box);
    }

    static Border SliderCard(string title, string? description, string glyph, double value, double min, double max, double step, string unit, Action<double> set)
    {
        var label = new TextBlock { Text = $"{value:0}{unit}", MinWidth = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = value, Width = 200, TickFrequency = step, IsThumbToolTipEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, args) =>
        {
            label.Text = $"{args.NewValue:0}{unit}";
            set(args.NewValue);
        };
        return Card(title, description, glyph, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { slider, label } });
    }

    async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, _hwnd);
        try
        {
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return null;
        }
    }

    async Task<bool> ConfirmAsync(string title, string message, string primary)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.ActualTheme,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    async void ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
            XamlRoot = _root.XamlRoot,
            RequestedTheme = _root.ActualTheme,
        };
        await dialog.ShowAsync();
    }
}

/// <summary>「Windows にサインインしたら起動」(HKCU の Run キー)。</summary>
static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "Hexa";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>登録・解除する。失敗したらその理由。</summary>
    public static string? Set(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return ex.Message;
        }
    }
}
