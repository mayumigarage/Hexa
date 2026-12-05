using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Hexa.Controls;
using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Hexa;

/// <summary>
/// 区画 1 つの、このウィンドウでの表示。区画のフォルダーと履歴 (NavigationState) は全ウィンドウで共有し、
/// 一覧の部品・並べ替え・グループ化・絞り込み・縮めているかは、ウィンドウごとに持つ。
/// </summary>
internal sealed class PaneView(NavigationState nav, FilePaneControl control)
{
    public NavigationState Nav { get; } = nav;
    public FilePaneControl Control { get; } = control;
    public ListView List => Control.FileList;
    /// <summary>詳細表示の列 (見出しと行で共有する)。区画の幅で変わるので区画ごと。</summary>
    public ColumnLayout Columns { get; } = new();
    public bool ColumnsForRecycleBin { get; set; }
    public bool ColumnsForComputer { get; set; }
    public bool ColumnsForSearch { get; set; }
    public bool ColumnsForShell { get; set; }
    public bool NarrowColumns { get; set; }
    /// <summary>一覧に当てている表示形式。まだ当てていなければ null。</summary>
    public ViewMode? AppliedMode { get; set; }
    /// <summary>開いているフォルダーの表示形式 (フォルダーごとに覚えたもの)。</summary>
    public ViewMode Mode => SettingsStore.ViewModeFor(Nav.CurrentPath);
    public SortColumn Sort { get; set; } = SortColumn.Name;
    public bool SortDescending { get; set; }
    public GroupBy Group { get; set; }
    public NameFilter? Filter { get; set; }
    /// <summary>いま一覧に出している並び (絞り込み・並べ替え・グループ化の後)。</summary>
    public List<FileEntry> View { get; set; } = [];
    /// <summary>一覧の ItemsSource (グループ化していないとき)。行を入れ替えるだけで済むときに使う。</summary>
    public ObservableCollection<FileEntry>? Items { get; set; }
    /// <summary>一覧に出しているフォルダー。</summary>
    public string? ShownPath { get; set; }
    /// <summary>最後に使った順番 (大きいほど新しい)。幅が足りないときは、古いものから縮める。</summary>
    public long LastUsed { get; set; }
    /// <summary>区画のバーの「縮める」で縮めた。</summary>
    public bool ManualMinimized { get; set; }
    public bool LoadingSortProperties { get; set; }
    /// <summary>カラム表示で読んだフォルダーの中身 (F5 で捨てる)。</summary>
    public Dictionary<string, IReadOnlyList<FileEntry>> ColumnCache { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>カラム表示で、上のフォルダーの列を作ったときのフォルダー。</summary>
    public string? AncestorsPath { get; set; }
    /// <summary>カラム表示の右の列の読み込みの番号 (古い読み込みの結果を捨てる)。</summary>
    public int ChildVersion { get; set; }
}

// 区画 (タブの分割)。並びはタブ (TabState) の木で、全ウィンドウで同じ。縮めているかはウィンドウごと。
// 幅 (高さ) が足りず、区画が設定の最小の大きさより小さくなるときは、使ってから長い区画 (同じなら右・下) から細い帯に縮める。
// 帯をクリックすると広がり、代わりに、使ってから一番長い区画が縮む。
public sealed partial class MainWindow
{
    /// <summary>縮めた区画の帯の太さ。</summary>
    const double StripSize = 30;
    /// <summary>区画の境目 (ドラッグで大きさを変える) の太さ。</summary>
    const double SplitterSize = 6;

    readonly Dictionary<NavigationState, PaneView> _paneViews = [];
    /// <summary>一覧 (区画の一覧・カラム表示の列) から、その区画へ。</summary>
    readonly Dictionary<ListViewBase, PaneView> _listToPane = [];
    /// <summary>選んでいる区画。ツールバー・アドレス・コマンド バーの操作は、この区画に対して行う。</summary>
    PaneView _pane;
    long _paneClock;
    /// <summary>このウィンドウで区画を足した。足した区画を選ぶ。</summary>
    bool _activateAddedPane;

    // ---- 区画の表示を作る・捨てる ----

    PaneView EnsurePaneView(NavigationState nav)
    {
        if (_paneViews.TryGetValue(nav, out var existing)) return existing;
        var control = new FilePaneControl();
        var pv = new PaneView(nav, control);
        _paneViews[nav] = pv;

        var list = control.FileList;
        _listToPane[list] = pv;
        _listToPane[control.ChildItems] = pv;
        list.Tag = pv.Columns;
        list.DoubleTapped += FileList_DoubleTapped;
        list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(FileList_PointerPressedForMiddle), true);

