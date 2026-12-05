using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Hexa;

// コマンド バー (Explorer の「新規作成 / 切り取り・コピー・貼り付け・名前の変更・共有・削除 / 並べ替え / 表示 / …」の段)。
// 中身の操作は右クリックメニューと同じもの (MainWindow.Menu.cs) を呼ぶ。
public sealed partial class MainWindow
{
    void InitializeCommandBar()
    {
        Commands.Opening += (_, _) => UpdateCommandBar();
        Clipboard.ContentChanged += Clipboard_ContentChanged;
        Closed += (_, _) => Clipboard.ContentChanged -= Clipboard_ContentChanged;
        Activated += (_, _) => UpdateCommandBar();
    }

    void Clipboard_ContentChanged(object? sender, object e) => DispatcherQueue.TryEnqueue(UpdateCommandBar);

    /// <summary>選択と開いている場所に合わせて、ボタンを押せる / 押せないにする。</summary>
    void UpdateCommandBar()
    {
        var selected = SelectedEntries();
        bool any = selected.Count > 0;
        bool files = any && selected.All(e => !e.IsDrive && !e.IsRecycled);
        NewCommand.IsEnabled = !_nav.IsVirtual;
        CutCommand.IsEnabled = files;
        CopyCommand.IsEnabled = files;
        PasteCommand.IsEnabled = !_nav.IsVirtual && FileOperations.ClipboardHasFiles();
        RenameCommand.IsEnabled = selected.Count > 0 && selected.All(x => !x.IsDrive && !x.IsRecycled);
        ShareCommand.IsEnabled = files && selected.All(e => !e.IsDirectory);
        DeleteCommand.IsEnabled = any && selected.All(e => !e.IsDrive);
        UndoCommand.IsEnabled = UndoService.NextDescription is not null;
        UndoCommand.Label = UndoService.NextDescription is { } undo ? $"元に戻す - {undo}" : "元に戻す";
    }

    void NewCommandMenu_Opening(object sender, object e)
    {
        NewCommandMenu.Items.Clear();
        foreach (var item in NewItems()) NewCommandMenu.Items.Add(item);
    }

    void CutCommand_Click(object sender, RoutedEventArgs e) => CutOrCopy(SelectedEntries(), cut: true);
    void CopyCommand_Click(object sender, RoutedEventArgs e) => CutOrCopy(SelectedEntries(), cut: false);

    void PasteCommand_Click(object sender, RoutedEventArgs e)
    {
        if (!_nav.IsVirtual) PasteInto(_nav.CurrentPath);
    }

