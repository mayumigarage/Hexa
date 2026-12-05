using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Hexa.Models;
using Hexa.Native;
using Hexa.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Hexa;

/// <summary>ウィンドウの種類。オーバーレイはモニターごとに 1 つで画面の端に寄せ、ホットキーで出し入れする。</summary>
public enum WindowKind { Overlay, Normal }

/// <summary>
/// Hexa のウィンドウ。オーバーレイ (1 台のモニターを受け持ち、端に寄せてホットキーで出し入れする) と、
/// ふつうのウィンドウ (Ctrl+N。自由に動かせ、閉じると消える) の 2 種類がある。
/// タブの組と各タブの区画・フォルダーは TabSet を通して全ウィンドウで共有し、どのタブ・区画を見ているかはウィンドウごとに持つ。
/// オーバーレイは閉じるボタンでは隠すだけで、終了はメニューの「Hexa を終了」から。
/// </summary>
public sealed partial class MainWindow : Window
{
    readonly TabSet _tabs = TabSet.Instance;
    /// <summary>このウィンドウで見ているタブ。</summary>
    TabState _tab;
    bool _allowClose;
    bool _syncingTabs;

    public WindowKind Kind { get; }
    public bool IsOverlay => Kind == WindowKind.Overlay;
    public IntPtr Hwnd { get; }
    public bool IsShown => AppWindow.IsVisible;

    /// <summary>選んでいる区画のフォルダー。ツールバー・コマンド バー・右クリックの操作は、この区画に対して行う。</summary>
    NavigationState _nav => _pane.Nav;
    /// <summary>選んでいる区画の一覧。</summary>
    ListView FileList => _pane.List;
    /// <summary>選んでいる区画で、いま一覧に出している並び (絞り込み・並べ替え・グループ化の後)。</summary>
    List<FileEntry> _view => _pane.View;

    public MainWindow(WindowKind kind, DisplayArea area, int cascade = 0)
    {
        Kind = kind;
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.Closing += AppWindow_Closing;
        SetAppIcon(AppWindow);

        // 白いタイトルバーをなくし、タブの段をタイトルバーにする (背景の Mica がそのまま見える)
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragArea);
        Root.Loaded += (_, _) => ReserveCaptionButtons();
        Root.SizeChanged += (_, _) => ReserveCaptionButtons();
        InitializeWindowKind(area, cascade);

