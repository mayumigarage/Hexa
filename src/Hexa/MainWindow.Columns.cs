using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Hexa;

// 一覧の見出し (詳細表示の列)。クリックで並べ替え、境目のドラッグで幅、見出しのドラッグで並び、
// 右クリックで出す列を選ぶ (「列の編集…」で並び・幅もまとめて)。列の設定は全ウィンドウ共通、並べ替えの基準は区画ごと。
public sealed partial class MainWindow
{
    /// <summary>区画が狭いときは、名前とサイズの列だけにする。</summary>
    static bool NeedsNarrowColumns(PaneView pv) => pv.Control.ActualWidth is > 0 and < 600;

    /// <summary>区画の幅と開いている場所 (ごみ箱・PC) に合わせて、見出しの列を決める。</summary>
    void ApplyColumns(PaneView pv)
    {
        var s = SettingsStore.Current;
        bool narrow = pv.NarrowColumns = NeedsNarrowColumns(pv);
        pv.List.Tag = pv.Columns;
        pv.ColumnsForRecycleBin = pv.Nav.IsRecycleBin;
        pv.ColumnsForComputer = pv.Nav.IsComputer;
        pv.ColumnsForSearch = pv.Nav.IsSearch;
        pv.ColumnsForShell = pv.Nav.IsShell;
        pv.Columns.Set(pv.ColumnsForRecycleBin ? ColumnLayout.ForRecycleBin(narrow)
            : pv.ColumnsForComputer ? ColumnLayout.ForComputer(narrow)
            : pv.ColumnsForSearch ? ColumnLayout.ForSearch(narrow)
            : ColumnLayout.FromSettings(s, narrow, folderSizes: !pv.Nav.IsShell));
        if ((!s.ShowFolderSizes || pv.Nav.IsShell) && pv.Sort == SortColumn.TotalSize && !pv.ColumnsForComputer)

        {
            pv.Sort = SortColumn.Name;
            pv.SortDescending = false;
        }
        BuildHeader(pv);
    }

    // ---- 見出し ----

    void BuildHeader(PaneView pv)
    {
        var header = pv.Control.HeaderGrid;
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        var columns = pv.Columns.Columns;
        // ごみ箱と PC の列は決まった組なので、幅・並びは変えない
        bool editable = !pv.NarrowColumns && !pv.ColumnsForRecycleBin && !pv.ColumnsForComputer && !pv.ColumnsForSearch;
        for (int i = 0; i < columns.Count; i++)
        {
            var spec = columns[i];
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = ToGridLength(spec) });

