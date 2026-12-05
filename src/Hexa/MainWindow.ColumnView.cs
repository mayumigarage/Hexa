using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.System;

namespace Hexa;

// カラム表示 (Finder の「カラム」)。左に上のフォルダーの列 (開いているフォルダーへの道を選んだ形)、
// 真ん中に開いているフォルダー、右に選んだフォルダーの中身 (ファイルならその情報) を出す。
// ← で上のフォルダーへ、→ で選んだフォルダーの中へ移る。
public sealed partial class MainWindow
{
    /// <summary>上のフォルダーの列 1 つの幅。</summary>
    const double AncestorColumnWidth = 220;
    /// <summary>上のフォルダーの列は、近いものからこの数まで。</summary>
    const int MaxAncestorColumns = 8;

    void SetColumnViewVisible(PaneView pv, bool visible)
    {
        var c = pv.Control;
        c.Ancestors.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        c.Child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) return;
        ClearAncestorColumns(pv);
        c.ChildItems.ItemsSource = null;
        c.ChildDetailsImage.Source = null;
        pv.ChildVersion++;
    }

    void ClearAncestorColumns(PaneView pv)
    {
        foreach (var list in AncestorLists(pv)) _listToPane.Remove(list);
        pv.Control.AncestorColumns.Children.Clear();
        pv.AncestorsPath = null;
    }

    static IEnumerable<ListView> AncestorLists(PaneView pv) =>
        pv.Control.AncestorColumns.Children.OfType<Border>().Select(b => b.Child).OfType<ListView>();

    /// <summary>カラム表示を、開いているフォルダーに合わせる。</summary>
    async void UpdateColumnView(PaneView pv, bool rebuildAncestors)
    {
        if (rebuildAncestors || pv.AncestorsPath is null || !NavigationState.SamePath(pv.AncestorsPath, pv.Nav.CurrentPath))
        {
            await BuildAncestorColumnsAsync(pv);
        }
        UpdateChildColumn(pv);
        UpdateColumnWidths(pv);
        ScrollAncestorsToEnd(pv);
    }

    /// <summary>上のフォルダーの列。各列で、開いているフォルダーへ向かう項目を選んでおく。</summary>
    async Task BuildAncestorColumnsAsync(PaneView pv)
    {
        string path = pv.Nav.CurrentPath;
        ClearAncestorColumns(pv);
        pv.AncestorsPath = path;
        var chain = AncestorChain(path);
        var lists = new List<(ListView List, string Folder, string Child)>();
        foreach (var (folder, child) in chain)
        {
            var list = new ListView
            {
                Width = AncestorColumnWidth,
                SelectionMode = ListViewSelectionMode.Single,
                IsItemClickEnabled = true,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ItemTemplate = (DataTemplate)Root.Resources["ColumnItemTemplate"],
                ItemContainerStyle = (Style)Root.Resources[SettingsStore.Current.Compact ? "FileItemCompactStyle" : "FileItemStyle"],
                Tag = folder,
            };
            list.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
            list.ItemClick += AncestorList_ItemClick;
            _listToPane[list] = pv;
            pv.Control.AncestorColumns.Children.Add(new Border { Style = (Style)Root.Resources["ColumnBorderStyle"], Child = list });
            lists.Add((list, folder, child));
        }

        foreach (var (list, folder, child) in lists)
        {
            var entries = await LoadColumnAsync(pv, folder);
            if (!ReferenceEquals(pv.AncestorsPath, path)) return; // 読んでいる間に別のフォルダーへ移った
            list.ItemsSource = entries;
            if (entries.FirstOrDefault(e => NavigationState.SamePath(e.FullPath, child)) is { } selected)
            {
                list.SelectedItem = selected;
                // 並べ終わってからでないと、選んだ項目まで動かない
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => list.ScrollIntoView(selected, ScrollIntoViewAlignment.Default));
            }
        }
        ScrollAncestorsToEnd(pv);
    }

    /// <summary>上のフォルダーと、その中で開いているフォルダーへ向かう項目の組 (遠い順)。ドライブの直下なら PC から。</summary>
    static List<(string Folder, string Child)> AncestorChain(string path)
    {
        var chain = new List<(string, string)>();
        if (path.Length == 0 || NavigationState.IsRecycleBinPath(path) || path.StartsWith(NavigationState.SearchPrefix, StringComparison.OrdinalIgnoreCase)) return chain;
        string current = path;
        while (chain.Count < MaxAncestorColumns)
        {
            var parent = Directory.GetParent(current)?.FullName;
            if (parent is null)
            {
                // ドライブの直下 (C:\) の上は PC。ネットワークの共有の上は出さない
                if (current.Length <= 3 && current.Contains(':')) chain.Add((NavigationState.ComputerPath, current));
                break;
            }
            chain.Add((parent, current));
            current = parent;
        }
        chain.Reverse();
        return chain;
    }

    /// <summary>カラム表示で出すフォルダーの中身 (区画ごとに覚えておく。F5 で読み直す)。</summary>
    async Task<IReadOnlyList<FileEntry>> LoadColumnAsync(PaneView pv, string folder)
    {
        if (folder.Length == 0) return _tabs.Drives;
        if (pv.ColumnCache.TryGetValue(folder, out var cached)) return cached;
        IReadOnlyList<FileEntry> entries;
        try
        {
            entries = await Task.Run(() => NavigationState.List(folder));
        }
        catch (Exception)
        {
            entries = []; // 入れないフォルダーは空にする
        }
        if (pv.ColumnCache.Count > 64) pv.ColumnCache.Clear();
        pv.ColumnCache[folder] = entries;
        return entries;
    }

    void ScrollAncestorsToEnd(PaneView pv)
    {
        var viewer = pv.Control.Ancestors;
        viewer.UpdateLayout();
        viewer.ChangeView(viewer.ScrollableWidth, null, null, disableAnimation: true);
    }

    /// <summary>上のフォルダーの列のクリック: フォルダーならそこを開き、ファイルなら、その場所を開いて選ぶ。</summary>
    async void AncestorList_ItemClick(object sender, ItemClickEventArgs e)
    {
        Use(sender);
        if (PaneFrom(sender) is not { } pv || e.ClickedItem is not FileEntry entry) return;
        if (entry.IsDirectory || entry.IsDrive)
        {
            await pv.Nav.NavigateAsync(entry.FullPath);
        }
        else if ((sender as FrameworkElement)?.Tag is string folder)
        {
            await pv.Nav.NavigateAndSelectAsync(folder, entry.FullPath);
        }
        pv.List.Focus(FocusState.Programmatic);
    }

    /// <summary>右の列: 選んだのが 1 つのフォルダーならその中身、ファイルならその情報。</summary>
    async void UpdateChildColumn(PaneView pv)
    {
        var c = pv.Control;
        int version = ++pv.ChildVersion;
        var selected = pv.List.SelectedItems.Count == 1 ? pv.List.SelectedItem as FileEntry : null;
        if (selected is null)
        {
            c.ChildItems.ItemsSource = null;
            c.ChildItems.Visibility = Visibility.Collapsed;
            c.ChildDetails.Visibility = Visibility.Collapsed;
            return;
        }
        if ((selected.IsDirectory || selected.IsDrive) && !selected.IsRecycled)
        {
            c.ChildDetails.Visibility = Visibility.Collapsed;
            c.ChildItems.Visibility = Visibility.Visible;
            c.ChildItems.Tag = selected.FullPath;
            // 少し待ってから読む (矢印キーで続けて動かしたときに、途中のフォルダーを読まないように)
            if (!pv.ColumnCache.ContainsKey(selected.FullPath)) await Task.Delay(120);
            if (version != pv.ChildVersion) return;
            var entries = await LoadColumnAsync(pv, selected.FullPath);
            if (version != pv.ChildVersion) return;
            c.ChildItems.ItemsSource = entries;
            return;
        }

        c.ChildItems.ItemsSource = null;
        c.ChildItems.Visibility = Visibility.Collapsed;
        c.ChildDetails.Visibility = Visibility.Visible;
        c.ChildDetailsIcon.Glyph = selected.Glyph;
        c.ChildDetailsIcon.Foreground = new SolidColorBrush(selected.IconColor);
        c.ChildDetailsIcon.Visibility = Visibility.Visible;
        c.ChildDetailsImage.Source = null;
        c.ChildDetailsName.Text = selected.Name;
        var lines = new List<string> { selected.TypeText };
        if (selected.SizeText.Length > 0) lines.Add(selected.SizeText);
        if (selected.ModifiedText.Length > 0) lines.Add($"更新日時 {selected.ModifiedText}");
        if (selected.IsRecycled && selected.OriginalLocation.Length > 0) lines.Add($"元の場所 {selected.OriginalLocation}");
        c.ChildDetailsText.Text = string.Join("\n", lines.Where(l => l.Length > 0));
        if (selected.IsRecycled || !SettingsStore.Current.ShowThumbnails) return;

        // 画像などは縮小画像を出す
        await Task.Delay(120);
        if (version != pv.ChildVersion) return;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(selected.FullPath);
            uint size = (uint)Math.Ceiling(200 * (Content.XamlRoot?.RasterizationScale ?? 1));
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, ThumbnailOptions.ResizeThumbnail);
            if (thumb is null || thumb.Type != ThumbnailType.Image || version != pv.ChildVersion) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumb);
            if (version != pv.ChildVersion) return;
            c.ChildDetailsImage.Source = bitmap;
            c.ChildDetailsIcon.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            // 読めないものはアイコンのまま
        }
    }

    /// <summary>右の列のクリック: 選んでいたフォルダーの中へ移って、クリックした項目を選ぶ。</summary>
    async void ChildList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (PaneFrom(sender) is not { } pv || e.ClickedItem is not FileEntry entry) return;
        ActivatePane(pv);
        if ((sender as FrameworkElement)?.Tag is not string folder) return;
        await pv.Nav.NavigateAndSelectAsync(folder, entry.FullPath);
        pv.List.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// 上のフォルダーの列は、真ん中と右の列の幅を残して、入らない分は左へスクロールして見る。
    /// 狭い区画では右の列を出さず、もっと狭ければ上のフォルダーの列も出さない (真ん中の列だけ)。
    /// </summary>
    void UpdateColumnWidths(PaneView pv)
    {
        var c = pv.Control;
        double width = c.ActualWidth;
        if (width <= 0 || pv.AppliedMode != ViewMode.Columns) return;
        bool showChild = width >= 560;
        c.Child.Visibility = showChild ? Visibility.Visible : Visibility.Collapsed;
        double max = width - (showChild ? c.Child.Width : 0) - 220;
        bool showAncestors = max >= 160;
        c.Ancestors.Visibility = showAncestors ? Visibility.Visible : Visibility.Collapsed;
        max = showAncestors ? max : 0;
        if (c.Ancestors.MaxWidth != max)
        {
            c.Ancestors.MaxWidth = max;
            ScrollAncestorsToEnd(pv);
        }
    }

    /// <summary>カラム表示の ← → (修飾キーなし)。→ は選んだフォルダーの中へ、← は上のフォルダーへ。</summary>
    bool TryColumnViewKey(KeyRoutedEventArgs e)
    {
        if (_pane.Mode != ViewMode.Columns || IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu) || IsDown(VirtualKey.Shift)) return false;
        var pv = _pane;
        if (e.Key == VirtualKey.Right)
        {
            if (pv.List.SelectedItems.Count != 1 || pv.List.SelectedItem is not FileEntry { IsRecycled: false } entry
                || !(entry.IsDirectory || entry.IsDrive)) return false;
            e.Handled = true;
            _ = EnterColumnFolderAsync(pv, entry.FullPath);
            return true;
        }
        if (e.Key == VirtualKey.Left && pv.Nav.CanGoUp)
        {
            e.Handled = true;
            _ = pv.Nav.GoUpAsync();
            return true;
        }
        return false;
    }

    async Task EnterColumnFolderAsync(PaneView pv, string folder)
    {
        if (!await pv.Nav.NavigateAsync(folder)) return;
        if (pv.View.Count > 0 && pv.List.SelectedItems.Count == 0) pv.List.SelectedIndex = 0;
        if (pv.List.SelectedItem is { } first) (pv.List.ContainerFromItem(first) as ListViewItem)?.Focus(FocusState.Keyboard);
        else pv.List.Focus(FocusState.Keyboard);
    }
}
