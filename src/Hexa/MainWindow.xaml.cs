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
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Hexa;

/// <summary>
/// 1 台のモニターを受け持つウィンドウ。タブの組と各タブのフォルダーは TabSet を通して全ウィンドウで共有し、
/// どのタブを見ているかはウィンドウごとに持つ。閉じるボタンでは隠すだけで、終了はメニューの「Hexa を終了」から。
/// </summary>
public sealed partial class MainWindow : Window
{
    readonly TabSet _tabs = TabSet.Instance;
    NavigationState _nav;
    NavigationState? _shownTab;
    string? _shownPath;
    bool _allowClose;
    bool _syncingTabs;

    /// <summary>このウィンドウでの並べ方 (ウィンドウごと)。</summary>
    SortColumn _sort = SortColumn.Name;
    bool _sortDescending;

    /// <summary>いま一覧に出している並び (_nav.Entries を並べ替えたもの)。</summary>
    List<FileEntry> _view = [];

    public IntPtr Hwnd { get; }
    public bool IsShown => AppWindow.IsVisible;

    public MainWindow(DisplayArea area)
    {
        InitializeComponent();
        Hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.Closing += AppWindow_Closing;
        PlaceOn(area);

        QuickList.ItemsSource = SidebarItem.QuickAccess();
        UpdatePinnedList();
        UpdateDriveList();
        UpdateHotkeyHint();
        App.HotkeyChanged += UpdateHotkeyHint;
        InitializeDockMenu();
        Root.SizeChanged += Root_SizeChanged;
        JobList.ItemsSource = JobService.Jobs;

        foreach (var tab in _tabs.Tabs) Tabs.TabItems.Add(CreateTabItem(tab));
        UpdateTabClosable();
        _nav = _tabs.LastActive ?? _tabs.Tabs[0];
        SelectTabItem(_nav);

        _tabs.TabAdded += TabSet_TabAdded;
        _tabs.TabRemoved += TabSet_TabRemoved;
        _tabs.TabChanged += TabSet_TabChanged;
        _tabs.TabError += TabSet_TabError;
        _tabs.DrivesChanged += TabSet_DrivesChanged;
        SettingsStore.PinnedChanged += SettingsStore_PinnedChanged;
        SettingsStore.ViewChanged += SettingsStore_ViewChanged;
        FolderSizeService.Changed += FolderSizeService_Changed;
        Closed += (_, _) =>
        {
            _tabs.TabAdded -= TabSet_TabAdded;
            _tabs.TabRemoved -= TabSet_TabRemoved;
            _tabs.TabChanged -= TabSet_TabChanged;
            _tabs.TabError -= TabSet_TabError;
            _tabs.DrivesChanged -= TabSet_DrivesChanged;
            SettingsStore.PinnedChanged -= SettingsStore_PinnedChanged;
            SettingsStore.ViewChanged -= SettingsStore_ViewChanged;
            FolderSizeService.Changed -= FolderSizeService_Changed;
            App.HotkeyChanged -= UpdateHotkeyHint;
            FolderSizeService.Unwatch(this);
            ClosePreview();
            _terminal?.Dispose();
        };

        AddKeyboardShortcuts();
        foreach (var item in ViewModeItems()) ViewModeMenu.Items.Add(item);
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);