    async void RenameCommand_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntries() is [{ IsDrive: false, IsRecycled: false } one]) await RenameAsync(one);
        else if (SelectedEntries() is { Count: > 1 } many && many.All(x => !x.IsDrive && !x.IsRecycled)) await BulkRenameAsync(many);

    }

    void ShareCommand_Click(object sender, RoutedEventArgs e)
    {
        var paths = SelectedEntries().Where(x => !x.IsDirectory).Select(x => x.FullPath).ToList();
        if (paths.Count > 0) Share(paths);
    }

    void DeleteCommand_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedEntries();
        if (targets.Count == 0) return;
        if (_nav.IsRecycleBin) DeleteRecycled(targets);
        else Delete(targets);
    }

    // ---- 並べ替え ----

    /// <summary>並べ替えに使える列 (開いている場所で変わる)。</summary>
    IEnumerable<SortColumn> SortableColumns()
    {
        yield return SortColumn.Name;
        if (_nav.IsRecycleBin)
        {
            yield return SortColumn.OriginalLocation;
            yield return SortColumn.Deleted;
        }
        if (_nav.IsSearch) yield return SortColumn.OriginalLocation;
        yield return SortColumn.Modified;
        yield return SortColumn.Type;
        yield return SortColumn.Size;
        yield return SortColumn.Created;
        if (SettingsStore.Current.ShowFolderSizes && !_nav.IsVirtual) yield return SortColumn.TotalSize;
        if (_nav.IsVirtual) yield break;
        // 詳細表示に出している列でも並べ替えられる
        foreach (var column in SettingsStore.Current.Columns)
        {
            if (column.Visible && column.Id is SortColumn.Attributes or SortColumn.Accessed or SortColumn.Extension
                or SortColumn.Dimensions or SortColumn.DateTaken or SortColumn.Duration)
            {
                yield return column.Id;
            }
        }
    }

    void SortCommandMenu_Opening(object sender, object e)
    {
        var menu = SortCommandMenu;
        var pv = _pane;
        menu.Items.Clear();
        foreach (var column in SortableColumns())
        {
            var item = new RadioMenuFlyoutItem { Text = ColumnLayout.Label(column, _nav.IsComputer, _nav.IsSearch), GroupName = "column", IsChecked = pv.Sort == column };
            item.Click += (_, _) => SetSort(pv, column, pv.Sort == column ? pv.SortDescending : DefaultDescending(column));
            menu.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var ascending = new RadioMenuFlyoutItem { Text = "昇順", GroupName = "order", IsChecked = !pv.SortDescending };
        ascending.Click += (_, _) => SetSort(pv, pv.Sort, false);
        var descending = new RadioMenuFlyoutItem { Text = "降順", GroupName = "order", IsChecked = pv.SortDescending };
        descending.Click += (_, _) => SetSort(pv, pv.Sort, true);
        menu.Items.Add(ascending);
        menu.Items.Add(descending);
        menu.Items.Add(new MenuFlyoutSeparator());
        var group = new MenuFlyoutSubItem { Text = "グループで表示", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in GroupItems()) group.Items.Add(item);
        menu.Items.Add(group);
    }

    /// <summary>大きさと日付は、大きい順・新しい順から (見出しのクリックと同じ)。</summary>
    static bool DefaultDescending(SortColumn column) =>
        column is SortColumn.Size or SortColumn.TotalSize or SortColumn.Modified or SortColumn.Created or SortColumn.Deleted
            or SortColumn.Accessed or SortColumn.Dimensions or SortColumn.DateTaken or SortColumn.Duration;

    // ---- 表示 ----

    void ViewCommandMenu_Opening(object sender, object e)
    {
        var menu = ViewCommandMenu;
        menu.Items.Clear();
        foreach (var item in ViewModeItems()) menu.Items.Add(item);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Toggle("コンパクト表示", "", SettingsStore.Current.Compact, v => s => s.Compact = v));

        var show = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "" } };
        var c = SettingsStore.Current;
        show.Items.Add(Toggle("ナビゲーション ウィンドウ", "", c.SidebarOpen, v => s => s.SidebarOpen = v, "Ctrl+B"));
        show.Items.Add(Toggle("ステータス バー", "", c.ShowStatusBar, v => s => s.ShowStatusBar = v));
        show.Items.Add(Toggle("フォルダーの合計サイズ", "", c.ShowFolderSizes, v => s => s.ShowFolderSizes = v));
        show.Items.Add(new MenuFlyoutSeparator());
        var hidden = new ToggleMenuFlyoutItem { Text = "隠しファイル", IsChecked = c.ShowHidden, KeyboardAcceleratorTextOverride = "Ctrl+H" };
        hidden.Click += (_, _) => SetShowHidden(hidden.IsChecked, null);
        show.Items.Add(hidden);
        var system = new ToggleMenuFlyoutItem { Text = "保護されたシステム ファイル", IsChecked = c.ShowSystem, IsEnabled = c.ShowHidden };
        system.Click += (_, _) => SetShowHidden(null, system.IsChecked);
        show.Items.Add(system);
        menu.Items.Add(show);
    }

    static ToggleMenuFlyoutItem Toggle(string text, string glyph, bool value, Func<bool, Action<AppSettings>> change, string? shortcut = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = value, Icon = new FontIcon { Glyph = glyph } };
        if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
        item.Click += (_, _) => SettingsStore.ChangeView(change(item.IsChecked));
        return item;
    }

    // ---- 「…」 ----

    void UndoCommand_Click(object sender, RoutedEventArgs e) => Undo();

    void SelectAllCommand_Click(object sender, RoutedEventArgs e) => FileList.SelectAll();

    void SelectNoneCommand_Click(object sender, RoutedEventArgs e) => FileList.SelectedItems.Clear();

    void InvertSelectionCommand_Click(object sender, RoutedEventArgs e)
    {
        var selected = FileList.SelectedItems.OfType<FileEntry>().ToHashSet();
        FileList.SelectedItems.Clear();
        foreach (var entry in _view)
        {
            if (!selected.Contains(entry)) FileList.SelectedItems.Add(entry);
        }
    }

    void PropertiesCommand_Click(object sender, RoutedEventArgs e) => ShowSelectedProperties();

    void SettingsMenu_Click(object sender, RoutedEventArgs e) => OpenSettings(SettingsPage.General);

    void OpenSettings(SettingsPage page) =>
        SettingsWindow.Open(page, Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest));
}