        foreach (var list in new[] { QuickList, PinnedList, PcList, DriveList })
        {
            list.ItemContainerTransitions = new TransitionCollection();
            list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Sidebar_PointerPressedForMiddle), true);
        }
        RefreshSidebarLists();
        UpdateHotkeyHint();
        App.HotkeyChanged += UpdateHotkeyHint;
        InitializeDockMenu();
        Root.SizeChanged += Root_SizeChanged;
        JobList.ItemsSource = JobService.Jobs;

        foreach (var tab in _tabs.Tabs) Tabs.TabItems.Add(CreateTabItem(tab));
        UpdateTabClosable();
        _tab = _tabs.LastActive ?? _tabs.Tabs[0];
        _pane = EnsurePaneView(_tab.Primary);
        SelectTabItem(_tab);

        _tabs.TabAdded += TabSet_TabAdded;
        _tabs.TabRemoved += TabSet_TabRemoved;
        _tabs.PaneChanged += TabSet_PaneChanged;
        _tabs.PaneError += TabSet_PaneError;
        _tabs.LayoutChanged += TabSet_LayoutChanged;
        _tabs.DrivesChanged += TabSet_DrivesChanged;
        _tabs.TabsReordered += TabSet_TabsReordered;
        _tabs.TabChanged += TabSet_TabChanged;
        SettingsStore.PinnedChanged += SettingsStore_PinnedChanged;
        SettingsStore.SidebarIconsChanged += SettingsStore_SidebarIconsChanged;
        UpdateService.UpdateFound += ShowUpdateBar;
        if (UpdateService.Available is { } update) ShowUpdateBar(update);
        SettingsStore.ViewChanged += SettingsStore_ViewChanged;
        FolderSizeService.Changed += FolderSizeService_Changed;
        ThemeService.Changed += ApplyTheme;
        ThemeService.ListChanged += InitializeThemeMenu;
        SettingsStore.WindowChanged += SettingsStore_WindowChanged;
        Activated += MainWindow_Activated;
        Closed += (_, _) =>
        {
            _tabs.TabAdded -= TabSet_TabAdded;
            _tabs.TabRemoved -= TabSet_TabRemoved;
            _tabs.PaneChanged -= TabSet_PaneChanged;
            _tabs.PaneError -= TabSet_PaneError;
            _tabs.LayoutChanged -= TabSet_LayoutChanged;
            _tabs.DrivesChanged -= TabSet_DrivesChanged;
            _tabs.TabsReordered -= TabSet_TabsReordered;
            _tabs.TabChanged -= TabSet_TabChanged;
            SettingsStore.PinnedChanged -= SettingsStore_PinnedChanged;
            SettingsStore.SidebarIconsChanged -= SettingsStore_SidebarIconsChanged;
            UpdateService.UpdateFound -= ShowUpdateBar;
            SettingsStore.ViewChanged -= SettingsStore_ViewChanged;
            FolderSizeService.Changed -= FolderSizeService_Changed;
            ThemeService.Changed -= ApplyTheme;
            ThemeService.ListChanged -= InitializeThemeMenu;
            SettingsStore.WindowChanged -= SettingsStore_WindowChanged;
            App.HotkeyChanged -= UpdateHotkeyHint;
            foreach (var pv in _paneViews.Values) FolderSizeService.Unwatch(pv);
            ClosePreview();
            _terminal?.Dispose();
            RemoveWindowHook();
        };

        // 「新規作成」の一覧を先に読んでおく (レジストリを全部見るので、少し時間がかかる)
        _ = ShellNewService.GetKindsAsync();
        AddKeyboardShortcuts();
        InitializeThemeMenu();
        InitializeCommandBar();
        ApplyTheme();
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);

        ApplyViewSettings();
        _listShape = ListShape();
        ShowTab();
    }

    // ---- 表示・非表示と配置 ----

    /// <summary>タブの右に、ウィンドウのボタンの幅と、掴んで動かすための空きを取る (拡大率はモニターで変わる)。</summary>
    void ReserveCaptionButtons()
    {
        if (Root.XamlRoot is not { } root || AppWindow.TitleBar.RightInset <= 0) return;
        TitleBarDragArea.MinWidth = AppWindow.TitleBar.RightInset / root.RasterizationScale + 48;
    }

    public void ShowAndActivate(DisplayArea area)
    {
        if (!IsOverlay)
        {
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } minimized) minimized.Restore();
            AppWindow.Show(true);
            if (_maximizeOnShow && AppWindow.Presenter is OverlappedPresenter presenterToMaximize)
            {
                _maximizeOnShow = false;
                presenterToMaximize.Maximize();
            }
            Activate();
            Win32.ForceForeground(Hwnd);
            return;
        }
        if (AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored } presenter)
        {
            presenter.Restore();
        }
        // 出すたびに、このモニターの決めた端へ寄せ直す
        PlaceOn(area);
        AppWindow.Show(true);
        SnapToEdge();
        Activate();
        Win32.ForceForeground(Hwnd);
        App.Trace($"show: foreground={Win32.GetForegroundWindow() == Hwnd}");
        if (AddressBox.FocusState == FocusState.Unfocused) FileList.Focus(FocusState.Programmatic);
    }

    /// <summary>オーバーレイは隠す。ふつうのウィンドウは最小化する。</summary>
    public void HideWindow()
    {
        ClosePreview();
        if (!IsOverlay)
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
            return;
        }
        RememberThickness();
        AppWindow.Hide();
    }

    public void CloseForExit()
    {
        _allowClose = true;
        ClosePreview(); // 編集中のテキストを、閉じる前に保存する
        if (!IsOverlay) RememberNormalBounds();
        Close();
    }

    void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        if (!IsOverlay)
        {
            // ふつうのウィンドウは本当に閉じる (Hexa は動き続け、ホットキーでオーバーレイを出せる)
            ClosePreview();
            RememberNormalBounds();
            return;
        }
        args.Cancel = true;
        ClosePreview();
        RememberThickness();
        sender.Hide();
    }

    // ---- タブ (組は全ウィンドウで共有、選択はウィンドウごと) ----

    TabViewItem CreateTabItem(TabState tab)
    {
        var item = new TabViewItem { Tag = tab };
        item.ContextRequested += TabItem_ContextRequested;
        UpdateTabItem(item, tab);
        return item;
    }

    /// <summary>場所のアイコン (PC・ごみ箱・検索結果・フォルダー)。</summary>
    static (string Glyph, Windows.UI.Color Color) PlaceIcon(NavigationState nav) =>
        nav.IsComputer ? (FileKinds.DriveGlyph, FileKinds.DriveColor)
        : nav.IsRecycleBin ? (FileKinds.RecycleBinGlyph, FileKinds.RecycleBinColor)
        : nav.IsSearch ? ("", FileKinds.DriveColor)
        : (FileKinds.FolderGlyph, FileKinds.FolderColor);

    static void UpdateTabItem(TabViewItem item, TabState tab, bool force = false)
    {
        var (glyph, color) = tab.IsSplit ? ("", FileKinds.FolderColor) : PlaceIcon(tab.Primary);
        // 固定したタブは、ピンのアイコンで見分ける
        if (tab.IsPinned) glyph = "";
        // 同じなら入れ直さない (タブの文字やアイコンが描き直されて、ちらつかないように)
        if (force || !Equals(item.Header, tab.DisplayName)) item.Header = tab.DisplayName;
        if (force || item.IconSource is not FontIconSource { } icon || icon.Glyph != glyph
            || (icon.Foreground as SolidColorBrush)?.Color != color)
        {
            item.IconSource = new FontIconSource { Glyph = glyph, Foreground = new SolidColorBrush(color) };
        }
        string tip = tab.DisplayPath;
        if (!Equals(ToolTipService.GetToolTip(item), tip)) ToolTipService.SetToolTip(item, tip);
    }

    TabViewItem? FindTabItem(TabState tab) =>
        Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(i => i.Tag == tab);

    void SelectTabItem(TabState tab)
    {
        var item = FindTabItem(tab);
        if (item is null || ReferenceEquals(Tabs.SelectedItem, item)) return;
        _syncingTabs = true;
        Tabs.SelectedItem = item;
        _syncingTabs = false;
    }

    /// <summary>最後の 1 つは閉じられないので、閉じるボタンを出さない。</summary>
    void UpdateTabClosable()
    {
        bool closable = Tabs.TabItems.Count > 1;
        foreach (var item in Tabs.TabItems.OfType<TabViewItem>()) item.IsClosable = closable && item.Tag is TabState { IsPinned: false };
    }

    void SwitchTo(TabState tab)
    {
        if (tab != _tab) _backgroundTabs.Clear();
        _tab = tab;
        _tabs.LastActive = tab;
        SelectTabItem(tab);
        ClosePreview();
        ErrorBar.IsOpen = false;
        ShowTab();
    }

    /// <summary>新しいタブで開く場所 (path を省いたとき)。</summary>
    string NewLocation(string? path) => path ?? SettingsStore.Current.NewTabLocation switch
    {
        NewTabLocation.Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        NewTabLocation.Computer => NavigationState.ComputerPath,
        _ => _nav.CurrentPath,
    };

    /// <summary>
    /// 新しいタブを今のタブの右に作り、このウィンドウで選ぶ。path を省くと設定の場所 (既定は今のフォルダー)。
    /// activate が false なら、選ばずに裏で開く (中クリック)。続けて裏で開いたタブは、開いた順に並べる。
    /// </summary>
    async void NewTab(string? path = null, bool activate = true)
    {
        string target = NewLocation(path);
        int index = _tabs.Tabs.ToList().IndexOf(_tab) + 1;
        if (!activate)
        {
            // 前に裏で開いたタブがまだ今のタブの右に続いていれば、その後ろに置く
            while (index < _tabs.Tabs.Count && _backgroundTabs.Contains(_tabs.Tabs[index])) index++;
        }
        else
        {
            _backgroundTabs.Clear();
        }
        var tab = _tabs.Create(index);
        if (activate) SwitchTo(tab);
        else _backgroundTabs.Add(tab);
        await TabSet.OpenOrHomeAsync(tab.Primary, target);
        _tabs.SaveTabs();
    }

    /// <summary>中クリックで裏に開いたタブ (次に裏で開くタブを、その後ろに置くため)。</summary>
    readonly HashSet<TabState> _backgroundTabs = [];

    void CloseTab(TabState tab)
    {
        // 固定したタブは閉じない (固定を外してから閉じる)
        if (tab.IsPinned) return;
        // 最後のタブは閉じられない。設定によっては、代わりにウィンドウを隠す (ふつうのウィンドウは閉じる)
        if (_tabs.Tabs.Count <= 1)
        {
            if (!IsOverlay) Close();
            else if (SettingsStore.Current.HideOnLastTabClose) HideWindow();
            return;
        }
        _tabs.Remove(tab);
    }

    void SelectNeighborTab(int delta)
    {
        int count = _tabs.Tabs.Count;
        if (count <= 1) return;
        int index = _tabs.Tabs.ToList().IndexOf(_tab);
        SwitchTo(_tabs.Tabs[((index + delta) % count + count) % count]);
    }

    void TabSet_TabAdded(object? sender, TabEventArgs e)
    {
        _syncingTabs = true;
        Tabs.TabItems.Insert(e.Index, CreateTabItem(e.Tab));
        _syncingTabs = false;
        UpdateTabClosable();
        SelectTabItem(_tab);
    }

    void TabSet_TabRemoved(object? sender, TabEventArgs e)
    {
        if (FindTabItem(e.Tab) is not TabViewItem item) return;
        _syncingTabs = true;
        Tabs.TabItems.Remove(item);
        _syncingTabs = false;
        UpdateTabClosable();
        if (e.Tab == _tab) SwitchTo(_tabs.Tabs[Math.Min(e.Index, _tabs.Tabs.Count - 1)]);
        else SelectTabItem(_tab);
        DisposeStalePaneViews();
    }

    void TabSet_PaneChanged(object? sender, PaneChangedEventArgs e)
    {
        if (FindTabItem(e.Tab) is TabViewItem item) UpdateTabItem(item, e.Tab);
        if (e.Tab != _tab || !_paneViews.TryGetValue(e.Pane, out var pv)) return;
        if (pv == _pane) ErrorBar.IsOpen = false;
        ShowPane(pv, e.SelectPath);
    }

    void TabSet_PaneError(object? sender, PaneErrorEventArgs e)
    {
        if (e.Tab == _tab && e.Pane == _nav) ShowError(e.Message);
    }

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs) return;
        if (Tabs.SelectedItem is TabViewItem { Tag: TabState tab } && tab != _tab) SwitchTo(tab);
    }

    /// <summary>「＋」は新しいタブ。Alt を押しながらなら、今のタブを分割して区画を足す。</summary>
    void Tabs_AddTabButtonClick(TabView sender, object args)
    {
        if (IsDown(VirtualKey.Menu)) AddPane();
        else NewTab();
    }

    /// <summary>このウィンドウでタブを並べ替えたら、全ウィンドウの並びをそろえる。</summary>
    void Tabs_TabDragCompleted(TabView sender, TabViewTabDragCompletedEventArgs args)
    {
        var order = Tabs.TabItems.OfType<TabViewItem>().Select(i => i.Tag).OfType<TabState>().ToList();
        _tabs.Reorder(order);
        SelectTabItem(_tab);
    }

    void TabSet_TabsReordered(object? sender, EventArgs e)
    {
        var items = Tabs.TabItems.OfType<TabViewItem>().ToList();
        if (items.Select(i => i.Tag).SequenceEqual(_tabs.Tabs)) return;
        _syncingTabs = true;
        Tabs.TabItems.Clear();
        foreach (var tab in _tabs.Tabs)
        {
            if (items.FirstOrDefault(i => i.Tag == tab) is { } item) Tabs.TabItems.Add(item);
        }
        _syncingTabs = false;
        SelectTabItem(_tab);
    }

    void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is TabState tab) CloseTab(tab);
    }

    void NewTabMenu_Click(object sender, RoutedEventArgs e) => NewTab();

    void AddPaneMenu_Click(object sender, RoutedEventArgs e) => AddPane();

    void NewWindowMenu_Click(object sender, RoutedEventArgs e) => App.WindowManager.OpenNormalWindow();

    // ---- 共有状態の反映 ----

    void TabSet_DrivesChanged(object? sender, EventArgs e)
    {
        UpdateDriveList();
        _breadcrumbPath = null; // ドライブの名前が変わったかもしれないので、パンくずを作り直す
        if (_nav.IsComputer || !_nav.IsVirtual) UpdateChrome();
    }

    void SettingsStore_PinnedChanged(object? sender, EventArgs e)
    {
        UpdatePinnedList();
        UpdatePinButton();
    }

    /// <summary>一覧の形に関わる設定 (変わったら、すべての区画の行を作り直す)。</summary>
    string? _listShape;

    static string ListShape()
    {
        var s = SettingsStore.Current;
        return string.Join("|", s.Compact, s.ShowFolderSizes, s.DimHidden, s.ShowThumbnails, s.FoldersFirst, s.ViewMode, s.ColorIcons, s.ShowExtensionBadges,
            string.Join(",", s.Columns.Select(c => $"{c.Id}:{c.Visible}:{c.Width}")));
    }

    void SettingsStore_ViewChanged(object? sender, EventArgs e)
    {
        ApplyViewSettings();
        string shape = ListShape();
        bool all = shape != _listShape;
        _listShape = shape;
        if (all)
        {
            // ほかのタブの区画も、次に出すときに当て直す
            foreach (var pv in _paneViews.Values) pv.AppliedMode = null;
        }
        foreach (var pv in ShownPanes())
        {
            // 形の設定が変わったときと、表示形式が変わった区画 (フォルダーごとの形式) だけを作り直す
            if (all || pv.AppliedMode != pv.Mode) ShowPane(pv, null, rebuild: true);
        }
        UpdatePaneSizes();
        UpdateStatus();
    }

    /// <summary>このウィンドウで見ているタブの区画。</summary>
    IEnumerable<PaneView> ShownPanes() => _tab.Panes.Select(p => _paneViews.GetValueOrDefault(p)).OfType<PaneView>();

    /// <summary>左側の一覧に当てた形 (作り直しを、形が変わったときだけにする)。</summary>
    (bool Compact, bool Rail)? _sidebarShape;

    /// <summary>コンパクト表示・サイドバー・合計サイズの列 (全ウィンドウ共通の設定)。</summary>
    void ApplyViewSettings()
    {
        var s = SettingsStore.Current;
        CompactMenu.IsChecked = s.Compact;
        SidebarMenu.IsChecked = s.SidebarOpen;
        FolderSizeMenu.IsChecked = s.ShowFolderSizes;
        HiddenMenu.IsChecked = s.ShowHidden;
        SystemFilesMenu.IsChecked = s.ShowSystem;
        SystemFilesMenu.IsEnabled = s.ShowHidden;

        bool rail = !s.SidebarOpen && s.SidebarIconsWhenClosed;
        ApplySidebarWidth();
        Sidebar.Visibility = s.SidebarOpen || rail ? Visibility.Visible : Visibility.Collapsed;
        // サイドバーらしい形のアイコン (開いているときは「閉じる」、閉じているときは「開く」)
        SidebarButtonIcon.Glyph = s.SidebarOpen ? "" : "";
        CommandBarHost.Visibility = s.ShowCommandBar ? Visibility.Visible : Visibility.Collapsed;
        StatusBar.Visibility = s.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = s.ShowHotkeyHint ? Visibility.Visible : Visibility.Collapsed;
        ExplorerButton.Visibility = s.ShowExplorerButton ? Visibility.Visible : Visibility.Collapsed;
        var full = rail ? Visibility.Collapsed : Visibility.Visible;
        QuickHeader.Visibility = s.ShowQuickAccess ? full : Visibility.Collapsed;
        QuickList.Visibility = s.ShowQuickAccess ? Visibility.Visible : Visibility.Collapsed;
        PinnedHeader.Visibility = s.ShowPinned ? full : Visibility.Collapsed;
        PinnedList.Visibility = s.ShowPinned ? Visibility.Visible : Visibility.Collapsed;
        DriveList.Visibility = s.SidebarDrivesExpanded || rail ? Visibility.Visible : Visibility.Collapsed;
        DrivesToggle.Visibility = full;
        DrivesToggleIcon.Glyph = s.SidebarDrivesExpanded ? "" : "";
        ToolTipService.SetToolTip(DrivesToggle, s.SidebarDrivesExpanded ? "ドライブを隠す" : "ドライブを表示");
        DriveList.Padding = new Thickness(rail ? 0 : 14, 0, 0, 0);
        ApplyAddressMode();

        if (_sidebarShape != (s.Compact, rail))
        {
            _sidebarShape = (s.Compact, rail);
            var sideStyle = (Style)Root.Resources[rail ? "SidebarRailItemStyle" : s.Compact ? "SidebarItemCompactStyle" : "SidebarItemStyle"];
            QuickList.ItemContainerStyle = sideStyle;
            PinnedList.ItemContainerStyle = sideStyle;
            DriveList.ItemContainerStyle = sideStyle;
            PcList.ItemContainerStyle = sideStyle;
            var icon = (DataTemplate)Root.Resources["SidebarIconTemplate"];
            QuickList.ItemTemplate = rail ? icon : (DataTemplate)Root.Resources["SidebarItemTemplate"];
            PcList.ItemTemplate = rail ? icon : (DataTemplate)Root.Resources["SidebarItemTemplate"];
            DriveList.ItemTemplate = rail ? icon : (DataTemplate)Root.Resources["DriveItemTemplate"];
            PinnedList.ItemTemplate = (DataTemplate)Root.Resources[rail ? "PinnedIconTemplate" : "PinnedItemTemplate"];
            // 作り済みの行に新しい形を当てるため、左側の一覧も入れ直す
            RefreshSidebarLists();
        }
        UpdatePinnedList();
    }

    void ApplySidebarWidth()
    {
        var s = SettingsStore.Current;
        double width = s.SidebarOpen ? (IsNarrowWindow ? Math.Min(150, s.SidebarWidth) : s.SidebarWidth)
            : s.SidebarIconsWhenClosed ? 48 : 0;
        SidebarColumn.Width = new GridLength(width);
    }

    void RefreshSidebarLists()
    {
        QuickList.ItemsSource = SidebarItem.QuickAccess();
        PcList.ItemsSource = new[] { SidebarItem.Computer() };
        PinnedList.ItemsSource = null;
        UpdatePinnedList();
        DriveList.ItemsSource = null;
        UpdateDriveList();
    }

    void DrivesToggle_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.SidebarDrivesExpanded = !s.SidebarDrivesExpanded);

    /// <summary>「ほかのアプリに切り替えたら隠す」(オーバーレイだけ)。Hexa の中の画面 (設定・プロパティなど) へ移ったときは隠さない。</summary>
    async void MainWindow_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated || !IsOverlay || !SettingsStore.Current.HideOnDeactivate) return;
        // 切り替わった先は、少し待たないと前面のウィンドウとして見えない
        await Task.Delay(150);
        if (!IsShown) return;
        IntPtr foreground = Win32.GetForegroundWindow();
        if (foreground == Hwnd) return;
        Win32.GetWindowThreadProcessId(foreground, out uint pid);
        if (pid == (uint)Environment.ProcessId) return;
        HideWindow();
    }

    /// <summary>区画の一覧を、そのフォルダーの今の中身で出し直す。</summary>
    void ShowPane(PaneView pv, string? selectPath, bool rebuild = false)
    {
        string path = pv.Nav.CurrentPath;
        bool sameFolder = pv.ShownPath is not null && NavigationState.SamePath(path, pv.ShownPath);
        if (!sameFolder)
        {
            if (pv == _pane) ClosePreview();
            ClearFilter(pv);
            KeepSearchQuery(pv);
        }

        bool modeChanged = pv.AppliedMode != pv.Mode;
        if (modeChanged) ApplyPaneMode(pv);
        else if (pv.Nav.IsRecycleBin != pv.ColumnsForRecycleBin || pv.Nav.IsComputer != pv.ColumnsForComputer
                 || pv.Nav.IsSearch != pv.ColumnsForSearch || pv.Nav.IsShell != pv.ColumnsForShell) ApplyColumns(pv);
        // 同じフォルダーの読み直し (変更の自動反映など) では、選択とスクロール位置を保ち、変わった行だけを入れ替える
        RenderList(pv, selectPath, keepSelection: sameFolder && selectPath is null, rebuild: rebuild || !sameFolder || modeChanged);
        pv.ShownPath = path;

        UpdateEmptyText(pv);
        UpdatePaneBar(pv);
        StartFolderSizes(pv);
        if (pv.Mode == ViewMode.Columns) UpdateColumnView(pv, rebuildAncestors: !sameFolder || modeChanged || rebuild);
        if (pv == _pane) UpdateChrome();
    }

    /// <summary>パンくずに出しているフォルダー (同じなら作り直さない)。</summary>
    string? _breadcrumbPath;

    /// <summary>ツールバー・アドレス・タイトル・ステータスなどを、選んでいる区画に合わせる。</summary>
    void UpdateChrome()
    {
        var nav = _nav;
        if (AddressBox.FocusState == FocusState.Unfocused) AddressBox.Text = nav.DisplayPath;
        if (_breadcrumbPath is null || !string.Equals(_breadcrumbPath, nav.CurrentPath, StringComparison.Ordinal))
        {
            Breadcrumb.ItemsSource = AddressSegment.For(nav, _tabs.Drives);
            _breadcrumbPath = nav.CurrentPath;
        }
        Title = $"{nav.DisplayName} - Hexa";
        BackButton.IsEnabled = nav.CanGoBack;
        ForwardButton.IsEnabled = nav.CanGoForward;
        UpButton.IsEnabled = nav.CanGoUp;
        SyncSearchBox();
        UpdatePinButton();
        UpdateStatus();
        UpdateCommandBar();
    }

    /// <summary>一覧を並べ直して出す。keepSelection なら選択とスクロール位置を保つ。rebuild なら行をすべて作り直す。</summary>
    void RenderList(PaneView pv, string? selectPath, bool keepSelection, bool rebuild = false)
    {
        var list = pv.List;
        HashSet<string>? keepSelected = null;
        double? keepOffset = null;
        if (keepSelection)
        {
            keepSelected = list.SelectedItems.OfType<FileEntry>()
                .Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            keepOffset = FindScrollViewer(list)?.VerticalOffset;
        }

        var entries = pv.Nav.Entries;
        var view = pv.Filter is null ? entries.ToList() : entries.Where(pv.Filter.Matches).ToList();
        if (pv.Sort != SortColumn.Name || pv.SortDescending) view.Sort(new FileEntryComparer(pv.Sort, pv.SortDescending));
        bool patched = false;
        if (pv.Group == GroupBy.None || pv.Mode == ViewMode.Columns)
        {
            pv.View = view;
            // 行を作り直さず、増えた・減った・変わった行だけを入れ替える (ちらつかないように)
            if (!rebuild && pv.Items is { } items && ReferenceEquals(list.ItemsSource, items) && TryPatch(items, view))
            {
                patched = true;
            }
            else
            {
                pv.Items = new ObservableCollection<FileEntry>(view);
                list.ItemsSource = pv.Items;
            }
        }
        else
        {
            // グループ化したときは、グループの順に並べた一覧を View にする (一覧の位置と View の位置をそろえる)
            var groups = FileGroup.Make(view, pv.Group);
            view = groups.SelectMany(g => g).ToList();
            pv.View = view;
            pv.Items = null;
            list.ItemsSource = new Microsoft.UI.Xaml.Data.CollectionViewSource { IsSourceGrouped = true, Source = groups }.View;
        }

        if (selectPath is not null)
        {
            var target = view.FirstOrDefault(e => string.Equals(e.FullPath, selectPath, StringComparison.OrdinalIgnoreCase));
            if (target is not null)
            {
                if (patched) list.SelectedItems.Clear();
                list.SelectedItem = target;
                list.ScrollIntoView(target);
            }
        }
        else if (keepSelected is { Count: > 0 })
        {
            var selectedNow = list.SelectedItems.OfType<FileEntry>().ToHashSet();
            foreach (var entry in view)
            {
                if (keepSelected.Contains(entry.FullPath) && !selectedNow.Contains(entry)) list.SelectedItems.Add(entry);
            }
        }
        if (!patched && keepOffset is double offset && offset > 0)
        {
            list.UpdateLayout();
            FindScrollViewer(list)?.ChangeView(null, offset, null, disableAnimation: true);
        }
        if (FilePropertyService.IsLazy(pv.Sort)) LoadPropertiesForSort(pv);
    }

    /// <summary>
    /// 今の行の並び (items) を、新しい並び (view) に合わせて最小限だけ変える。残る行の順が変わる (並べ替えた) ときや、
    /// 変わる行が多いときは false (作り直した方が早い)。
    /// </summary>
    static bool TryPatch(ObservableCollection<FileEntry> items, List<FileEntry> view)
    {
        if (items.Count == view.Count && items.SequenceEqual(view)) return true;
        var keep = new HashSet<FileEntry>(view);
        var survivors = items.Where(keep.Contains).ToList();
        int k = 0;
        foreach (var entry in view)
        {
            if (k < survivors.Count && ReferenceEquals(survivors[k], entry)) k++;
        }
        if (k != survivors.Count) return false;
        if ((items.Count - survivors.Count) + (view.Count - survivors.Count) > 300) return false;

        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(items[i])) items.RemoveAt(i);
        }
        for (int i = 0; i < view.Count; i++)
        {
            if (i >= items.Count || !ReferenceEquals(items[i], view[i])) items.Insert(i, view[i]);
        }
        return true;
    }

    /// <summary>後から読むプロパティ (画像の大きさなど) で並べ替えるときは、全部を読んでから一度だけ並べ直す。</summary>
    async void LoadPropertiesForSort(PaneView pv)
    {
        var view = pv.View;
        if (pv.LoadingSortProperties || view.All(e => e.PropertiesLoaded)) return;
        pv.LoadingSortProperties = true;
        try
        {
            await Task.WhenAll(view.Select(FilePropertyService.EnsureAsync));
        }
        finally
        {
            pv.LoadingSortProperties = false;
        }
        if (pv.View == view && FilePropertyService.IsLazy(pv.Sort)) RenderList(pv, null, keepSelection: true);
    }

    void UpdateStatus()
    {
        int selected = FileList.SelectedItems.Count;
        // 検索結果で、探した文字のままの絞り込みは、絞り込みとして数えない
        bool filtered = _pane.Filter is not null && !(_nav.IsSearch && _pane.Filter.Text == _nav.SearchQuery.Trim());
        string text = filtered
            ? $"{_view.Count} / {_nav.Entries.Count} 個の項目 (絞り込み中)"
            : $"{_view.Count} 個の項目";

        if (_nav.IsSearch && _nav.Entries.Count >= NavigationState.MaxSearchResults)
        {
            text += $" (最初の {NavigationState.MaxSearchResults} 件だけ)";
        }
        if (selected > 0) text += $"   {selected} 個を選択{SelectionSizeText()}";
        if (SettingsStore.Current.ShowFolderSizes && !_nav.IsVirtual && _view.Count > 0)
        {
            text += _view.All(e => e.TotalSize.HasValue)
                ? $"   合計 {FileEntry.FormatBytes(_view.Sum(e => e.TotalSize ?? 0))}"
                : "   合計サイズを計算中…";
        }
        // 開いているドライブの空き容量 (いつも出す)
        if (!_nav.IsVirtual && _tabs.Drives.FirstOrDefault(d => d.Capacity > 0
                && string.Equals(d.FullPath, Path.GetPathRoot(_nav.CurrentPath), StringComparison.OrdinalIgnoreCase)) is { } drive)
        {
            text += $"   {drive.SizeText}";
        }
        StatusText.Text = text;
    }

    /// <summary>選んでいる項目の合計サイズ (「 (12.3 MB)」)。フォルダーは合計サイズが分かっているときだけ足す。</summary>
    string SelectionSizeText()
    {
        var selected = FileList.SelectedItems.OfType<FileEntry>().Where(e => !e.IsDrive).ToList();
        if (selected.Count == 0) return "";
        long total = 0;
        bool folderUnknown = false;
        foreach (var entry in selected)
        {
            if (!entry.IsDirectory) total += entry.Length;
            else if (entry.TotalSize is long size) total += size;
            else folderUnknown = true;
        }
        if (folderUnknown && selected.All(e => e.IsDirectory)) return "";
        return folderUnknown ? $" ({FileEntry.FormatBytes(total)}、フォルダーを除く)" : $" ({FileEntry.FormatBytes(total)})";
    }

    void UpdatePinButton()
    {
        bool canPin = !_nav.IsVirtual;
        bool pinned = canPin && SettingsStore.IsPinned(_nav.CurrentPath);
        PinButton.IsEnabled = canPin;
        PinIcon.Glyph = pinned ? "" : "";
        string pinText = pinned ? "ピン留めを外す" : "このフォルダーをピン留め";
        ToolTipService.SetToolTip(PinButton, pinText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PinButton, pinText);
    }

    void UpdatePinnedList()
    {
        var pinned = SettingsStore.Current.Pinned;
        if (PinnedList.ItemsSource is not List<SidebarItem> current || !current.Select(i => i.Path).SequenceEqual(pinned))
        {
            PinnedList.ItemsSource = pinned.Select(SidebarItem.Pinned).ToList();
        }
        bool rail = !SettingsStore.Current.SidebarOpen;
        PinnedEmptyText.Visibility = pinned.Count == 0 && SettingsStore.Current.ShowPinned && !rail ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>左側のドライブ。名前と容量が同じなら作り直さない。</summary>
    void UpdateDriveList()
    {
        var items = _tabs.Drives.Select(SidebarItem.Drive).ToList();
        if (DriveList.ItemsSource is List<SidebarItem> current && current.Count == items.Count
            && current.Zip(items).All(p => p.First.Name == p.Second.Name && p.First.CapacityText == p.Second.CapacityText))
        {
            return;
        }
        DriveList.ItemsSource = items;
    }

    void ShowError(string? error)
    {
        if (error is null) return;
        ErrorBar.Message = error;
        ErrorBar.IsOpen = true;
    }

    // ---- 絞り込み (開いているフォルダーの中だけ。区画ごと) ----

    /// <summary>区画を切り替えたときに、絞り込みの欄の文字をその区画のものにしている間。</summary>
    bool _syncingSearch;

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchLayout();
        if (_syncingSearch) return;
        var filter = NameFilter.Create(SearchBox.Text);
        if (filter?.Text == _pane.Filter?.Text) return;
        _pane.Filter = filter;
        RenderList(_pane, null, keepSelection: true);
        UpdateEmptyText(_pane);
        StartFolderSizes(_pane);
        UpdateStatus();
    }

    /// <summary>絞り込みの欄に、選んでいる区画の絞り込みを出す。</summary>
    void SyncSearchBox()
    {
        string text = _pane.Filter?.Text ?? "";
        if (SearchBox.Text == text) return;
        _syncingSearch = true;
        SearchBox.Text = text;
        _syncingSearch = false;
        UpdateSearchLayout();
    }

    void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                ClearFilter(_pane);
                FileList.Focus(FocusState.Keyboard);
                break;
            case VirtualKey.Enter when IsDown(VirtualKey.Control):
                e.Handled = true;
                SearchSubfolders();
                break;
            case VirtualKey.Enter:
            case VirtualKey.Down:
                // 一覧へ移って、選択がなければ先頭を選ぶ
                e.Handled = true;
                if (FileList.SelectedItems.Count == 0 && _view.Count > 0) FileList.SelectedIndex = 0;
                FileList.Focus(FocusState.Keyboard);
                break;
        }
    }

    void FocusSearchBox()
    {
        _searchRequested = true;
        UpdateSearchLayout();
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
    }

    /// <summary>入力欄を出すよう求められて、まだフォーカスが移っていない間。</summary>
    bool _searchRequested;

    void SearchButton_Click(object sender, RoutedEventArgs e) => FocusSearchBox();

    void SearchBox_FocusChanged(object sender, RoutedEventArgs e)
    {
        if (SearchBox.FocusState != FocusState.Unfocused) _searchRequested = false;
        UpdateSearchLayout();
    }

    /// <summary>
    /// 広いときはアドレスバーの右に入力欄を出しておく。狭いときはボタンだけにし、
    /// 絞り込み中 (入力中か、文字が入っている間) だけアドレスバーの場所を入力欄にする。
    /// </summary>
    void UpdateSearchLayout()
    {
        bool narrow = IsNarrowWindow;
        bool searching = _searchRequested || SearchBox.FocusState != FocusState.Unfocused || SearchBox.Text.Length > 0;
        bool expanded = narrow && searching;
        SearchBox.Visibility = !narrow || searching ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.Visibility = narrow && !searching ? Visibility.Visible : Visibility.Collapsed;
        AddressArea.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(SearchBox, expanded ? 0 : 1);
        Grid.SetColumnSpan(SearchBox, expanded ? 2 : 1);
        SearchBox.Width = expanded ? double.NaN : 180;
        // 文字が入っていて、探せる場所 (フォルダーか検索結果) なら、サブフォルダーも探すボタンを出す
        bool canSearch = SearchBox.Text.Trim().Length > 0 && (!_nav.IsVirtual || _nav.IsSearch);
        SubSearchButton.Visibility = canSearch ? Visibility.Visible : Visibility.Collapsed;
    }

    void ClearFilter(PaneView pv)
    {
        bool had = pv.Filter is not null;
        pv.Filter = null;
        if (pv == _pane && SearchBox.Text.Length > 0)
        {
            _syncingSearch = true;
            SearchBox.Text = "";
            _syncingSearch = false;
            UpdateSearchLayout();
        }
        if (had && pv.ShownPath is not null && NavigationState.SamePath(pv.ShownPath, pv.Nav.CurrentPath))
        {
            RenderList(pv, null, keepSelection: true);
            UpdateEmptyText(pv);
            if (pv == _pane) UpdateStatus();
        }
    }

    void UpdateEmptyText(PaneView pv)
    {
        var nav = pv.Nav;
        bool filtered = pv.Filter is not null && pv.View.Count == 0 && nav.Entries.Count > 0;
        pv.Control.Empty.Text = filtered ? $"「{pv.Filter!.Text}」に一致する項目はありません。"
            : nav.IsRecycleBin ? "ごみ箱は空です。"
            : nav.IsSearch ? $"「{nav.SearchQuery}」に一致する項目は見つかりませんでした。"
            : "このフォルダーは空です。";
        pv.Control.Empty.Visibility = filtered || (nav.Entries.Count == 0 && !nav.IsComputer) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- 表示形式 (フォルダーごとに覚える) ----

    static readonly (ViewMode Mode, string Text, string Glyph)[] ViewModes =
    [
        (ViewMode.ExtraLargeIcons, "特大アイコン", ""),
        (ViewMode.LargeIcons, "大アイコン", ""),
        (ViewMode.MediumIcons, "中アイコン", ""),
        (ViewMode.SmallIcons, "小アイコン", ""),
        (ViewMode.Details, "詳細", ""),
        (ViewMode.Columns, "カラム", ""),
    ];

    /// <summary>「表示形式」の選択肢。選んだ形式は、選んでいる区画のフォルダーに覚える (全ウィンドウ共通)。</summary>
    IEnumerable<MenuFlyoutItemBase> ViewModeItems()
    {
        string path = _nav.CurrentPath;
        var current = _pane.Mode;
        foreach (var (mode, text, glyph) in ViewModes)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, Tag = mode, IsChecked = current == mode, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => SettingsStore.SetFolderViewMode(path, mode);
            yield return item;
        }
        yield return new MenuFlyoutSeparator();
        var all = new MenuFlyoutItem { Text = "この表示形式をすべてのフォルダーに使う" };
        all.Click += (_, _) => SettingsStore.ChangeView(s =>
        {
            s.ViewMode = current;
            s.FolderViewModes.Clear();
        });
        yield return all;
        if (SettingsStore.Current.FolderViewModes.ContainsKey(path))
        {
            var reset = new MenuFlyoutItem { Text = "このフォルダーを既定の表示形式に戻す" };
            reset.Click += (_, _) => SettingsStore.SetFolderViewMode(path, SettingsStore.Current.ViewMode);
            yield return reset;
        }
    }

    /// <summary>「グループ化」の選択肢 (区画ごと)。</summary>
    IEnumerable<ToggleMenuFlyoutItem> GroupItems()
    {
        (GroupBy By, string Text)[] choices =
        [
            (GroupBy.None, "なし"),
            (GroupBy.Name, "名前"),
            (GroupBy.Modified, "更新日時"),
            (GroupBy.Type, "種類"),
            (GroupBy.Size, "サイズ"),
        ];
        var pv = _pane;
        foreach (var (by, text) in choices)
        {
            var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = pv.Group == by, IsEnabled = pv.Mode != ViewMode.Columns };
            item.Click += (_, _) => SetGroup(pv, by);
            yield return item;
        }
    }

    void SetGroup(PaneView pv, GroupBy by)
    {
        pv.Group = by;
        RenderList(pv, null, keepSelection: true, rebuild: true);
    }

    /// <summary>「その他」メニューを開くたびに、表示形式・グループ化の選択肢を今の区画の状態で作り直す。</summary>
    void MoreMenu_Opening(object sender, object e)
    {
        ViewModeMenu.Items.Clear();
        foreach (var item in ViewModeItems()) ViewModeMenu.Items.Add(item);
        GroupMenu.Items.Clear();
        foreach (var item in GroupItems()) GroupMenu.Items.Add(item);
        AddPaneMenu.IsEnabled = _tab.CanAddPane;
        HideMenuItem.Text = IsOverlay ? "ウィンドウを隠す" : "最小化";
        DockMenu.Visibility = IsOverlay ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- 縮小画像 (アイコン表示) ----

    static readonly SemaphoreSlim ThumbnailGate = new(4);

    /// <summary>画面に出る行の分だけ、縮小画像 (と、後から読む列のプロパティ) を読み込む。</summary>
    void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        // 入れ物は使い回されるので、毎回決め直す。隠しファイルは薄く出す。
        args.ItemContainer.Opacity = args.Item is FileEntry { IsHidden: true } && SettingsStore.Current.DimHidden ? 0.55 : 1;
        if (args.Item is not FileEntry { IsDrive: false } entry || PaneFrom(sender) is not { } pv) return;
        var mode = pv.AppliedMode ?? pv.Mode;
        if (mode == ViewMode.Details && pv.Columns.Columns.Any(c => FilePropertyService.IsLazy(c.Id)))
        {
            _ = FilePropertyService.EnsureAsync(entry);
        }
        uint size = mode switch
        {
            ViewMode.MediumIcons => 64,
            ViewMode.LargeIcons => 128,
            ViewMode.ExtraLargeIcons => 256,
            // ショートカットやアプリは、詳細表示・小アイコンでも Windows のアイコンを出す
            _ => entry.UsesShellIcon ? 16u : 0,
        };
        // シェルの項目 (スマホの中など) は、縮小表示のために中身を写さない
        if (size == 0 || entry.IsShellItem) return;
        if (!SettingsStore.Current.ShowThumbnails && !entry.UsesShellIcon) return;
        size = (uint)Math.Ceiling(size * (Content.XamlRoot?.RasterizationScale ?? 1));
        if (entry.ThumbnailSize >= size) return;
        entry.ThumbnailSize = size;
        _ = LoadThumbnailAsync(entry, size);
    }

    static async Task LoadThumbnailAsync(FileEntry entry, uint size)
    {
        await ThumbnailGate.WaitAsync();
        try
        {
            // ショートカットやアプリは、詳細表示・小アイコンでは Windows のアイコンをそのまま出す。
            // 大きい表示でもアイコンだけなので、同じ方法で大きい絵を取る (StorageFile では .lnk の絵が取れない)。
            if (entry.UsesShellIcon)
            {
                string path = entry.FullPath;
                var icon = await Task.Run(() => Native.ShellIcon.GetPixels(path, (int)size));
                if (icon is not { } got) return;
                var image = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(got.Width, got.Height);
                using (var stream = image.PixelBuffer.AsStream()) await stream.WriteAsync(got.Pixels);
                image.Invalidate();
                entry.Thumbnail = image;
                return;
            }
            IStorageItemProperties item = entry.IsDirectory
                ? await StorageFolder.GetFolderFromPathAsync(entry.FullPath)
                : await StorageFile.GetFileFromPathAsync(entry.FullPath);
            using var thumb = await item.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ResizeThumbnail);
            // 中身の画像がないもの (アプリのアイコンだけ) は、Hexa の色付きアイコンのままにする
            if (thumb is null || thumb.Type != ThumbnailType.Image) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            entry.Thumbnail = bitmap;
        }
        catch (Exception)
        {
            // 読めないもの (権限がない、消えた) はアイコンのまま
        }
        finally
        {
            ThumbnailGate.Release();
        }
    }

    // ---- ストレージ解析 (フォルダーの合計サイズ) ----

    /// <summary>見ているフォルダーの中 (か、それ自身) が変わったら、合計サイズを数え直す。</summary>
    void FolderSizeService_Changed(string folder)
    {
        if (!SettingsStore.Current.ShowFolderSizes) return;
        foreach (var pv in ShownPanes())
        {
            if (pv.Nav.IsVirtual) continue;
            if (NavigationState.SamePath(folder, pv.Nav.CurrentPath) || PathUtil.IsUnder(folder, pv.Nav.CurrentPath))
            {
                StartFolderSizes(pv);
            }
        }
    }

    void StartFolderSizes(PaneView pv)
    {
        if (!SettingsStore.Current.ShowFolderSizes || pv.Nav.IsVirtual)
        {
            FolderSizeService.Unwatch(pv);
            return;
        }

        var view = pv.View;
        var dirs = view.Where(e => e.IsDirectory).ToList();
        var byPath = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            byPath[dir.FullPath] = dir;
            if (!dir.TotalSize.HasValue) dir.TotalPending = true;
        }
        UpdateRatios(pv);

        FolderSizeService.Watch(pv, pv.Nav.CurrentPath, dirs.Select(d => d.FullPath).ToList(),
            (dir, size) =>
            {
                if (view != pv.View || !byPath.TryGetValue(dir, out var entry)) return;
                entry.TotalPending = false;
                entry.TotalSize = size;
                UpdateRatios(pv);
            },
            () =>
            {
                if (view != pv.View) return;
                foreach (var dir in dirs) dir.TotalPending = false;
                UpdateRatios(pv);
                if (pv == _pane) UpdateStatus();
                // 合計サイズ順なら、数え終わってから一度だけ並べ直す (数えている間に行が動き回らないように)
                if (pv.Sort == SortColumn.TotalSize) RenderList(pv, null, keepSelection: true);
            });
    }

    static void UpdateRatios(PaneView pv)
    {
        long max = pv.View.Count == 0 ? 0 : pv.View.Max(e => e.TotalSize ?? 0);
        foreach (var entry in pv.View)
        {
            if (entry.IsDrive) continue;
            entry.SizeRatio = max > 0 ? (entry.TotalSize ?? 0) * 100.0 / max : 0;
        }
    }

    void FolderSizeMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.ShowFolderSizes = FolderSizeMenu.IsChecked);

    void HiddenMenu_Click(object sender, RoutedEventArgs e) => SetShowHidden(HiddenMenu.IsChecked, null);

    void SystemFilesMenu_Click(object sender, RoutedEventArgs e) => SetShowHidden(null, SystemFilesMenu.IsChecked);

    /// <summary>隠しファイル・システム ファイルの表示を切り替え、全区画を読み直す (全ウィンドウ共通の設定)。</summary>
    void SetShowHidden(bool? hidden, bool? system)
    {
        SettingsStore.ChangeView(s =>
        {
            if (hidden is bool h) s.ShowHidden = h;
            if (system is bool sys) s.ShowSystem = sys;
        });
        _tabs.RefreshAll();
    }

    void CompactMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.Compact = CompactMenu.IsChecked);

    void SidebarMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.SidebarOpen = SidebarMenu.IsChecked);

    void SidebarButton_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    static void ToggleSidebar() => SettingsStore.ChangeView(s => s.SidebarOpen = !s.SidebarOpen);

    // ---- 移動 ----

    /// <summary>
    /// 開く。フォルダー (とフォルダーへのショートカット) は Hexa の中で開き、ファイルは関連付けで開く。
    /// ZIP・7z・RAR は開かず、その場に展開する。
    /// フォルダーが 1 つだけならこの区画で、いくつもあれば新しいタブで開く。newPane なら、分割して新しい区画で開く。
    /// </summary>
    async void OpenEntries(IReadOnlyList<FileEntry> entries, bool newPane = false)
    {
        if (entries.Count == 0) return;
        // ごみ箱の中の項目は開かず、中身をプレビューで見せる (戻すか消すかを決めるため)
        if (entries.Any(e => e.IsRecycled))
        {
            if (entries is [var recycled]) OpenPreview(recycled);
            return;
        }
        var nav = _nav;
        var targets = await Task.Run(() => entries.Select(e => (Entry: e, Folder: FolderTarget(e))).ToList());
        var folders = targets.Where(t => t.Folder is not null).Select(t => t.Folder!).ToList();
        if (entries.Count == 1 && folders.Count == 1)
        {
            if (newPane) AddPane(folders[0]);
            else await nav.NavigateAsync(folders[0]);
            return;
        }
        foreach (var folder in folders) NewTab(folder);
        var rest = targets.Where(t => t.Folder is null).Select(t => t.Entry).ToList();
        // パスのない項目 (スマホの中のファイルなど) は、Windows に開いてもらう (一時的な場所へ写してから開く)
        foreach (var shell in rest.Where(e => e.IsShellItem))
        {
            ShowError(await ShellFolders.OpenAsync(Hwnd, shell.FullPath));
        }
        var files = rest.Where(e => !e.IsShellItem).ToLookup(e => SettingsStore.Current.ExtractOnOpen && ExtractsOnOpen(e));

        Extract(files[true].ToList(), unwrapSingle: true);
        foreach (var entry in files[false])
        {
            ShowError(ShellLauncher.Open(entry.FullPath));
        }
    }

    /// <summary>開く操作でその場に展開する書庫。</summary>
    static bool ExtractsOnOpen(FileEntry entry) =>
        Path.GetExtension(entry.FullPath).ToLowerInvariant() is ".zip" or ".7z" or ".rar";

    /// <summary>Hexa の中で開くフォルダー。フォルダーへのショートカットはリンク先。それ以外は null。</summary>
    static string? FolderTarget(FileEntry entry)
    {
        if (entry.IsDirectory) return entry.FullPath;
        if (!ShellLink.IsShortcut(entry.FullPath)) return null;
        return ShellLink.GetTarget(entry.FullPath) is { } target && Directory.Exists(target) ? target : null;
    }

    /// <summary>ダブルクリックで開く。Alt を押しながらなら、フォルダーを分割した新しい区画で開く。</summary>
    void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        Use(sender);
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileEntry entry)
        {
            OpenEntries(new[] { entry }, newPane: IsDown(VirtualKey.Menu));
        }
    }

    List<FileEntry> SelectedEntries() => FileList.SelectedItems.OfType<FileEntry>().ToList();

    static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    async void FileList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        Use(sender);
        bool ctrl = IsDown(VirtualKey.Control);
        bool shift = IsDown(VirtualKey.Shift);
        bool alt = IsDown(VirtualKey.Menu);
        if (alt) return;

        switch (e.Key)
        {
            case VirtualKey.Back:
                e.Handled = true;
                if (SettingsStore.Current.BackspaceGoesBack) await _nav.GoBackAsync();
                else await _nav.GoUpAsync();
                break;
            case VirtualKey.X when ctrl && !shift:
                e.Handled = true;
                CutOrCopy(SelectedEntries(), cut: true);
                break;
            case VirtualKey.C when ctrl && !shift:
                e.Handled = true;
                CutOrCopy(SelectedEntries(), cut: false);
                break;
            case VirtualKey.V when ctrl && !shift:
                e.Handled = true;
                if (!_nav.IsVirtual) PasteInto(_nav.CurrentPath);
                break;
            case VirtualKey.F2:
                e.Handled = true;
                if (SelectedEntries() is [{ IsDrive: false, IsRecycled: false } one]) await RenameAsync(one);
                else if (SelectedEntries() is { Count: > 1 } many && !_nav.IsRecycleBin) await BulkRenameAsync(many);

                break;
            case VirtualKey.Delete:
                e.Handled = true;
                // ごみ箱の中では、いつも完全に削除する
                if (_nav.IsRecycleBin) DeleteRecycled(SelectedEntries());
                else Delete(SelectedEntries(), permanently: shift);
                break;
        }
    }

    // ---- 文字を打って、その名前の項目へ移る (Explorer と同じ) ----

    string _typeAhead = "";
    long _typeAheadAt;

    void FileList_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        Use(sender);
        char c = e.Character;
        if (!SettingsStore.Current.TypeToSelect) return;
        if (char.IsControl(c) || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu)) return;
        long now = Environment.TickCount64;
        if (now - _typeAheadAt > 1000) _typeAhead = "";
        _typeAheadAt = now;
        // スペースはプレビューに使うので、打ち始めには使わない (名前の途中の空白としてだけ受け取る)
        if (c == ' ' && _typeAhead.Length == 0) return;
        e.Handled = true;
        _typeAhead += c;

        if (_view.Count == 0) return;
        int current = FileList.SelectedIndex;
        // 同じ文字を続けて打ったときは、その文字で始まる次の項目へ (Explorer と同じ)
        bool repeat = _typeAhead.Length > 1 && _typeAhead.All(ch => char.ToLowerInvariant(ch) == char.ToLowerInvariant(c));
        string prefix = repeat ? c.ToString() : _typeAhead;
        int start = repeat || _typeAhead.Length == 1 ? current + 1 : Math.Max(current, 0);
        for (int i = 0; i < _view.Count; i++)
        {
            var entry = _view[(start + i) % _view.Count];
            if (entry.Name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                FileList.SelectedItems.Clear();
                FileList.SelectedItem = entry;
                FileList.ScrollIntoView(entry);
                (FileList.ContainerFromItem(entry) as ListViewItem)?.Focus(FocusState.Keyboard);
                return;
            }
        }
    }

    /// <summary>
    /// スペースはプレビュー、Enter は開く。ListView が自分で使う (選択の切り替えなど) 前に受け取る。
    /// カラム表示では ← → で上のフォルダー・選んだフォルダーへ移る。
    /// </summary>
    void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        Use(sender);
        if (TrySeekMedia(e)) return;
        if (TryColumnViewKey(e)) return;
        // 名前を打っている途中のスペースは、プレビューではなく名前の一部
        bool typing = _typeAhead.Length > 0 && Environment.TickCount64 - _typeAheadAt <= 1000;
        if (e.Key == VirtualKey.Space && !typing && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            TogglePreview();
        }
        else if (e.Key == VirtualKey.Enter && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            OpenEntries(SelectedEntries());
        }
        else if (e.Key == VirtualKey.Enter && IsDown(VirtualKey.Menu) && !IsDown(VirtualKey.Control))
        {
            // Alt+Enter はアクセラレーターでは届かないことがあるので、ここで受ける
            e.Handled = true;
            ShowSelectedProperties();
        }
        else if (e.Key == VirtualKey.Escape && IsPreviewOpen)
        {
            e.Handled = true;
            ClosePreview();
        }
    }

    void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PaneFrom(sender) is not { } pv) return;
        if (pv.Mode == ViewMode.Columns) UpdateChildColumn(pv);
        if (pv != _pane) return;
        UpdateStatus();
        UpdateCommandBar();
        if (IsPreviewOpen && (e.AddedItems.LastOrDefault() ?? FileList.SelectedItem) is FileEntry entry && entry != _previewEntry)
        {
            // 編集中のファイルは、一覧の読み直しで選び直されても作り直さない
            if (IsEditingText(entry.FullPath)) _previewEntry = entry;
            else _ = LoadPreviewAsync(entry);
        }
    }

    /// <summary>左側の項目のクリック。Alt を押しながらなら、分割した新しい区画で開く。</summary>
    async void Sidebar_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SidebarItem item) return;
        if (IsDown(VirtualKey.Menu)) AddPane(item.Path);
        else await _nav.NavigateAsync(item.Path);
    }

    void UnpinMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) SettingsStore.SetPinned(item.Path, false);
    }

    void SidebarNewTabMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) NewTab(item.Path);
    }

    void SidebarNewPaneMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) AddPane(item.Path);
    }

    async void BackButton_Click(object sender, RoutedEventArgs e) => await _nav.GoBackAsync();
    async void ForwardButton_Click(object sender, RoutedEventArgs e) => await _nav.GoForwardAsync();
    async void UpButton_Click(object sender, RoutedEventArgs e) => await _nav.GoUpAsync();
    void RefreshButton_Click(object sender, RoutedEventArgs e) => Refresh();

    void Refresh()
    {
        if (!_nav.IsVirtual) FolderSizeService.Invalidate(_nav.CurrentPath);
        _pane.ColumnCache.Clear();
        _ = _nav.RefreshAsync();
        if (_pane.Mode == ViewMode.Columns) UpdateColumnView(_pane, rebuildAncestors: true);
    }

    void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nav.IsVirtual) return;
        SettingsStore.SetPinned(_nav.CurrentPath, !SettingsStore.IsPinned(_nav.CurrentPath));
    }

    void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        string? select = FileList.SelectedItems.Count == 1 && FileList.SelectedItem is FileEntry { IsDrive: false } entry
            ? entry.FullPath
            : null;
        if (_nav.IsRecycleBin) select = null; // ごみ箱の中の実体のパスは、Explorer では選べない
        ShowError(ShellLauncher.OpenInExplorer(_nav.CurrentPath, select));
    }

    void HideMenu_Click(object sender, RoutedEventArgs e) => HideWindow();

    void ExitMenu_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).Shutdown();

    void JobAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Job job) JobService.CancelOrDismiss(job);
    }

    // ---- アドレスバー ----

    async void AddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (await _nav.NavigateAsync(AddressBox.Text)) FileList.Focus(FocusState.Keyboard);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            AddressBox.Text = _nav.DisplayPath;
            FileList.Focus(FocusState.Keyboard);
        }
    }

    void AddressBox_GotFocus(object sender, RoutedEventArgs e) => AddressBox.SelectAll();

    void AddressBox_LostFocus(object sender, RoutedEventArgs e)
    {
        AddressBox.Text = _nav.DisplayPath;
        ShowBreadcrumb();
    }

    // ---- キーボード・マウスのショートカット ----

    void AddKeyboardShortcuts()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action, bool whenTyping = true)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                if (!whenTyping && FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox) return;
                args.Handled = true;
                action();
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }

        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, () => _ = _nav.GoBackAsync());
        Add(VirtualKey.Right, VirtualKeyModifiers.Menu, () => _ = _nav.GoForwardAsync());
        Add(VirtualKey.Up, VirtualKeyModifiers.Menu, () => _ = _nav.GoUpAsync());
        Add(VirtualKey.F5, VirtualKeyModifiers.None, Refresh);
        Add(VirtualKey.L, VirtualKeyModifiers.Control, FocusAddressBox);
        Add(VirtualKey.D, VirtualKeyModifiers.Menu, FocusAddressBox);
        Add(VirtualKey.F, VirtualKeyModifiers.Control, FocusSearchBox);
        Add(VirtualKey.E, VirtualKeyModifiers.Control, FocusSearchBox);
        Add(VirtualKey.F3, VirtualKeyModifiers.None, FocusSearchBox);
        // 文字の入力中 (アドレスバー・絞り込み) は、文字の「元に戻す」に任せる
        Add(VirtualKey.Z, VirtualKeyModifiers.Control, Undo, whenTyping: false);
        Add(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, CopySelectedPaths);
        Add(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = NewFolderAsync());
        Add(VirtualKey.N, VirtualKeyModifiers.Control, () => App.WindowManager.OpenNormalWindow());
        Add(VirtualKey.T, VirtualKeyModifiers.Control, () => NewTab());
        Add(VirtualKey.T, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ReopenClosedTab);
        Add(VirtualKey.P, VirtualKeyModifiers.Control, () => _ = ShowQuickJumpAsync());

        Add(VirtualKey.W, VirtualKeyModifiers.Control, () => CloseTab(_tab));
        Add(VirtualKey.Tab, VirtualKeyModifiers.Control, () => SelectNeighborTab(1));
        Add(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => SelectNeighborTab(-1));
        // F6 で、分割した区画の間を移る
        Add(VirtualKey.F6, VirtualKeyModifiers.None, () => SelectNeighborPane(1));
        Add(VirtualKey.F6, VirtualKeyModifiers.Shift, () => SelectNeighborPane(-1));
        Add(VirtualKey.B, VirtualKeyModifiers.Control, ToggleSidebar);
        Add(VirtualKey.H, VirtualKeyModifiers.Control, () => SetShowHidden(!SettingsStore.Current.ShowHidden, null));
        // VK_OEM_3: 日本語配列の「@」、英語配列の「`」
        Add((VirtualKey)192, VirtualKeyModifiers.Control, ToggleTerminal);
        // VK_OEM_COMMA: 設定
        Add((VirtualKey)188, VirtualKeyModifiers.Control, () => OpenSettings(SettingsPage.General));
        // このモニターで寄せる端を変える (オーバーレイだけ)
        var ctrlAlt = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu;
        Add(VirtualKey.Left, ctrlAlt, () => DockTo(DockSide.Left));
        Add(VirtualKey.Right, ctrlAlt, () => DockTo(DockSide.Right));
        Add(VirtualKey.Up, ctrlAlt, () => DockTo(DockSide.Top));
        Add(VirtualKey.Down, ctrlAlt, () => DockTo(DockSide.Bottom));
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    void FocusAddressBox()
    {
        // パンくずから入力欄に切り替える (フォーカスが外れたら、パンくずに戻す)
        BreadcrumbHost.Visibility = Visibility.Collapsed;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Text = _nav.DisplayPath;
        AddressBox.Focus(FocusState.Keyboard);
        AddressBox.SelectAll();
    }

    void ShowBreadcrumb()
    {
        // 「いつもパスを文字で出す」設定なら、入力欄のままにする
        bool text = SettingsStore.Current.ShowPathText;
        AddressBox.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        BreadcrumbHost.Visibility = text ? Visibility.Collapsed : Visibility.Visible;
    }

    void ApplyAddressMode()
    {
        if (AddressBox.FocusState == FocusState.Unfocused) ShowBreadcrumb();
    }

    void BreadcrumbHost_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // パンくずの項目のクリックは ItemClicked に任せ、空いている所なら入力に切り替える
        if (FindAncestor<BreadcrumbBarItem>(e.OriginalSource as DependencyObject) is not null) return;
        FocusAddressBox();
    }

    async void Breadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is AddressSegment segment && !(NavigationState.SamePath(segment.Path, _nav.CurrentPath)))
        {
            await _nav.NavigateAsync(segment.Path.Length == 0 ? "PC" : segment.Path);
        }
    }

    /// <summary>マウスの「戻る」「進む」ボタン。</summary>
    void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!SettingsStore.Current.MouseBackForward) return;
        var props = e.GetCurrentPoint(Root).Properties;
        if (props.IsXButton1Pressed)
        {
            e.Handled = true;
            _ = _nav.GoBackAsync();
        }
        else if (props.IsXButton2Pressed)
        {
            e.Handled = true;
            _ = _nav.GoForwardAsync();
        }
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is ScrollViewer found) return found;
        }
        return null;
    }

    static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T) element = VisualTreeHelper.GetParent(element);
        return element as T;
    }
}