        ApplyViewSettings();
        ShowState(null);
    }

    // ---- 表示・非表示と配置 ----

    public void ShowAndActivate(DisplayArea area)
    {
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

    public void HideWindow()
    {
        ClosePreview();
        RememberThickness();
        AppWindow.Hide();
    }

    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose) return;
        args.Cancel = true;
        ClosePreview();
        RememberThickness();
        sender.Hide();
    }

    // ---- タブ (組は全ウィンドウで共有、選択はウィンドウごと) ----

    static TabViewItem CreateTabItem(NavigationState tab)
    {
        var item = new TabViewItem { Tag = tab };
        UpdateTabItem(item, tab);
        return item;
    }

    static void UpdateTabItem(TabViewItem item, NavigationState tab)
    {
        item.Header = tab.DisplayName;
        item.IconSource = new FontIconSource
        {
            Glyph = tab.IsComputer ? FileKinds.DriveGlyph : FileKinds.FolderGlyph,
            Foreground = new SolidColorBrush(tab.IsComputer ? FileKinds.DriveColor : FileKinds.FolderColor),
        };
        ToolTipService.SetToolTip(item, tab.DisplayPath);
    }

    TabViewItem? FindTabItem(NavigationState tab) =>
        Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(i => i.Tag == tab);

    void SelectTabItem(NavigationState tab)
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
        foreach (var item in Tabs.TabItems.OfType<TabViewItem>()) item.IsClosable = closable;
    }

    void SwitchTo(NavigationState tab)
    {
        _nav = tab;
        _tabs.LastActive = tab;
        SelectTabItem(tab);
        ClosePreview();
        ErrorBar.IsOpen = false;
        ShowState(null);
    }

    /// <summary>新しいタブを今のタブの右に作り、このウィンドウで選ぶ。path を省くと今のフォルダー。</summary>
    async void NewTab(string? path = null)
    {
        string target = path ?? _nav.CurrentPath;
        var tab = _tabs.Create(_tabs.Tabs.ToList().IndexOf(_nav) + 1);
        SwitchTo(tab);
        await TabSet.OpenOrHomeAsync(tab, target);
        _tabs.SaveTabs();
    }

    void CloseTab(NavigationState tab) => _tabs.Remove(tab);

    void SelectNeighborTab(int delta)
    {
        int count = _tabs.Tabs.Count;
        if (count <= 1) return;
        int index = _tabs.Tabs.ToList().IndexOf(_nav);
        SwitchTo(_tabs.Tabs[((index + delta) % count + count) % count]);
    }

    void TabSet_TabAdded(object? sender, TabEventArgs e)
    {
        _syncingTabs = true;
        Tabs.TabItems.Insert(e.Index, CreateTabItem(e.Tab));
        _syncingTabs = false;
        UpdateTabClosable();
        SelectTabItem(_nav);
    }

    void TabSet_TabRemoved(object? sender, TabEventArgs e)
    {
        if (FindTabItem(e.Tab) is not TabViewItem item) return;
        _syncingTabs = true;
        Tabs.TabItems.Remove(item);
        _syncingTabs = false;
        UpdateTabClosable();
        if (e.Tab == _nav) SwitchTo(_tabs.Tabs[Math.Min(e.Index, _tabs.Tabs.Count - 1)]);
        else SelectTabItem(_nav);
    }

    void TabSet_TabChanged(object? sender, TabChangedEventArgs e)
    {
        if (FindTabItem(e.Tab) is TabViewItem item) UpdateTabItem(item, e.Tab);
        if (e.Tab != _nav) return;
        ErrorBar.IsOpen = false;
        ShowState(e.SelectPath);
    }

    void TabSet_TabError(object? sender, TabErrorEventArgs e)
    {
        if (e.Tab == _nav) ShowError(e.Message);
    }

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs) return;
        if (Tabs.SelectedItem is TabViewItem { Tag: NavigationState tab } && tab != _nav) SwitchTo(tab);
    }

    void Tabs_AddTabButtonClick(TabView sender, object args) => NewTab();

    void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is NavigationState tab) CloseTab(tab);
    }

    void NewTabMenu_Click(object sender, RoutedEventArgs e) => NewTab();

    // ---- 共有状態の反映 ----

    void TabSet_DrivesChanged(object? sender, EventArgs e) => UpdateDriveList();

    void SettingsStore_PinnedChanged(object? sender, EventArgs e)
    {
        UpdatePinnedList();
        UpdatePinButton();
    }

    void SettingsStore_ViewChanged(object? sender, EventArgs e)
    {
        ApplyViewSettings();
        RenderList(null, keepSelection: true);
        StartFolderSizes();
        UpdateStatus();
    }

    /// <summary>コンパクト表示・サイドバー・合計サイズの列 (全ウィンドウ共通の設定)。</summary>
    void ApplyViewSettings()
    {
        var s = SettingsStore.Current;
        CompactMenu.IsChecked = s.Compact;
        SidebarMenu.IsChecked = s.SidebarOpen;
        FolderSizeMenu.IsChecked = s.ShowFolderSizes;

        ApplySidebarWidth();
        Sidebar.Visibility = s.SidebarOpen ? Visibility.Visible : Visibility.Collapsed;

        var fileStyle = (Style)Root.Resources[s.Compact ? "FileItemCompactStyle" : "FileItemStyle"];
        var sideStyle = (Style)Root.Resources[s.Compact ? "SidebarItemCompactStyle" : "SidebarItemStyle"];
        bool details = s.ViewMode == ViewMode.Details;
        foreach (var item in ViewModeMenu.Items.OfType<ToggleMenuFlyoutItem>()) item.IsChecked = Equals(item.Tag, s.ViewMode);
        var panel = (ItemsPanelTemplate)Root.Resources[details ? "DetailsPanel" : "IconsPanel"];
        if (!ReferenceEquals(FileList.ItemsPanel, panel))
        {
            FileList.ItemsSource = null; // 並べ方を変える間は空にする (このあと RenderList で入れ直す)
            FileList.ItemsPanel = panel;
        }
        FileList.ItemContainerStyle = details ? fileStyle : (Style)Root.Resources["FileIconItemStyle"];
        QuickList.ItemContainerStyle = sideStyle;
        PinnedList.ItemContainerStyle = sideStyle;
        DriveList.ItemContainerStyle = sideStyle;
        // 作り済みの行に新しい形を当てるため、左側の一覧も入れ直す
        QuickList.ItemsSource = SidebarItem.QuickAccess();
        UpdatePinnedList();
        UpdateDriveList();

        ApplyColumns();
        if (!s.ShowFolderSizes && _sort == SortColumn.TotalSize)
        {
            _sort = SortColumn.Name;
            _sortDescending = false;
        }
        if (!s.ShowFolderSizes) FolderSizeService.Unwatch(this);
        UpdateSortHeaders();
    }

    void ApplySidebarWidth() =>
        SidebarColumn.Width = new GridLength(!SettingsStore.Current.SidebarOpen ? 0 : IsNarrowWindow ? 150 : 220);

    /// <summary>表示形式と幅に合わせて、行の形と見出しの列を決める。</summary>
    void ApplyColumns()
    {
        var s = SettingsStore.Current;
        bool narrow = _narrowColumns = NeedsNarrowColumns();
        FileList.ItemTemplate = (DataTemplate)Root.Resources[s.ViewMode switch
        {
            ViewMode.SmallIcons => "SmallIconTemplate",
            ViewMode.MediumIcons => "MediumIconTemplate",
            ViewMode.LargeIcons => "LargeIconTemplate",
            ViewMode.ExtraLargeIcons => "ExtraLargeIconTemplate",
            _ => (s.ShowFolderSizes ? "FileTemplateWithTotal" : "FileTemplate") + (narrow ? "Narrow" : ""),
        }];
        // 狭いときは名前と、サイズ (合計サイズの列を出すなら合計サイズ) だけ
        ModifiedColumn.Width = new GridLength(narrow ? 0 : 140);
        TypeColumn.Width = new GridLength(narrow ? 0 : 170);
        SizeColumn.Width = new GridLength(!narrow ? 110 : s.ShowFolderSizes ? 0 : 80);
        TotalColumn.Width = new GridLength(!s.ShowFolderSizes ? 0 : narrow ? 90 : 170);
        SortModifiedButton.Visibility = SortTypeButton.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SortSizeButton.Visibility = narrow && s.ShowFolderSizes ? Visibility.Collapsed : Visibility.Visible;
        SortTotalButton.Visibility = s.ShowFolderSizes ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowState(string? selectPath)
    {
        string path = _nav.CurrentPath;
        bool sameFolder = _shownTab == _nav && _shownPath is not null && NavigationState.SamePath(path, _shownPath);
        if (!sameFolder) ClosePreview();

        // 同じフォルダーの読み直し (変更の自動反映など) では、選択とスクロール位置を保つ
        RenderList(selectPath, keepSelection: sameFolder && selectPath is null);
        _shownPath = path;
        _shownTab = _nav;

        if (AddressBox.FocusState == FocusState.Unfocused) AddressBox.Text = _nav.DisplayPath;
        Title = $"{_nav.DisplayName} - Hexa";
        BackButton.IsEnabled = _nav.CanGoBack;
        ForwardButton.IsEnabled = _nav.CanGoForward;
        UpButton.IsEnabled = _nav.CanGoUp;
        EmptyText.Visibility = _nav.Entries.Count == 0 && !_nav.IsComputer ? Visibility.Visible : Visibility.Collapsed;
        UpdatePinButton();
        StartFolderSizes();
        UpdateStatus();
    }

    /// <summary>一覧を並べ直して出す。keepSelection なら選択とスクロール位置を保つ。</summary>
    void RenderList(string? selectPath, bool keepSelection)
    {
        HashSet<string>? keepSelected = null;
        double? keepOffset = null;
        if (keepSelection)
        {
            keepSelected = FileList.SelectedItems.OfType<FileEntry>()
                .Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            keepOffset = FindScrollViewer(FileList)?.VerticalOffset;
        }

        var view = _nav.Entries.ToList();
        if (_sort != SortColumn.Name || _sortDescending) view.Sort(new FileEntryComparer(_sort, _sortDescending));
        _view = view;
        FileList.ItemsSource = view;

        if (selectPath is not null)
        {
            var target = view.FirstOrDefault(e => string.Equals(e.FullPath, selectPath, StringComparison.OrdinalIgnoreCase));
            if (target is not null)
            {
                FileList.SelectedItem = target;
                FileList.ScrollIntoView(target);
            }
        }
        else if (keepSelected is { Count: > 0 })
        {
            foreach (var entry in view)
            {
                if (keepSelected.Contains(entry.FullPath)) FileList.SelectedItems.Add(entry);
            }
        }
        if (keepOffset is double offset)
        {
            FileList.UpdateLayout();
            FindScrollViewer(FileList)?.ChangeView(null, offset, null, disableAnimation: true);
        }
    }

    void UpdateStatus()
    {
        int selected = FileList.SelectedItems.Count;
        string text = selected > 0
            ? $"{_view.Count} 個の項目   {selected} 個を選択"
            : $"{_view.Count} 個の項目";
        if (SettingsStore.Current.ShowFolderSizes && !_nav.IsComputer && _view.Count > 0)
        {
            text += _view.All(e => e.TotalSize.HasValue)
                ? $"   合計 {FileEntry.FormatBytes(_view.Sum(e => e.TotalSize ?? 0))}"
                : "   合計サイズを計算中…";
        }
        StatusText.Text = text;
    }

    void UpdatePinButton()
    {
        bool canPin = !_nav.IsComputer;
        bool pinned = canPin && SettingsStore.IsPinned(_nav.CurrentPath);
        PinButton.IsEnabled = canPin;
        PinIcon.Glyph = pinned ? "" : "";
        string pinText = pinned ? "ピン留めを外す" : "このフォルダーをピン留め";
        ToolTipService.SetToolTip(PinButton, pinText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PinButton, pinText);
    }

    void UpdatePinnedList()
    {
        var items = SettingsStore.Current.Pinned.Select(SidebarItem.Pinned).ToList();
        PinnedList.ItemsSource = items;
        PinnedEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateDriveList() => DriveList.ItemsSource = _tabs.Drives.Select(SidebarItem.Drive).ToList();

    void ShowError(string? error)
    {
        if (error is null) return;
        ErrorBar.Message = error;
        ErrorBar.IsOpen = true;
    }

    // ---- 表示形式 ----

    /// <summary>「表示形式」の選択肢 (全ウィンドウ共通の設定)。</summary>
    static IEnumerable<ToggleMenuFlyoutItem> ViewModeItems()
    {
        (ViewMode Mode, string Text)[] modes =
        [
            (ViewMode.ExtraLargeIcons, "特大アイコン"),
            (ViewMode.LargeIcons, "大アイコン"),
            (ViewMode.MediumIcons, "中アイコン"),
            (ViewMode.SmallIcons, "小アイコン"),
            (ViewMode.Details, "詳細"),
        ];
        foreach (var (mode, text) in modes)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = text,
                Tag = mode,
                IsChecked = SettingsStore.Current.ViewMode == mode,
            };
            item.Click += (_, _) => SettingsStore.ChangeView(s => s.ViewMode = mode);
            yield return item;
        }
    }

    // ---- 縮小画像 (アイコン表示) ----

    static readonly SemaphoreSlim ThumbnailGate = new(4);

    /// <summary>画面に出る行の分だけ、縮小画像を読み込む。</summary>
    void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not FileEntry { IsDrive: false } entry) return;
        uint size = SettingsStore.Current.ViewMode switch
        {
            ViewMode.MediumIcons => 64,
            ViewMode.LargeIcons => 128,
            ViewMode.ExtraLargeIcons => 256,
            _ => 0,
        };
        if (size == 0) return;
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

    // ---- 並べ替え ----

    void SortHeader_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string tag || !Enum.TryParse<SortColumn>(tag, out var column)) return;
        if (_sort == column)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sort = column;
            // 大きさと日付は、大きい順・新しい順から
            _sortDescending = column is SortColumn.Size or SortColumn.TotalSize or SortColumn.Modified;
        }
        UpdateSortHeaders();
        RenderList(null, keepSelection: true);
    }

    void UpdateSortHeaders()
    {
        void Set(Button button, string text, SortColumn column) =>
            button.Content = _sort == column ? $"{text} {(_sortDescending ? "▼" : "▲")}" : text;
        Set(SortNameButton, "名前", SortColumn.Name);
        Set(SortModifiedButton, "更新日時", SortColumn.Modified);
        Set(SortTypeButton, "種類", SortColumn.Type);
        Set(SortSizeButton, "サイズ", SortColumn.Size);
        Set(SortTotalButton, "合計サイズ", SortColumn.TotalSize);
    }

    // ---- ストレージ解析 (フォルダーの合計サイズ) ----

    /// <summary>見ているフォルダーの中 (か、それ自身) が変わったら、合計サイズを数え直す。</summary>
    void FolderSizeService_Changed(string folder)
    {
        if (_nav.IsComputer || !SettingsStore.Current.ShowFolderSizes) return;
        if (NavigationState.SamePath(folder, _nav.CurrentPath) || PathUtil.IsUnder(folder, _nav.CurrentPath))
        {
            StartFolderSizes();
        }
    }

    void StartFolderSizes()
    {
        if (!SettingsStore.Current.ShowFolderSizes || _nav.IsComputer)
        {
            FolderSizeService.Unwatch(this);
            return;
        }

        var view = _view;
        var dirs = view.Where(e => e.IsDirectory).ToList();
        var byPath = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            byPath[dir.FullPath] = dir;
            if (!dir.TotalSize.HasValue) dir.TotalPending = true;
        }
        UpdateRatios();

        FolderSizeService.Watch(this, _nav.CurrentPath, dirs.Select(d => d.FullPath).ToList(),
            (dir, size) =>
            {
                if (view != _view || !byPath.TryGetValue(dir, out var entry)) return;
                entry.TotalPending = false;
                entry.TotalSize = size;
                UpdateRatios();
            },
            () =>
            {
                if (view != _view) return;
                foreach (var dir in dirs) dir.TotalPending = false;
                UpdateRatios();
                UpdateStatus();
                // 合計サイズ順なら、数え終わってから一度だけ並べ直す (数えている間に行が動き回らないように)
                if (_sort == SortColumn.TotalSize) RenderList(null, keepSelection: true);
            });
    }

    void UpdateRatios()
    {
        long max = _view.Count == 0 ? 0 : _view.Max(e => e.TotalSize ?? 0);
        foreach (var entry in _view)
        {
            if (entry.IsDrive) continue;
            entry.SizeRatio = max > 0 ? (entry.TotalSize ?? 0) * 100.0 / max : 0;
        }
    }

    void FolderSizeMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.ShowFolderSizes = FolderSizeMenu.IsChecked);

    void CompactMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.Compact = CompactMenu.IsChecked);

    void SidebarMenu_Click(object sender, RoutedEventArgs e) =>
        SettingsStore.ChangeView(s => s.SidebarOpen = SidebarMenu.IsChecked);

    void SidebarButton_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    static void ToggleSidebar() => SettingsStore.ChangeView(s => s.SidebarOpen = !s.SidebarOpen);

    // ---- 移動 ----

    async void OpenEntries(IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == 0) return;
        if (entries.Count == 1 && entries[0].IsDirectory)
        {
            await _nav.NavigateAsync(entries[0].FullPath);
            return;
        }
        foreach (var entry in entries.Where(e => !e.IsDirectory))
        {
            ShowError(ShellLauncher.Open(entry.FullPath));
        }
    }

    void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileEntry entry)
        {
            OpenEntries(new[] { entry });
        }
    }

    List<FileEntry> SelectedEntries() => FileList.SelectedItems.OfType<FileEntry>().ToList();

    static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    async void FileList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = IsDown(VirtualKey.Control);
        bool shift = IsDown(VirtualKey.Shift);
        bool alt = IsDown(VirtualKey.Menu);
        if (alt) return;

        switch (e.Key)
        {
            case VirtualKey.Back:
                e.Handled = true;
                await _nav.GoBackAsync();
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
                PasteInto(_nav.CurrentPath);
                break;
            case VirtualKey.F2:
                e.Handled = true;
                if (SelectedEntries() is [{ IsDrive: false } one]) await RenameAsync(one);
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                Delete(SelectedEntries());
                break;
        }
    }

    /// <summary>
    /// スペースはプレビュー、Enter は開く。ListView が自分で使う (選択の切り替えなど) 前に受け取る。
    /// </summary>
    void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (TrySeekMedia(e)) return;
        if (e.Key == VirtualKey.Space && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            TogglePreview();
        }
        else if (e.Key == VirtualKey.Enter && !IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu))
        {
            e.Handled = true;
            OpenEntries(SelectedEntries());
        }
        else if (e.Key == VirtualKey.Escape && IsPreviewOpen)
        {
            e.Handled = true;
            ClosePreview();
        }
    }

    void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
        if (IsPreviewOpen && (e.AddedItems.LastOrDefault() ?? FileList.SelectedItem) is FileEntry entry && entry != _previewEntry)
        {
            _ = LoadPreviewAsync(entry);
        }
    }

    async void Sidebar_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SidebarItem item) await _nav.NavigateAsync(item.Path);
    }

    void UnpinMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) SettingsStore.SetPinned(item.Path, false);
    }

    void SidebarNewTabMenu_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SidebarItem item) NewTab(item.Path);
    }

    async void BackButton_Click(object sender, RoutedEventArgs e) => await _nav.GoBackAsync();
    async void ForwardButton_Click(object sender, RoutedEventArgs e) => await _nav.GoForwardAsync();
    async void UpButton_Click(object sender, RoutedEventArgs e) => await _nav.GoUpAsync();
    void RefreshButton_Click(object sender, RoutedEventArgs e) => Refresh();

    void Refresh()
    {
        if (!_nav.IsComputer) FolderSizeService.Invalidate(_nav.CurrentPath);
        _ = _nav.RefreshAsync();
    }

    void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_nav.IsComputer) return;
        SettingsStore.SetPinned(_nav.CurrentPath, !SettingsStore.IsPinned(_nav.CurrentPath));
    }

    void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        string? select = FileList.SelectedItems.Count == 1 && FileList.SelectedItem is FileEntry { IsDrive: false } entry
            ? entry.FullPath
            : null;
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

    void AddressBox_LostFocus(object sender, RoutedEventArgs e) => AddressBox.Text = _nav.DisplayPath;

    // ---- キーボード・マウスのショートカット ----

    void AddKeyboardShortcuts()
    {
        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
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
        Add(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, CopySelectedPaths);
        Add(VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = NewFolderAsync());
        Add(VirtualKey.T, VirtualKeyModifiers.Control, () => NewTab());
        Add(VirtualKey.W, VirtualKeyModifiers.Control, () => CloseTab(_nav));
        Add(VirtualKey.Tab, VirtualKeyModifiers.Control, () => SelectNeighborTab(1));
        Add(VirtualKey.Tab, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => SelectNeighborTab(-1));
        Add(VirtualKey.B, VirtualKeyModifiers.Control, ToggleSidebar);
        // VK_OEM_3: 日本語配列の「@」、英語配列の「`」
        Add((VirtualKey)192, VirtualKeyModifiers.Control, ToggleTerminal);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    void FocusAddressBox()
    {
        AddressBox.Focus(FocusState.Keyboard);
        AddressBox.SelectAll();
    }

    /// <summary>マウスの「戻る」「進む」ボタン。</summary>
    void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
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
