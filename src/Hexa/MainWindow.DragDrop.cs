using Hexa.Models;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Storage;

namespace Hexa;

// ドラッグ&ドロップ。Hexa の中、別モニターのウィンドウとの間、他のアプリ (Explorer など) との間で、
// ファイルをコピー・移動する。Hexa に落とされたときのコピー・移動は IFileOperation に任せる。
public sealed partial class MainWindow
{
    /// <summary>Hexa から出したドラッグに、元のパスを添えておく (同じプロセスの中なら、そのまま読める)。</summary>
    const string DragPathsKey = "Hexa.Paths";

    /// <summary>いま上にあるドラッグのパス。DragEnter で読み始め、DragOver・Drop で使う。</summary>
    Task<List<string>?>? _dragPaths;

    // ---- ドラッグを始める (一覧から) ----

    void FileList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        Use(sender);
        var entries = e.Items.OfType<FileEntry>().ToList();
        // 選んでいない項目から引っ張ったときは、範囲選択にする
        if (IsMarqueePending || entries.Count == 0 || entries.Count != e.Items.Count || entries.Any(x => x.IsDrive || x.IsRecycled))
        {
            e.Cancel = true;
            return;
        }
        ClosePreview();
        var paths = entries.Select(x => x.FullPath).ToList();
        e.Data.SetStorageItems(entries.Select(x => (IStorageItem)new PathStorageItem(x.FullPath, x.IsDirectory)).ToList(), false);
        e.Data.Properties[DragPathsKey] = string.Join('\n', paths);
        e.Data.Properties.Title = entries.Count == 1 ? entries[0].Name : $"{entries.Count} 個の項目";
        e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link;
        SetDragRows(entries, compact: true);
    }

    void FileList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        SetDragRows(args.Items.OfType<FileEntry>(), compact: false, sender);

    /// <summary>詳細表示で、ドラッグする行を縮める・戻す。アイコン表示はもともと小さいので何もしない。</summary>
    void SetDragRows(IEnumerable<FileEntry> entries, bool compact, ListViewBase? list = null)
    {
        list ??= FileList;
        foreach (var entry in entries)
        {
            if (list.ContainerFromItem(entry) is not ListViewItem { ContentTemplateRoot: Controls.DetailsRow row } container) continue;
            container.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            row.SetCompact(compact);
            container.UpdateLayout(); // ドラッグの絵が作られる前に反映する
        }
    }

    // ---- 一覧に落とす (フォルダーの行ならそのフォルダー、それ以外は開いているフォルダー) ----

    void Drop_DragEnter(object sender, DragEventArgs e) => _dragPaths = ReadDragPathsAsync(e.DataView);

    void Drop_DragLeave(object sender, DragEventArgs e) => _dragPaths = null;

    async void FileList_DragOver(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var target = FileListDropTarget(PaneFrom(sender) ?? _pane, e);
            var paths = await (_dragPaths ??= ReadDragPathsAsync(e.DataView));
            SetDropOperation(e, paths, target?.Path, target?.Name);
        }
        finally
        {
            deferral.Complete();
        }
    }

    async void FileList_Drop(object sender, DragEventArgs e)
    {
        var target = FileListDropTarget(PaneFrom(sender) ?? _pane, e);
        await DropAsync(e, target?.Path);
    }

    /// <summary>ポインターの下のフォルダー (行)。行がなければ開いているフォルダー。PC (ドライブ一覧) ではドライブの行だけ。</summary>
    static (string Path, string Name)? FileListDropTarget(PaneView pv, DragEventArgs e)
    {
        var nav = pv.Nav;
        if (nav.IsRecycleBin) return (NavigationState.RecycleBinPath, NavigationState.RecycleBinName);
        if (ItemUnderPointer<FileEntry>(e, pv.List) is { IsDirectory: true } entry) return (entry.FullPath, entry.Name);
        if (nav.IsComputer || nav.IsSearch) return null;
        return (nav.CurrentPath, nav.DisplayName);
    }

    // ---- 左側の一覧 (クイック アクセス・ピン留め・ドライブ) に落とす ----

    async void Sidebar_DragOver(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var paths = await (_dragPaths ??= ReadDragPathsAsync(e.DataView));
            if (sender is ListView list && ItemUnderPointer<SidebarItem>(e, list) is { } item)
            {
                SetDropOperation(e, paths, item.Path, item.Name);
            }
            else if (IsPinArea(sender) && paths is { Count: > 0 } && paths.All(Directory.Exists))
            {
                // ピン留めの何もない所へフォルダーを落とすと、ピン留めする
                e.AcceptedOperation = DataPackageOperation.Link;
                e.DragUIOverride.Caption = "ピン留め";
                e.DragUIOverride.IsCaptionVisible = true;
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    async void Sidebar_Drop(object sender, DragEventArgs e)
    {
        if (sender is ListView list && ItemUnderPointer<SidebarItem>(e, list) is { } item)
        {
            await DropAsync(e, item.Path);
            return;
        }
        var paths = await (_dragPaths ?? ReadDragPathsAsync(e.DataView));
        _dragPaths = null;
        if (IsPinArea(sender) && paths is { Count: > 0 } && paths.All(Directory.Exists))
        {
            e.AcceptedOperation = DataPackageOperation.Link;
            foreach (var path in paths) SettingsStore.SetPinned(path, true);
        }
    }

    /// <summary>ピン留めの見出し・一覧・「ここに追加できます」の文。</summary>
    bool IsPinArea(object sender) => sender == PinnedList || sender == PinnedHeader || sender == PinnedEmptyText;

    // ---- 共通 ----

    /// <summary>
    /// Explorer と同じ決まりで、コピーか移動かを決める。Ctrl ならコピー、Shift なら移動、
    /// どちらでもなければ同じドライブの中は移動、別のドライブへはコピー。
    /// </summary>
    static DataPackageOperation ChooseOperation(DragEventArgs e, List<string>? paths, string? target)
    {
        if (paths is not { Count: > 0 } || string.IsNullOrEmpty(target)) return DataPackageOperation.None;
        // ごみ箱へ落とすと、ごみ箱へ移す (削除)。ドライブそのものは消せない。
        if (NavigationState.IsRecycleBinPath(target))
        {
            return paths.All(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) is not null)
                && e.AllowedOperations.HasFlag(DataPackageOperation.Move)
                ? DataPackageOperation.Move
                : DataPackageOperation.None;
        }
        // 自分自身や、自分の中のフォルダーへは落とせない
        if (paths.Any(p => NavigationState.SamePath(Path.TrimEndingDirectorySeparator(p), Path.TrimEndingDirectorySeparator(target))
                           || PathUtil.IsUnder(target, p)))
        {
            return DataPackageOperation.None;
        }

        bool ctrl = e.Modifiers.HasFlag(DragDropModifiers.Control);
        bool shift = e.Modifiers.HasFlag(DragDropModifiers.Shift);
        bool alt = e.Modifiers.HasFlag(DragDropModifiers.Alt);
        // Alt か Ctrl+Shift なら、ショートカットを作る (Explorer と同じ)
        if ((alt || (ctrl && shift)) && e.AllowedOperations.HasFlag(DataPackageOperation.Link)) return DataPackageOperation.Link;
        DataPackageOperation op = ctrl && !shift ? DataPackageOperation.Copy
            : shift && !ctrl ? DataPackageOperation.Move
            : SameDrive(paths[0], target) ? DataPackageOperation.Move : DataPackageOperation.Copy;
        var allowed = e.AllowedOperations;
        if (!allowed.HasFlag(op))
        {
            op = allowed.HasFlag(DataPackageOperation.Copy) ? DataPackageOperation.Copy
                : allowed.HasFlag(DataPackageOperation.Move) ? DataPackageOperation.Move
                : DataPackageOperation.None;
        }
        // 同じフォルダーへの移動は何もしない
        if (op == DataPackageOperation.Move
            && paths.All(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) is { } dir && NavigationState.SamePath(dir, Path.TrimEndingDirectorySeparator(target))))
        {
            return DataPackageOperation.None;
        }
        return op;
    }

    static void SetDropOperation(DragEventArgs e, List<string>? paths, string? target, string? targetName)
    {
        var op = ChooseOperation(e, paths, target);
        e.AcceptedOperation = op;
        if (op == DataPackageOperation.None) return;
        e.DragUIOverride.Caption = NavigationState.IsRecycleBinPath(target ?? "") ? "ごみ箱へ移動" : op switch
        {
            DataPackageOperation.Move => $"移動先: {targetName}",
            DataPackageOperation.Link => $"ショートカットの作成先: {targetName}",
            _ => $"コピー先: {targetName}",
        };
        e.DragUIOverride.IsCaptionVisible = true;
    }

    async Task DropAsync(DragEventArgs e, string? target)
    {
        List<string>? paths;
        DataPackageOperation op;
        var deferral = e.GetDeferral();
        try
        {
            paths = await (_dragPaths ?? ReadDragPathsAsync(e.DataView));
            op = ChooseOperation(e, paths, target);
            e.AcceptedOperation = op;
        }
        finally
        {
            _dragPaths = null;
            deferral.Complete();
        }
        if (op == DataPackageOperation.None || paths is null || target is null) return;

        // ドラッグ元を待たせないよう、受け取りを済ませてからコピー・移動する
        if (op == DataPackageOperation.Link)
        {
            CreateShortcuts(paths, target);
            return;
        }
        if (NavigationState.IsRecycleBinPath(target))
        {
            ShowError(await FileOperations.RecycleAsync(Hwnd, paths));
            NotifyFoldersChanged(paths.Select(Path.GetDirectoryName));
            return;
        }
        bool copy = op == DataPackageOperation.Copy;
        string? error = await FileOperations.TransferAsync(Hwnd, paths, target, copy);
        ShowError(error);
        NotifyFoldersChanged(copy ? [target] : paths.Select(Path.GetDirectoryName).Append(target).ToList());
    }

    static async Task<List<string>?> ReadDragPathsAsync(DataPackageView data)
    {
        try
        {
            if (data.Properties.TryGetValue(DragPathsKey, out var value) && value is string joined && joined.Length > 0)
            {
                return joined.Split('\n').ToList();
            }
            if (!data.Contains(StandardDataFormats.StorageItems)) return null;
            var items = await data.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            return paths.Count > 0 ? paths : null;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return null;
        }
    }

    static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>ドラッグ中のポインターの下にある、一覧の行のデータ。</summary>
    static T? ItemUnderPointer<T>(DragEventArgs e, ListViewBase list) where T : class
    {
        var point = e.GetPosition(null);
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(point, list))
        {
            if (element is ListViewItem container) return list.ItemFromContainer(container) as T;
        }
        return null;
    }
}