        list.KeyDown += FileList_KeyDown;
        list.PreviewKeyDown += FileList_PreviewKeyDown;
        list.CharacterReceived += FileList_CharacterReceived;
        list.SelectionChanged += FileList_SelectionChanged;
        list.ContextRequested += FileList_ContextRequested;
        list.ContainerContentChanging += FileList_ContainerContentChanging;
        list.DragItemsStarting += FileList_DragItemsStarting;
        list.DragItemsCompleted += FileList_DragItemsCompleted;
        list.DragEnter += Drop_DragEnter;
        list.DragLeave += Drop_DragLeave;
        list.DragOver += FileList_DragOver;
        list.Drop += FileList_Drop;
        list.GroupStyle.Add(new GroupStyle
        {
            HidesIfEmpty = true,
            HeaderTemplate = (DataTemplate)Root.Resources["GroupHeaderTemplate"],
        });
        InitializeMarquee(list);
        control.HeaderGrid.ContextRequested += HeaderGrid_ContextRequested;

        // 区画のバー: ボタン、掴んで動かす、右クリックで並べ方
        control.ToTab.Click += (_, _) => DetachPaneToTab(pv);
        control.Minimize.Click += (_, _) => MinimizePane(pv);
        control.ClosePane.Click += (_, _) => ClosePane(pv);
        control.StripButton.Click += (_, _) => ExpandPane(pv);
        control.BarGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => Bar_PointerPressed(pv, e)), true);
        control.BarGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => Bar_PointerMoved(pv, e)), true);
        control.BarGrid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => Bar_PointerReleased(pv, e)), true);
        control.BarGrid.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndBarDrag()), true);
        control.BarGrid.DoubleTapped += (_, _) => EqualizeOrExpand(pv);
        control.BarGrid.ContextRequested += (_, e) => ShowPaneBarMenu(pv, e);
        control.StripButton.ContextRequested += (_, e) => ShowPaneBarMenu(pv, e);

        // 区画の中を触ったら、その区画を選ぶ
        control.GotFocus += (_, _) => ActivatePane(pv);
        control.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => ActivatePane(pv)), true);
        control.SizeChanged += (_, _) => PaneControl_SizeChanged(pv);

        // カラム表示の右の列 (選んだフォルダーの中身)
        control.ChildItems.ItemTemplate = (DataTemplate)Root.Resources["ColumnItemTemplate"];
        control.ChildItems.ItemClick += ChildList_ItemClick;
        return pv;
    }

    /// <summary>どのタブにもなくなった区画の表示を捨てる。</summary>
    void DisposeStalePaneViews()
    {
        foreach (var (nav, pv) in _paneViews.ToList())
        {
            if (_tabs.OwnerOf(nav) is not null) continue;
            FolderSizeService.Unwatch(pv);
            if (pv.Control.Parent is Panel parent) parent.Children.Remove(pv.Control);
            ClearAncestorColumns(pv);
            _paneViews.Remove(nav);
            _listToPane.Remove(pv.List);
            _listToPane.Remove(pv.Control.ChildItems);
            pv.List.ItemsSource = null;
        }
    }

    /// <summary>部品 (一覧など) がどの区画のものか。</summary>
    PaneView? PaneFrom(object? sender)
    {
        if (sender is ListViewBase list && _listToPane.TryGetValue(list, out var found)) return found;
        for (var element = sender as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is FilePaneControl control) return _paneViews.Values.FirstOrDefault(p => p.Control == control);
        }
        return null;
    }

    /// <summary>操作された部品の区画を選ぶ (キー・クリックなどの処理の始めに呼ぶ)。</summary>
    void Use(object? sender)
    {
        if (PaneFrom(sender) is { } pv) ActivatePane(pv);
    }

    /// <summary>区画を選ぶ。ツールバーやアドレスを、その区画に合わせる。</summary>
    void ActivatePane(PaneView pv)
    {
        pv.LastUsed = ++_paneClock;
        if (pv == _pane || !_tab.Contains(pv.Nav)) return;
        var old = _pane;
        _pane = pv;
        ClosePreview();
        ErrorBar.IsOpen = false;
        UpdatePaneBar(old);
        UpdatePaneBar(pv);
        UpdateChrome();
    }

    // ---- タブの区画を並べる ----

    /// <summary>このウィンドウで見ているタブの区画を出す (タブを切り替えたとき・並びが変わったとき)。</summary>
    void ShowTab()
    {
        foreach (var nav in _tab.Panes) EnsurePaneView(nav);
        if (!_tab.Contains(_pane.Nav))
        {
            _pane = _tab.Panes.Select(p => _paneViews[p]).MaxBy(p => p.LastUsed)!;
        }
        // ほかのタブの区画は、合計サイズを数えない
        foreach (var pv in _paneViews.Values)
        {
            if (!_tab.Contains(pv.Nav)) FolderSizeService.Unwatch(pv);
        }
        BuildPaneLayout();
        foreach (var nav in _tab.Panes) ShowPane(_paneViews[nav], null);
        UpdateChrome();
    }

    /// <summary>並べたときの、木の形 (区画の組と向き)。同じ形なら作り直さず、大きさだけを変える。</summary>
    string? _layoutSignature;
    TabState? _layoutTab;
    /// <summary>分割 (枝) ごとの Grid。キーは根からの道 ("r/0/1")。</summary>
    readonly Dictionary<string, Grid> _splitGrids = [];

    static string Signature(PaneNode node) => node.IsLeaf
        ? RuntimeHelpers.GetHashCode(node.Pane!).ToString()
        : (node.Orientation == SplitOrientation.Horizontal ? "H(" : "V(") + string.Join(",", node.Children.Select(Signature)) + ")";

    void BuildPaneLayout()
    {
        string signature = Signature(_tab.Root);
        if (_layoutTab != _tab || signature != _layoutSignature)
        {
            _layoutTab = _tab;
            _layoutSignature = signature;
            _splitGrids.Clear();
            foreach (var pv in _paneViews.Values)
            {
                if (pv.Control.Parent is Panel parent) parent.Children.Remove(pv.Control);
            }
            PanesHost.Children.Clear();
            PanesHost.Children.Add(BuildNode(_tab.Root, "r"));
        }
        foreach (var nav in _tab.Panes) UpdatePaneBar(_paneViews[nav]);
        UpdatePaneSizes(force: true);
    }

    FrameworkElement BuildNode(PaneNode node, string key)
    {
        if (node.IsLeaf)
        {
            var control = EnsurePaneView(node.Pane!).Control;
            if (control.Parent is Panel old) old.Children.Remove(control);
            Grid.SetRow(control, 0);
            Grid.SetColumn(control, 0);
            return control;
        }
        var grid = new Grid();
        _splitGrids[key] = grid;
        bool horizontal = node.Orientation == SplitOrientation.Horizontal;
        for (int i = 0; i < node.Children.Count; i++)
        {
            if (i > 0)
            {
                AddDefinition(grid, horizontal, GridLength.Auto);
                var splitter = new PaneSplitter(horizontal, (Style)Root.Resources["PaneSplitterLineStyle"]) { Key = key, Index = i - 1 };
                splitter.PointerPressed += Splitter_PointerPressed;
                splitter.PointerMoved += Splitter_PointerMoved;
                splitter.PointerReleased += Splitter_PointerReleased;
                splitter.PointerCaptureLost += (_, _) => CommitSplitterDrag();
                splitter.DoubleTapped += (_, _) => _tabs.EqualizePanes(_tab);
                SetCell(splitter, horizontal, 2 * i - 1);
                grid.Children.Add(splitter);
            }
            AddDefinition(grid, horizontal, new GridLength(node.Weights[i], GridUnitType.Star));
            var child = BuildNode(node.Children[i], $"{key}/{i}");
            SetCell(child, horizontal, 2 * i);
            grid.Children.Add(child);
        }
        return grid;
    }

    static void AddDefinition(Grid grid, bool horizontal, GridLength length)
    {
        if (horizontal) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
        else grid.RowDefinitions.Add(new RowDefinition { Height = length });
    }

    static void SetDefinition(Grid grid, bool horizontal, int index, GridLength length)
    {
        if (horizontal)
        {
            if (index < grid.ColumnDefinitions.Count && grid.ColumnDefinitions[index].Width != length) grid.ColumnDefinitions[index].Width = length;
        }
        else if (index < grid.RowDefinitions.Count && grid.RowDefinitions[index].Height != length)
        {
            grid.RowDefinitions[index].Height = length;
        }
    }

    static void SetCell(FrameworkElement element, bool horizontal, int index)
    {
        Grid.SetColumn(element, horizontal ? index : 0);
        Grid.SetRow(element, horizontal ? 0 : index);
    }

    static PaneNode? NodeAt(PaneNode root, string key)
    {
        var node = root;
        foreach (var part in key.Split('/').Skip(1))
        {
            if (node.IsLeaf || !int.TryParse(part, out int index) || index >= node.Children.Count) return null;
            node = node.Children[index];
        }
        return node;
    }

    // ---- 幅が足りないときに縮める ----

    void PanesHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePaneSizes();

    /// <summary>縮める区画を決め直し、変わったら並びの大きさを当て直す。</summary>
    void UpdatePaneSizes(bool force = false)
    {
        if (_layoutTab != _tab) return;
        var minimized = ComputeMinimized(PanesHost.ActualWidth, PanesHost.ActualHeight);
        bool changed = force;
        foreach (var nav in _tab.Panes)
        {
            var pv = _paneViews[nav];
            bool min = minimized.Contains(nav);
            if (pv.Control.IsMinimized == min) continue;
            pv.Control.IsMinimized = min;
            changed = true;
        }
        if (changed) ApplySizes(_tab.Root, "r", minimized);
        // 選んでいる区画が縮んだら、最後に使った広い区画を選ぶ
        if (_pane.Control.IsMinimized && _tab.Panes.Select(p => _paneViews[p]).Where(p => !p.Control.IsMinimized).MaxBy(p => p.LastUsed) is { } next)
        {
            bool hadFocus = HasFocusWithin(_pane.Control);
            ActivatePane(next);
            if (hadFocus) next.List.Focus(FocusState.Programmatic);
        }
    }

    bool HasFocusWithin(UIElement element)
    {
        if (Root.XamlRoot is null) return false; // まだ一度も出していないウィンドウ
        for (var focused = FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject; focused is not null; focused = VisualTreeHelper.GetParent(focused))
        {
            if (focused == element) return true;
        }
        return false;
    }

    /// <summary>
    /// 縮める区画。手で縮めたものに加え、どこかの区画が最小の大きさ (設定) に足りない間、
    /// 使ってから長い区画 (同じなら右・下のもの) から、足りなさが減るものを縮める。少なくとも 1 つは広げておく。
    /// </summary>
    HashSet<NavigationState> ComputeMinimized(double width, double height)
    {
        var panes = _tab.Panes.Select(EnsurePaneView).ToList();
        var minimized = panes.Where(p => p.ManualMinimized).Select(p => p.Nav).ToHashSet();
        if (minimized.Count >= panes.Count && panes.MaxBy(p => p.LastUsed) is { } keep)
        {
            keep.ManualMinimized = false;
            minimized.Remove(keep.Nav);
        }
        if (!_tab.IsSplit || width <= 0 || height <= 0) return minimized;

        var s = SettingsStore.Current;
        double Shortage() => Deficit(_tab.Root, width, height, minimized, s.MinPaneWidth, s.MinPaneHeight);
        double deficit = Shortage();
        while (deficit > 0.5)
        {
            // 左から右・上から下の順の番号を添えて、使ってから長い順 (同じなら右・下から)
            var order = panes.Select((p, i) => (Pane: p, Index: i))
                .Where(x => !minimized.Contains(x.Pane.Nav))
                .OrderBy(x => x.Pane.LastUsed).ThenByDescending(x => x.Index)
                .Select(x => x.Pane).ToList();
            if (order.Count <= 1) break;
            PaneView? victim = null;
            foreach (var candidate in order.Take(order.Count - 1))
            {
                minimized.Add(candidate.Nav);
                bool helps = Shortage() < deficit - 0.5;
                minimized.Remove(candidate.Nav);
                if (!helps) continue;
                victim = candidate;
                break;
            }
            // 1 つ縮めただけでは減らない (格子で、列ごと縮めないと足りない) ときは、古いものから縮めていく
            victim ??= order[0];
            minimized.Add(victim.Nav);
            deficit = Shortage();
        }
        return minimized;
    }

    static bool AllMinimized(PaneNode node, ISet<NavigationState> minimized) =>
        node.IsLeaf ? minimized.Contains(node.Pane!) : node.Children.All(c => AllMinimized(c, minimized));

    /// <summary>この大きさで並べたときに、広げた区画が最小の大きさに足りない分の合計。</summary>
    static double Deficit(PaneNode node, double width, double height, ISet<NavigationState> minimized, double minWidth, double minHeight)
    {
        if (node.IsLeaf)
        {
            if (minimized.Contains(node.Pane!)) return 0;
            return Math.Max(0, minWidth - width) + Math.Max(0, minHeight - height);
        }
        bool horizontal = node.Orientation == SplitOrientation.Horizontal;
        var sizes = ChildSizes(node, horizontal ? width : height, minimized);
        double sum = 0;
        for (int i = 0; i < node.Children.Count; i++)
        {
            sum += Deficit(node.Children[i], horizontal ? sizes[i] : width, horizontal ? height : sizes[i], minimized, minWidth, minHeight);
        }
        return sum;
    }

    /// <summary>分割の子に配る大きさ (並べる向きの長さ)。縮めた子は帯の太さ、残りを比で分ける。</summary>
    static double[] ChildSizes(PaneNode node, double along, ISet<NavigationState> minimized)
    {
        int n = node.Children.Count;
        var sizes = new double[n];
        double avail = Math.Max(0, along - SplitterSize * (n - 1));
        if (AllMinimized(node, minimized))
        {
            for (int i = 0; i < n; i++) sizes[i] = avail / n;
            return sizes;
        }
        double weight = 0;
        for (int i = 0; i < n; i++)
        {
            if (AllMinimized(node.Children[i], minimized))
            {
                sizes[i] = StripSize;
                avail -= StripSize;
            }
            else
            {
                weight += node.Weights[i];
            }
        }
        avail = Math.Max(0, avail);
        for (int i = 0; i < n; i++)
        {
            if (!AllMinimized(node.Children[i], minimized)) sizes[i] = weight > 0 ? avail * node.Weights[i] / weight : 0;
        }
        return sizes;
    }

    /// <summary>並びの Grid に、比と縮めた帯の太さを当てる。</summary>
    void ApplySizes(PaneNode node, string key, ISet<NavigationState> minimized)
    {
        if (node.IsLeaf || !_splitGrids.TryGetValue(key, out var grid)) return;
        bool horizontal = node.Orientation == SplitOrientation.Horizontal;
        bool allMin = AllMinimized(node, minimized);
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            bool strip = !allMin && AllMinimized(child, minimized);
            var length = strip ? new GridLength(StripSize) : new GridLength(allMin ? 1 : node.Weights[i], GridUnitType.Star);
            SetDefinition(grid, horizontal, 2 * i, length);
            ApplySizes(child, $"{key}/{i}", minimized);
        }
        foreach (var splitter in grid.Children.OfType<PaneSplitter>())
        {
            int a = splitter.Index;
            splitter.Draggable = !allMin && a + 1 < node.Children.Count
                && !AllMinimized(node.Children[a], minimized) && !AllMinimized(node.Children[a + 1], minimized);
        }
    }

    // ---- 区画のバーのボタン ----

    void MinimizePane(PaneView pv)
    {
        pv.ManualMinimized = true;
        UpdatePaneSizes();
    }

    /// <summary>帯をクリック: 広げて選ぶ。幅が足りなければ、使ってから一番長い区画が代わりに縮む。</summary>
    void ExpandPane(PaneView pv)
    {
        pv.ManualMinimized = false;
        // 縮めたままの区画を選んでも、すぐ別の区画に移らないように、広げてから選ぶ
        pv.LastUsed = ++_paneClock;
        UpdatePaneSizes();
        ActivatePane(pv);
        pv.List.Focus(FocusState.Programmatic);
    }

    void ClosePane(PaneView pv) => _tabs.RemovePane(_tab, pv.Nav);

    /// <summary>区画をタブから外して、すぐ右の新しいタブにする。</summary>
    void DetachPaneToTab(PaneView pv) => _tabs.DetachPane(_tab, pv.Nav);

    /// <summary>バーのダブルクリック: 縮めていれば広げ、広げていれば大きさをそろえる。</summary>
    void EqualizeOrExpand(PaneView pv)
    {
        if (pv.Control.IsMinimized) ExpandPane(pv);
        else _tabs.EqualizePanes(_tab);
    }

    /// <summary>区画を足す (4 つまで)。path を省くと、新しいタブと同じ場所 (設定)。足した区画を選ぶ。</summary>
    async void AddPane(string? path = null)
    {
        if (!_tab.CanAddPane)
        {
            ShowError($"分割できるのは {TabState.MaxPanes} つまでです。");
            return;
        }
        _activateAddedPane = true;
        try
        {
            await _tabs.AddPaneAsync(_tab, NewLocation(path));
        }
        finally
        {
            _activateAddedPane = false;
        }
    }

    /// <summary>F6 / Shift+F6: 区画の間を移る。縮めている区画なら広げる。</summary>
    void SelectNeighborPane(int delta)
    {
        var panes = _tab.Panes;
        if (panes.Count <= 1) return;
        int index = panes.ToList().IndexOf(_pane.Nav);
        var pv = _paneViews[panes[((index + delta) % panes.Count + panes.Count) % panes.Count]];
        if (pv.Control.IsMinimized)
        {
            ExpandPane(pv);
            return;
        }
        ActivatePane(pv);
        pv.List.Focus(FocusState.Keyboard);
    }

    void TabSet_LayoutChanged(object? sender, TabState tab)
    {
        if (FindTabItem(tab) is TabViewItem item) UpdateTabItem(item, tab);
        if (tab != _tab)
        {
            DisposeStalePaneViews();
            return;
        }
        PaneView? added = null;
        foreach (var nav in tab.Panes)
        {
            if (_paneViews.ContainsKey(nav)) continue;
            var pv = EnsurePaneView(nav);
            added ??= pv;
        }
        bool hadFocus = HasFocusWithin(PanesHost);
        if (_activateAddedPane && added is not null)
        {
            _activateAddedPane = false;
            added.LastUsed = ++_paneClock;
            _pane = added;
            hadFocus = true;
        }
        ShowTab();
        DisposeStalePaneViews();
        if (hadFocus) _pane.List.Focus(FocusState.Programmatic);
    }

    /// <summary>区画のバーの見た目 (分割しているときだけ出す)。選んでいる区画は、下に色の線。</summary>
    void UpdatePaneBar(PaneView pv)
    {
        var c = pv.Control;
        bool split = _tab.IsSplit && _tab.Contains(pv.Nav);
        c.BarGrid.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        if (!split) return;
        var nav = pv.Nav;
        var (glyph, color) = PlaceIcon(nav);
        if (c.BarIconElement.Glyph != glyph) c.BarIconElement.Glyph = glyph;
        if ((c.BarIconElement.Foreground as SolidColorBrush)?.Color != color) c.BarIconElement.Foreground = new SolidColorBrush(color);
        if (c.BarTitleText.Text != nav.DisplayName) c.BarTitleText.Text = nav.DisplayName;
        if (!Equals(ToolTipService.GetToolTip(c.BarTitleText), nav.DisplayPath)) ToolTipService.SetToolTip(c.BarTitleText, nav.DisplayPath);
        bool active = pv == _pane;
        c.BarAccentLine.Opacity = active ? 1 : 0;
        c.BarTitleText.Opacity = active ? 1 : 0.75;
        c.SetStrip(glyph, color, nav.DisplayName);
    }

    /// <summary>区画のバーの右クリック: 並べ方と、区画の操作。</summary>
    void ShowPaneBarMenu(PaneView pv, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (!_tab.IsSplit) return;
        var menu = new MenuFlyout();
        var layout = new MenuFlyoutSubItem { Text = "並べ方", Icon = new FontIcon { Glyph = "" } };
        (LayoutPreset Preset, string Text)[] presets =
        [
            (LayoutPreset.Row, "横に並べる"),
            (LayoutPreset.Column, "縦に並べる"),
            (LayoutPreset.Grid, "格子 (2×2)"),
            (LayoutPreset.MainLeft, "左を大きく (1:3)"),
        ];
        foreach (var (preset, text) in presets)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => _tabs.ApplyPreset(_tab, preset);
            layout.Items.Add(item);
        }
        layout.Items.Add(new MenuFlyoutSeparator());
        var equal = new MenuFlyoutItem { Text = "大きさをそろえる" };
        equal.Click += (_, _) => _tabs.EqualizePanes(_tab);
        layout.Items.Add(equal);
        menu.Items.Add(layout);
        menu.Items.Add(new MenuFlyoutSeparator());
        if (pv.Control.IsMinimized) menu.Items.Add(MenuItem("広げる", "", () => ExpandPane(pv)));
        else menu.Items.Add(MenuItem("縮める", "", () => MinimizePane(pv)));
        menu.Items.Add(MenuItem("タブに戻す", "", () => DetachPaneToTab(pv)));
        menu.Items.Add(MenuItem("区画を閉じる", "", () => ClosePane(pv)));

        var target = (FrameworkElement)(pv.Control.IsMinimized ? pv.Control.StripButton : pv.Control.BarGrid);
        if (e.TryGetPosition(target, out var point)) menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(target);
    }

    // ---- 区画の境目のドラッグ (大きさの比) ----

    PaneSplitter? _splitDrag;
    double _splitStart;
    double[] _splitSizes = [];

    double SplitterPosition(PaneSplitter splitter, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_splitGrids.GetValueOrDefault(splitter.Key) ?? (UIElement)PanesHost).Position;
        return splitter.Horizontal ? point.X : point.Y;
    }

    void Splitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not PaneSplitter splitter || !splitter.Draggable) return;
        if (!e.GetCurrentPoint(splitter).Properties.IsLeftButtonPressed) return;
        if (NodeAt(_tab.Root, splitter.Key) is not { IsLeaf: false } node || !_splitGrids.TryGetValue(splitter.Key, out var grid)) return;
        _splitSizes = node.Children.Select((_, i) => splitter.Horizontal
            ? grid.ColumnDefinitions[2 * i].ActualWidth
            : grid.RowDefinitions[2 * i].ActualHeight).ToArray();
        _splitStart = SplitterPosition(splitter, e);
        _splitDrag = splitter;
        splitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    void Splitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_splitDrag is not { } splitter || !ReferenceEquals(sender, splitter)) return;
        if (!_splitGrids.TryGetValue(splitter.Key, out var grid)) return;
        int a = splitter.Index, b = a + 1;
        double total = _splitSizes[a] + _splitSizes[b];
        var s = SettingsStore.Current;
        double min = Math.Min(splitter.Horizontal ? s.MinPaneWidth : s.MinPaneHeight, total / 2);
        double first = Math.Clamp(_splitSizes[a] + SplitterPosition(splitter, e) - _splitStart, min, total - min);
        // 動かしている間は、このウィンドウだけ (離したら全ウィンドウへ)
        for (int i = 0; i < _splitSizes.Length; i++)
        {
            var length = (splitter.Horizontal ? grid.ColumnDefinitions[2 * i].Width : grid.RowDefinitions[2 * i].Height);
            if (!length.IsStar) continue;
            double px = i == a ? first : i == b ? total - first : _splitSizes[i];
            SetDefinition(grid, splitter.Horizontal, 2 * i, new GridLength(Math.Max(1, px), GridUnitType.Star));
        }
        e.Handled = true;
    }

    void Splitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        (sender as UIElement)?.ReleasePointerCaptures();
        CommitSplitterDrag();
        e.Handled = true;
    }

    void CommitSplitterDrag()
    {
        if (_splitDrag is not { } splitter) return;
        _splitDrag = null;
        if (NodeAt(_tab.Root, splitter.Key) is not { IsLeaf: false } node || !_splitGrids.TryGetValue(splitter.Key, out var grid)) return;
        // 広げている子の比だけを、今の大きさに合わせる (縮めた子の比はそのまま)
        var lengths = node.Children.Select((_, i) => splitter.Horizontal ? grid.ColumnDefinitions[2 * i].Width : grid.RowDefinitions[2 * i].Height).ToList();
        double oldSum = 0, newSum = 0;
        for (int i = 0; i < lengths.Count; i++)
        {
            if (!lengths[i].IsStar) continue;
            oldSum += node.Weights[i];
            newSum += lengths[i].Value;
        }
        if (newSum <= 0) return;
        var weights = node.Weights.Select((w, i) => lengths[i].IsStar ? lengths[i].Value / newSum * oldSum : w).ToList();
        _tabs.SetWeights(_tab, node, weights);
    }

    // ---- 区画のバーのドラッグ (別の区画の上下左右へ動かす) ----

    PaneView? _barDrag;
    Point _barDragStart;
    bool _barDragging;
    (PaneView Target, DropSide Side)? _barDrop;

    void Bar_PointerPressed(PaneView pv, PointerRoutedEventArgs e)
    {
        if (!_tab.IsSplit || FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null) return;
        if (!e.GetCurrentPoint(pv.Control.BarGrid).Properties.IsLeftButtonPressed) return;
        _barDrag = pv;
        _barDragStart = e.GetCurrentPoint(PanesHost).Position;
        _barDragging = false;
    }

    void Bar_PointerMoved(PaneView pv, PointerRoutedEventArgs e)
    {
        if (_barDrag != pv) return;
        var point = e.GetCurrentPoint(PanesHost);
        if (!point.Properties.IsLeftButtonPressed)
        {
            EndBarDrag();
            return;
        }
        var position = point.Position;
        if (!_barDragging)
        {
            if (Math.Abs(position.X - _barDragStart.X) < 8 && Math.Abs(position.Y - _barDragStart.Y) < 8) return;
            _barDragging = true;
            pv.Control.BarGrid.CapturePointer(e.Pointer);
            pv.Control.Opacity = 0.6;
        }
        e.Handled = true;
        _barDrop = null;
        PaneDropIndicator.Visibility = Visibility.Collapsed;
        foreach (var nav in _tab.Panes)
        {
            var target = _paneViews[nav];
            if (target == pv) continue;
            var c = target.Control;
            var bounds = c.TransformToVisual(PanesHost).TransformBounds(new Rect(0, 0, c.ActualWidth, c.ActualHeight));
            if (!bounds.Contains(position)) continue;
            // 一番近い辺の側へ落とす
            double left = (position.X - bounds.X) / bounds.Width, top = (position.Y - bounds.Y) / bounds.Height;
            var (side, _) = new[]
            {
                (DropSide.Left, left), (DropSide.Right, 1 - left), (DropSide.Top, top), (DropSide.Bottom, 1 - top),
            }.MinBy(x => x.Item2);
            var rect = side switch
            {
                DropSide.Left => new Rect(bounds.X, bounds.Y, bounds.Width / 2, bounds.Height),
                DropSide.Right => new Rect(bounds.X + bounds.Width / 2, bounds.Y, bounds.Width / 2, bounds.Height),
                DropSide.Top => new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height / 2),
                _ => new Rect(bounds.X, bounds.Y + bounds.Height / 2, bounds.Width, bounds.Height / 2),
            };
            _barDrop = (target, side);
            Canvas.SetLeft(PaneDropIndicator, rect.X + 4);
            Canvas.SetTop(PaneDropIndicator, rect.Y + 4);
            PaneDropIndicator.Width = Math.Max(0, rect.Width - 8);
            PaneDropIndicator.Height = Math.Max(0, rect.Height - 8);
            PaneDropIndicator.Visibility = Visibility.Visible;
            break;
        }
    }

    void Bar_PointerReleased(PaneView pv, PointerRoutedEventArgs e)
    {
        if (_barDrag != pv) return;
        var drop = _barDragging ? _barDrop : null;
        if (_barDragging) e.Handled = true;
        EndBarDrag();
        if (drop is { } d) _tabs.MovePane(_tab, pv.Nav, d.Target.Nav, d.Side);
    }

    void EndBarDrag()
    {
        if (_barDrag is { } pv)
        {
            pv.Control.Opacity = 1;
            if (_barDragging) pv.Control.BarGrid.ReleasePointerCaptures();
        }
        _barDrag = null;
        _barDragging = false;
        _barDrop = null;
        PaneDropIndicator.Visibility = Visibility.Collapsed;
    }

    // ---- 表示形式 ----

    /// <summary>区画の一覧に、開いているフォルダーの表示形式 (行の形・並べ方・見出し) を当てる。</summary>
    void ApplyPaneMode(PaneView pv)
    {
        var s = SettingsStore.Current;
        var mode = pv.Mode;
        pv.AppliedMode = mode;
        bool columns = mode == ViewMode.Columns;
        bool rows = mode == ViewMode.Details || columns;
        var list = pv.List;
        var panel = (ItemsPanelTemplate)Root.Resources[rows ? "DetailsPanel" : "IconsPanel"];
        if (!ReferenceEquals(list.ItemsPanel, panel))
        {
            list.ItemsSource = null; // 並べ方を変える間は空にする (このあと RenderList で入れ直す)
            pv.Items = null;
            list.ItemsPanel = panel;
        }
        var rowStyle = (Style)Root.Resources[s.Compact ? "FileItemCompactStyle" : "FileItemStyle"];
        list.ItemContainerStyle = rows ? rowStyle : (Style)Root.Resources["FileIconItemStyle"];
        list.ItemTemplate = (DataTemplate)Root.Resources[mode switch
        {
            ViewMode.SmallIcons => "SmallIconTemplate",
            ViewMode.MediumIcons => "MediumIconTemplate",
            ViewMode.LargeIcons => "LargeIconTemplate",
            ViewMode.ExtraLargeIcons => "ExtraLargeIconTemplate",
            ViewMode.Columns => "ColumnItemTemplate",
            _ => "DetailsTemplate",
        }];
        pv.Control.HeaderGrid.Visibility = mode == ViewMode.Details ? Visibility.Visible : Visibility.Collapsed;
        pv.Control.ChildItems.ItemContainerStyle = rowStyle;
        SetColumnViewVisible(pv, columns);
        ApplyColumns(pv);
    }

    void PaneControl_SizeChanged(PaneView pv)
    {
        if (pv.AppliedMode == ViewMode.Details && NeedsNarrowColumns(pv) != pv.NarrowColumns) ApplyColumns(pv);
        if (pv.AppliedMode == ViewMode.Columns) UpdateColumnWidths(pv);
    }
}

/// <summary>区画の境目。ドラッグで両側の大きさの比を変え、ダブルクリックでそろえる。</summary>
internal sealed partial class PaneSplitter : Grid
{
    public bool Horizontal { get; }
    /// <summary>分割の Grid のキー。</summary>
    public string Key { get; init; } = "";
    /// <summary>境目の左 (上) の子の番号。</summary>
    public int Index { get; init; }

    bool _draggable = true;
    public bool Draggable
    {
        get => _draggable;
        set
        {
            _draggable = value;
            ProtectedCursor = value
                ? InputSystemCursor.Create(Horizontal ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth)
                : null;
        }
    }

    /// <param name="horizontal">横に並べた区画の境目 (縦の線) なら true。</param>
    public PaneSplitter(bool horizontal, Style lineStyle)
    {
        Horizontal = horizontal;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (horizontal) Width = 6;
        else Height = 6;
        var line = new Rectangle { Style = lineStyle, IsHitTestVisible = false };
        if (horizontal)
        {
            line.Width = 1;
            line.HorizontalAlignment = HorizontalAlignment.Center;
        }
        else
        {
            line.Height = 1;
            line.VerticalAlignment = VerticalAlignment.Center;
        }
        Children.Add(line);
        Draggable = true;
    }
}