            var button = new Button
            {
                Style = (Style)Root.Resources["ColumnHeaderButtonStyle"],
                Tag = spec.Id,
                HorizontalContentAlignment = ColumnLayout.IsRightAligned(spec.Id) ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            // 名前の見出しは、行のアイコンの分だけ右へ寄せて文字をそろえる
            if (spec.Id == SortColumn.Name) button.Margin = new Thickness(24, 0, 0, 0);
            button.Click += (sender, _) => SortHeader_Click(pv, sender);
            if (editable)
            {
                button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((sender, e) => Header_PointerPressed(pv, sender, e)), true);
                button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Header_PointerMoved), true);
                button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Header_PointerReleased), true);
                button.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => EndHeaderDrag(null)), true);
            }
            Grid.SetColumn(button, i);
            header.Children.Add(button);

            // 列の右の境目。名前の列 (残りの幅いっぱい) の境目は、右隣の列の幅を変える。
            int target = spec.IsStar ? i + 1 : i;
            if (editable && target < columns.Count && !columns[target].IsStar)
            {
                var grip = new ColumnGrip { Tag = columns[target].Id, Sign = spec.IsStar ? -1 : 1 };
                Grid.SetColumn(grip, i);
                header.Children.Add(grip);
                grip.PointerPressed += (sender, e) => Grip_PointerPressed(pv, sender, e);
                grip.PointerMoved += Grip_PointerMoved;
                grip.PointerReleased += Grip_PointerReleased;
                grip.PointerCaptureLost += (_, _) => CommitColumnWidth();
            }
        }
        UpdateSortHeaders(pv);
    }

    static GridLength ToGridLength(ColumnSpec spec) =>
        spec.IsStar ? new GridLength(1, GridUnitType.Star) : new GridLength(spec.Width);

    static void UpdateSortHeaders(PaneView pv)
    {
        foreach (var button in pv.Control.HeaderGrid.Children.OfType<Button>())
        {
            if (button.Tag is not SortColumn id) continue;
            string text = ColumnLayout.Label(id, pv.ColumnsForComputer, pv.ColumnsForSearch);
            button.Content = pv.Sort == id ? $"{text} {(pv.SortDescending ? "▼" : "▲")}" : text;
        }
    }

    void SortHeader_Click(PaneView pv, object sender)
    {
        ActivatePane(pv);
        // 見出しをドラッグして並びを変えたときは、並べ替えにしない
        if (_headerDragged)
        {
            _headerDragged = false;
            return;
        }
        if ((sender as FrameworkElement)?.Tag is not SortColumn column) return;
        SetSort(pv, column, pv.Sort == column ? !pv.SortDescending : DefaultDescending(column));
    }

    void SetSort(PaneView pv, SortColumn column, bool descending)
    {
        pv.Sort = column;
        pv.SortDescending = descending;
        UpdateSortHeaders(pv);
        RenderList(pv, null, keepSelection: true);
    }

    /// <summary>見出しの右クリック: 出す列を選ぶ。</summary>
    void HeaderGrid_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (PaneFrom(sender) is not { } pv) return;
        ActivatePane(pv);
        if (pv.ColumnsForRecycleBin || pv.ColumnsForComputer || pv.ColumnsForSearch) return;
        var s = SettingsStore.Current;
        var menu = new MenuFlyout();
        foreach (var column in s.Columns)
        {
            bool visible = column.Id == SortColumn.TotalSize ? s.ShowFolderSizes : column.Visible;
            var item = new ToggleMenuFlyoutItem
            {
                Text = ColumnLayout.Label(column.Id),
                IsChecked = visible,
                IsEnabled = column.Id != SortColumn.Name,
            };
            var id = column.Id;
            item.Click += (_, _) => SettingsStore.ChangeView(settings =>
            {
                if (id == SortColumn.TotalSize) settings.ShowFolderSizes = !visible;
                else if (settings.Columns.FirstOrDefault(c => c.Id == id) is { } c) c.Visible = !visible;
            });
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var edit = new MenuFlyoutItem { Text = "列の編集…", Icon = new FontIcon { Glyph = "\uE70F" } };
        edit.Click += async (_, _) => await ShowColumnEditorAsync(Root.XamlRoot, Root.ActualTheme);
        menu.Items.Add(edit);
        var reset = new MenuFlyoutItem { Text = "列の並びと幅を元に戻す" };
        reset.Click += (_, _) => SettingsStore.ChangeView(settings =>
        {
            settings.Columns = ColumnSetting.Defaults();
        });
        menu.Items.Add(reset);
        if (pv.NarrowColumns)
        {
            menu.Items.Add(new MenuFlyoutItem
            {
                Text = "幅が狭いので、名前とサイズだけを出しています",
                IsEnabled = false,
            });
        }

        var header = pv.Control.HeaderGrid;
        if (e.TryGetPosition(header, out var point)) menu.ShowAt(header, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(header);
    }

    /// <summary>
    /// 「列の編集」(Explorer の「詳細の選択」): 出す列・並び・幅をまとめて変える。設定画面からも開く。
    /// </summary>
    internal static async Task ShowColumnEditorAsync(XamlRoot root, ElementTheme theme)
    {
        var s = SettingsStore.Current;
        var rows = s.Columns.Where(c => ColumnSetting.IsChoosable(c.Id)).Select(c => new ColumnSetting
        {
            Id = c.Id,
            Width = c.Width,
            Visible = c.Id == SortColumn.TotalSize ? s.ShowFolderSizes : c.Visible,
        }).ToList();

        var panel = new StackPanel { Spacing = 2 };
        void Rebuild()
        {
            panel.Children.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                int index = i;
                string label = ColumnLayout.Label(row.Id);
                bool isName = row.Id == SortColumn.Name;
                var grid = new Grid { ColumnSpacing = 6 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var check = new CheckBox { Content = label, IsChecked = row.Visible, IsEnabled = !isName, MinWidth = 0 };
                check.Checked += (_, _) => row.Visible = true;
                check.Unchecked += (_, _) => row.Visible = false;
                grid.Children.Add(check);

                var width = new NumberBox
                {
                    Value = isName ? double.NaN : row.Width,
                    PlaceholderText = isName ? "残りの幅" : "",
                    Minimum = 40,
                    Maximum = 800,
                    SmallChange = 10,
                    LargeChange = 50,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                    Width = 110,
                    IsEnabled = !isName,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(width, $"{label}の幅");
                width.ValueChanged += (_, args) =>
                {
                    if (!double.IsNaN(args.NewValue)) row.Width = Math.Clamp(Math.Round(args.NewValue), 40, 800);
                };
                Grid.SetColumn(width, 1);
                grid.Children.Add(width);

                var up = new Button { Content = new FontIcon { Glyph = "\uE70E", FontSize = 12 }, IsEnabled = index > 0 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(up, $"{label}を上へ");
                ToolTipService.SetToolTip(up, "上へ (左へ)");
                up.Click += (_, _) =>
                {
                    (rows[index - 1], rows[index]) = (rows[index], rows[index - 1]);
                    Rebuild();
                };
                Grid.SetColumn(up, 2);
                grid.Children.Add(up);

                var down = new Button { Content = new FontIcon { Glyph = "\uE70D", FontSize = 12 }, IsEnabled = index < rows.Count - 1 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(down, $"{label}を下へ");
                ToolTipService.SetToolTip(down, "下へ (右へ)");
                down.Click += (_, _) =>
                {
                    (rows[index + 1], rows[index]) = (rows[index], rows[index + 1]);
                    Rebuild();
                };
                Grid.SetColumn(down, 3);
                grid.Children.Add(down);
                panel.Children.Add(grid);
            }
        }
        Rebuild();

        var resetButton = new HyperlinkButton { Content = "元に戻す", Padding = new Thickness(0) };
        resetButton.Click += (_, _) =>
        {
            rows = ColumnSetting.Defaults();
            Rebuild();
        };
        var content = new StackPanel
        {
            Spacing = 10,
            MinWidth = 380,
            Children =
            {
                new TextBlock
                {
                    Text = "詳細表示に出す列を選び、並び (上が左) と幅を決めます。全ウィンドウ・全フォルダーで共通です。",
                    TextWrapping = TextWrapping.Wrap,
                },
                new ScrollViewer { Content = panel, MaxHeight = 420, Padding = new Thickness(0, 0, 14, 0) },
                resetButton,
            },
        };
        var dialog = new ContentDialog
        {
            Title = "列の編集",
            Content = content,
            PrimaryButtonText = "OK",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = theme,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        SettingsStore.ChangeView(settings =>
        {
            var old = settings.Columns;
            settings.Columns = rows.Select(r => new ColumnSetting
            {
                Id = r.Id,
                Width = r.Width,
                // 合計サイズの列は「フォルダーの合計サイズ」の設定に従う (列の Visible は使わない)
                Visible = r.Id == SortColumn.TotalSize ? old.FirstOrDefault(c => c.Id == r.Id)?.Visible ?? true : r.Visible,
            }).ToList();
            settings.ShowFolderSizes = rows.First(r => r.Id == SortColumn.TotalSize).Visible;
        });
    }

    // ---- 列の幅 (境目のドラッグ) ----

    ColumnGrip? _resizing;
    PaneView? _resizingPane;
    double _resizeStartX;
    double _resizeStartWidth;

    void Grip_PointerPressed(PaneView pv, object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ColumnGrip grip || grip.Tag is not SortColumn id) return;
        if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        ActivatePane(pv);
        _resizing = grip;
        _resizingPane = pv;
        _resizeStartX = e.GetCurrentPoint(pv.Control.HeaderGrid).Position.X;
        _resizeStartWidth = pv.Columns.Columns.FirstOrDefault(c => c.Id == id).Width;
        grip.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    void Grip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_resizing is not { Tag: SortColumn id } grip || !ReferenceEquals(sender, grip) || _resizingPane is not { } pv) return;
        var header = pv.Control.HeaderGrid;
        double delta = (e.GetCurrentPoint(header).Position.X - _resizeStartX) * grip.Sign;
        double width = Math.Clamp(Math.Round(_resizeStartWidth + delta), 40, 800);
        // 動かしている間は、この区画の見出しと行だけを変える (離したら保存して全ウィンドウへ)
        pv.Columns.SetWidth(id, width);
        int index = pv.Columns.Columns.ToList().FindIndex(c => c.Id == id);
        if (index >= 0 && index < header.ColumnDefinitions.Count) header.ColumnDefinitions[index].Width = new GridLength(width);
        e.Handled = true;
    }

    void Grip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        (sender as UIElement)?.ReleasePointerCaptures();
        CommitColumnWidth();
        e.Handled = true;
    }

    void CommitColumnWidth()
    {
        if (_resizing is not { Tag: SortColumn id } || _resizingPane is not { } pv) return;
        _resizing = null;
        _resizingPane = null;
        double width = pv.Columns.Columns.FirstOrDefault(c => c.Id == id).Width;
        if (width <= 0) return;
        SettingsStore.ChangeView(s =>
        {
            if (s.Columns.FirstOrDefault(c => c.Id == id) is { } column) column.Width = width;
        });
    }

    // ---- 列の並び (見出しのドラッグ) ----

    Button? _headerDrag;
    PaneView? _headerDragPane;
    double _headerDragStartX;
    bool _headerDragging;
    bool _headerDragged;

    void Header_PointerPressed(PaneView pv, object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Button button || !e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        _headerDrag = button;
        _headerDragPane = pv;
        _headerDragStartX = e.GetCurrentPoint(pv.Control.HeaderGrid).Position.X;
        _headerDragging = false;
        _headerDragged = false;
    }

    void Header_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_headerDrag is not { } button || !ReferenceEquals(sender, button) || _headerDragPane is not { } pv) return;
        if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed)
        {
            EndHeaderDrag(null);
            return;
        }
        double dx = e.GetCurrentPoint(pv.Control.HeaderGrid).Position.X - _headerDragStartX;
        if (!_headerDragging)
        {
            if (Math.Abs(dx) < 8) return;
            _headerDragging = true;
            button.CapturePointer(e.Pointer);
            button.Opacity = 0.7;
            Canvas.SetZIndex(button, 1);
        }
        button.RenderTransform = new TranslateTransform { X = dx };
    }

    void Header_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_headerDrag is not { } button || !ReferenceEquals(sender, button) || _headerDragPane is not { } pv) return;
        EndHeaderDrag(_headerDragging ? e.GetCurrentPoint(pv.Control.HeaderGrid).Position.X - _headerDragStartX : null);
    }

    /// <summary>見出しのドラッグを終える。dx があれば、その位置へ列を動かす。</summary>
    void EndHeaderDrag(double? dx)
    {
        if (_headerDrag is not { Tag: SortColumn id } button || _headerDragPane is not { } pv) return;
        _headerDrag = null;
        _headerDragPane = null;
        var header = pv.Control.HeaderGrid;
        bool dragged = _headerDragging;
        _headerDragging = false;
        button.RenderTransform = null;
        button.Opacity = 1;
        Canvas.SetZIndex(button, 0);
        button.ReleasePointerCaptures();
        if (!dragged || dx is not double offset) return;
        _headerDragged = true;

        // 動かした見出しの中心が、どの列の上に来たか
        var cells = header.Children.OfType<Button>()
            .Select(b => (Id: (SortColumn)b.Tag, Center: b.TransformToVisual(header).TransformPoint(new Windows.Foundation.Point(b.ActualWidth / 2, 0)).X))
            .ToList();
        double center = cells.First(c => c.Id == id).Center + offset;
        var visible = pv.Columns.Columns.Select(c => c.Id).ToList();
        int to = cells.Count(c => c.Id != id && c.Center < center);
        if (visible.IndexOf(id) == to) return;
        visible.Remove(id);
        visible.Insert(to, id);

        SettingsStore.ChangeView(s =>
        {
            // 出している列だけを並べ替え、隠している列はそのままの位置に残す
            var slots = s.Columns.Select((c, i) => (c, i)).Where(x => visible.Contains(x.c.Id)).Select(x => x.i).ToList();
            var moved = visible.Select(v => s.Columns.First(c => c.Id == v)).ToList();
            for (int i = 0; i < slots.Count; i++) s.Columns[slots[i]] = moved[i];
        });
    }
}

/// <summary>列の境目のつまみ (左右の矢印のカーソルを出す)。</summary>
internal sealed partial class ColumnGrip : Grid
{
    /// <summary>右へ動かしたときに幅が増えるなら 1、減るなら -1。</summary>
    public int Sign { get; init; } = 1;

    public ColumnGrip()
    {
        Width = 12;
        Margin = new Thickness(0, 0, -12, 0);
        HorizontalAlignment = HorizontalAlignment.Right;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
