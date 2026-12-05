using Hexa.Models;
using Hexa.Native;
using Hexa.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Hexa;

// 右クリックメニューと、ファイルを変える操作・ツール (解凍・圧縮・変換)。
// メニューは Hexa 独自の項目だけ (Explorer のシェルメニューは出さない)。
public sealed partial class MainWindow
{
    void FileList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        Use(sender);

        // 右クリックした行が選択に入っていなければ、その行だけを選び直す (Explorer と同じ)
        var container = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (container is not null && FileList.ItemFromContainer(container) is FileEntry clicked
            && !FileList.SelectedItems.Contains(clicked))
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItem = clicked;
        }
        else if (container is null && !e.TryGetPosition(FileList, out _))
        {
            // キーボード (Shift+F10 / アプリケーション キー) で、選択を対象にする
            container = FileList.ContainerFromItem(FileList.SelectedItem) as ListViewItem;
        }
        else if (container is null)
        {
            // 何もない所の右クリックは、開いているフォルダーを対象にする
            FileList.SelectedItems.Clear();
        }

        var targets = SelectedEntries();
        var menu = targets.Count > 0 ? BuildEntryMenu(targets) : BuildFolderMenu();
        if (menu is null) return;

        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(FileList, out var point))
        {
            options.Position = point;
            menu.ShowAt(FileList, options);
        }
        else if (container is not null)
        {
            // キーボードから開いたときは、行の名前のあたりから下へ出す (既定では行の上に出て、遠くに見える)
            options.Position = new Windows.Foundation.Point(32, container.ActualHeight * 0.75);
            menu.ShowAt(container, options);
        }
        else
        {
            menu.ShowAt(FileList, options);
        }
    }

    /// <summary>項目の右クリック。sidebar はサイドバーから開いたとき (プレビューを出さない)。</summary>
    MenuFlyout BuildEntryMenu(List<FileEntry> targets, bool sidebar = false)
    {
        if (targets.Any(t => t.IsRecycled)) return BuildRecycledMenu(targets);
        var menu = new MenuFlyout();
        var paths = targets.Select(t => t.FullPath).ToList();
        bool anyDrive = targets.Any(t => t.IsDrive);
        bool allFiles = targets.All(t => !t.IsDirectory);

        menu.Items.Add(MenuItem("開く", "", () => OpenEntries(targets)));
        if (targets is [{ IsDirectory: true } folder])
        {
            menu.Items.Add(MenuItem("新しいタブで開く", "", () => NewTab(folder.FullPath)));
            if (_tab.CanAddPane) menu.Items.Add(MenuItem("分割して開く", "", () => AddPane(folder.FullPath), "Alt+ダブルクリック"));
        }
        if (targets is [{ IsDirectory: false } file])
        {
            menu.Items.Add(MenuItem("プログラムから開く", "", () => ShowError(ShellLauncher.OpenWith(Hwnd, file.FullPath))));
            // ZIP は展開せずに、Windows の「圧縮フォルダー」として中を見る
            if (!file.IsShellItem && !file.IsRecycled && Path.GetExtension(file.FullPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                menu.Items.Add(MenuItem("フォルダーとして開く", "", async () => await _nav.NavigateAsync(ShellFolders.Location(file.FullPath))));
            }
        }

        if (targets is [{ IsDirectory: false } runnable] && ShellLauncher.IsRunnable(runnable.FullPath))
        {
            menu.Items.Add(MenuItem("管理者として実行", "\uE7EF", () => ShowError(ShellLauncher.RunAsAdmin(runnable.FullPath))));
        }
        if (targets.Count == 1 && !sidebar)
        {
            menu.Items.Add(MenuItem("プレビュー", "", () => OpenPreview(targets[0]), "Space"));
        }
        if (targets is [var found] && _nav.IsSearch && !sidebar)
        {
            menu.Items.Add(MenuItem("ファイルの場所を開く", "", () => OpenFileLocation(found)));
        }

        if (!anyDrive)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("切り取り", "", () => CutOrCopy(targets, cut: true), "Ctrl+X"));
            menu.Items.Add(MenuItem("コピー", "", () => CutOrCopy(targets, cut: false), "Ctrl+C"));
        }
        if (targets is [{ IsDirectory: true } pasteFolder] && FileOperations.ClipboardHasFiles())
        {
            if (anyDrive) menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("このフォルダーに貼り付け", "", () => PasteInto(pasteFolder.FullPath)));
        }

        // ツール (解凍・圧縮・変換)
        var tools = new List<MenuFlyoutItemBase>();
        if (allFiles && targets.All(t => ArchiveService.IsArchive(t.FullPath)))
        {
            tools.Add(MenuItem("すべて展開", "", () => Extract(targets)));
        }
        if (!anyDrive)
        {
            var compress = new MenuFlyoutSubItem { Text = "圧縮先", Icon = new FontIcon { Glyph = "" } };
            compress.Items.Add(MenuItem("ZIP ファイル", "", () => Compress(paths)));
            tools.Add(compress);
        }
        if (ConvertTargets(targets) is { Count: > 0 } convertTargets)
        {
            var convert = new MenuFlyoutSubItem { Text = "変換", Icon = new FontIcon { Glyph = "" } };
            foreach (var target in convertTargets)
            {
                convert.Items.Add(MenuItem(target.Label, "", () => Convert(targets, target)));
            }
            tools.Add(convert);
        }
        if (tools.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var tool in tools) menu.Items.Add(tool);
        }

        if (targets is [{ IsDrive: true } drive]) AddDriveItems(menu, drive.FullPath);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CopyPathItem(() => paths));
        if (!anyDrive) menu.Items.Add(CopyNameItem(() => targets.Select(t => t.Name)));
        if (targets.All(t => t.IsDirectory)) menu.Items.Add(PinItem(paths));

        if (!anyDrive)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(SendToMenu(paths));
            menu.Items.Add(MenuItem("ショートカットの作成", "\uE71B", () => CreateShortcuts(paths, Path.GetDirectoryName(paths[0])!)));
            if (targets is [var single]) menu.Items.Add(MenuItem("名前の変更", "", () => _ = RenameAsync(single), "F2"));
            else menu.Items.Add(MenuItem("名前の一括変更…", "\uE8AC", () => _ = BulkRenameAsync(targets), "F2"));

            menu.Items.Add(MenuItem("削除", "", () => Delete(targets), "Delete"));
            menu.Items.Add(MenuItem("完全に削除", "", () => Delete(targets, permanently: true), "Shift+Delete"));
            if (allFiles) menu.Items.Add(MenuItem("共有", "", () => Share(paths)));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("プロパティ", "", () => ShowError(ShellLauncher.ShowProperties(Hwnd, paths)), "Alt+Enter"));
        return menu;
    }

    /// <summary>Alt+Enter。選択があればその項目、なければ開いているフォルダーのプロパティ。</summary>
    void ShowSelectedProperties()
    {
        var paths = SelectedEntries().Select(e => e.FullPath).ToList();
        if (paths.Count == 0 && !_nav.IsVirtual) paths.Add(_nav.CurrentPath);
        ShowError(ShellLauncher.ShowProperties(Hwnd, paths));
    }

    /// <summary>何もない所の右クリック。開いているフォルダー自身が対象。PC (ドライブ一覧) では、表示とネットワーク ドライブの項目だけ。</summary>
    MenuFlyout? BuildFolderMenu()
    {
        if (_nav.IsComputer) return BuildComputerMenu();
        if (_nav.IsRecycleBin) return BuildRecycleBinMenu();
        if (_nav.IsSearch) return BuildSearchMenu();
        string folder = _nav.CurrentPath;
        var menu = new MenuFlyout();
        var paste = MenuItem("貼り付け", "", () => PasteInto(folder), "Ctrl+V");
        paste.IsEnabled = FileOperations.ClipboardHasFiles();
        var viewMenu = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "\uE8A9" } };
        foreach (var item in ViewModeItems()) viewMenu.Items.Add(item);
        menu.Items.Add(viewMenu);
        var groupMenu = new MenuFlyoutSubItem { Text = "グループ化", Icon = new FontIcon { Glyph = "\uF168" } };
        foreach (var item in GroupItems()) groupMenu.Items.Add(item);
        menu.Items.Add(groupMenu);
        menu.Items.Add(MenuItem("新しいタブで開く", "\uE8A7", () => NewTab(folder)));
        if (_tab.CanAddPane) menu.Items.Add(MenuItem("分割して開く", "", () => AddPane(folder)));
        if (UndoService.NextDescription is { } undo)
        {
            menu.Items.Add(MenuItem($"元に戻す - {undo}", "", Undo, "Ctrl+Z"));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        // ドライブの直下は、丸ごとのコピーと圧縮を出さない (一覧のドライブと同じ)
        bool isRoot = Path.GetDirectoryName(folder) is null;
        if (!isRoot)
        {
            menu.Items.Add(MenuItem("コピー", "\uE8C8", () => ShowError(FileOperations.SetClipboardFiles(Hwnd, [folder], false))));
        }
        menu.Items.Add(paste);
        menu.Items.Add(NewItemMenu());
        if (!isRoot)
        {
            var compress = new MenuFlyoutSubItem { Text = "圧縮先", Icon = new FontIcon { Glyph = "\uF012" } };
            compress.Items.Add(MenuItem("ZIP ファイル", "", () => Compress([folder])));
            menu.Items.Add(compress);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CopyPathItem(() => [folder]));
        if (!isRoot) menu.Items.Add(CopyNameItem(() => [Path.GetFileName(folder)]));
        menu.Items.Add(PinItem([folder]));
        menu.Items.Add(MenuItem("ターミナルで開く", "", OpenTerminalHere, "Ctrl+@"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("プロパティ", "", () => ShowError(ShellLauncher.ShowProperties(Hwnd, [folder])), "Alt+Enter"));
        return menu;
    }

    MenuFlyout BuildComputerMenu()
    {
        var menu = new MenuFlyout();
        var viewMenu = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in ViewModeItems()) viewMenu.Items.Add(item);
        menu.Items.Add(viewMenu);
        menu.Items.Add(MenuItem("最新の情報に更新", "", () => _tabs.ReloadDrives(), "F5"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("ネットワーク ドライブの割り当て…", "", MapNetworkDrive));
        menu.Items.Add(MenuItem("ネットワーク ドライブの切断…", "", DisconnectNetworkDrive));
        return menu;
    }

    // ---- ドライブ (取り出し・フォーマット・ネットワーク ドライブ) ----

    void AddDriveItems(MenuFlyout menu, string root)
    {
        var items = new List<MenuFlyoutItem>();
        if (DriveService.CanEject(root)) items.Add(MenuItem("取り出し", "", () => EjectDrive(root)));
        if (DriveService.CanFormat(root)) items.Add(MenuItem("フォーマット…", "", () => FormatDrive(root)));
        if (DriveService.IsNetwork(root)) items.Add(MenuItem("切断", "", () => DisconnectDrive(root)));
        if (items.Count == 0) return;
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var item in items) menu.Items.Add(item);
    }

    async void EjectDrive(string root)
    {
        try
        {
            // Hexa がドライブの中を開いたままだと、使用中で取り出せない
            await _tabs.LeaveDriveAsync(root);
            await DriveService.Eject(root);
            _tabs.ReloadDrives();
        }
        catch (Exception ex)
        {
            ShowError($"{root.TrimEnd(Path.DirectorySeparatorChar)} を取り出せませんでした ({ex.Message})");
        }
    }

    async void FormatDrive(string root)
    {
        try
        {
            await _tabs.LeaveDriveAsync(root);
            await DriveService.Format(Hwnd, root);
            _tabs.ReloadDrives();
        }
        catch (Exception ex)
        {
            ShowError($"フォーマットの画面を開けませんでした ({ex.Message})");
        }
    }

    async void DisconnectDrive(string root)
    {
        await _tabs.LeaveDriveAsync(root);
        ShowError(await DriveService.Disconnect(root));
        _tabs.ReloadDrives();
    }

    async void MapNetworkDrive()
    {
        ShowError(await DriveService.MapNetworkDrive(Hwnd));
        _tabs.ReloadDrives();
    }

    async void DisconnectNetworkDrive()
    {
        ShowError(await DriveService.DisconnectDialog(Hwnd));
        _tabs.ReloadDrives();
    }

    /// <summary>サイドバーのドライブの右クリック。一覧のドライブと同じメニュー。</summary>
    /// <summary>サイドバーの「PC」の右クリック。</summary>
    void PcList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var container = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (container is null) return;
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("開く", "", () => _ = _nav.NavigateAsync(NavigationState.ComputerPath)));
        menu.Items.Add(MenuItem("新しいタブで開く", "", () => NewTab(NavigationState.ComputerPath)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("ネットワーク ドライブの割り当て…", "", MapNetworkDrive));
        menu.Items.Add(MenuItem("ネットワーク ドライブの切断…", "", DisconnectNetworkDrive));
        if (PcList.ItemFromContainer(container) is SidebarItem pc)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("アイコンを変更…", "", () => _ = EditSidebarIconAsync(pc)));
        }
        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(container, out var point)) options.Position = point;
        menu.ShowAt(container, options);
    }

    void DriveList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var container = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (container is null || DriveList.ItemFromContainer(container) is not SidebarItem item) return;
        var drive = _tabs.Drives.FirstOrDefault(d => string.Equals(d.FullPath, item.Path, StringComparison.OrdinalIgnoreCase));
        if (drive is null) return;
        var menu = BuildEntryMenu([drive], sidebar: true);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("アイコンを変更…", "", () => _ = EditSidebarIconAsync(item)));
        var options = new FlyoutShowOptions();
        if (e.TryGetPosition(container, out var point)) options.Position = point;
        menu.ShowAt(container, options);
    }

    // ---- ごみ箱 ----

    /// <summary>ごみ箱の何もない所の右クリック。</summary>
    MenuFlyout BuildRecycleBinMenu()
    {
        var menu = new MenuFlyout();
        var viewMenu = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in ViewModeItems()) viewMenu.Items.Add(item);
        menu.Items.Add(viewMenu);
        var groupMenu = new MenuFlyoutSubItem { Text = "グループ化", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in GroupItems()) groupMenu.Items.Add(item);
        menu.Items.Add(groupMenu);
        menu.Items.Add(MenuItem("最新の情報に更新", "", Refresh, "F5"));
        menu.Items.Add(new MenuFlyoutSeparator());
        var restoreAll = MenuItem("すべての項目を元に戻す", "", () => RestoreRecycled(_nav.Entries.ToList()));
        var empty = MenuItem("ごみ箱を空にする", "", EmptyRecycleBin);
        restoreAll.IsEnabled = empty.IsEnabled = _nav.Entries.Count > 0;
        menu.Items.Add(restoreAll);
        menu.Items.Add(empty);
        return menu;
    }

    /// <summary>ごみ箱の中の項目の右クリック。</summary>
    MenuFlyout BuildRecycledMenu(List<FileEntry> targets)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("元に戻す", "", () => RestoreRecycled(targets)));
        if (targets.Count == 1) menu.Items.Add(MenuItem("プレビュー", "", () => OpenPreview(targets[0]), "Space"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("完全に削除", "", () => DeleteRecycled(targets), "Delete"));
        var origins = targets.Select(t => t.OriginalLocation).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (origins.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("元の場所のパスをコピー", "", () => CopyPaths(origins)));
        }
        return menu;
    }

    async void RestoreRecycled(List<FileEntry> targets)
    {
        var recycled = targets.Where(t => t.IsRecycled).ToList();
        if (recycled.Count == 0) return;
        try
        {
            ShowError(await RecycleBin.RestoreAsync(recycled.Select(t => t.FullPath).ToList()));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowError($"元に戻せませんでした ({ex.Message})");
        }
        NotifyFoldersChanged(recycled.Select(t => t.OriginalLocation));
        if (_nav.IsRecycleBin) await _nav.RefreshAsync();
    }

    async void DeleteRecycled(List<FileEntry> targets)
    {
        var recycled = targets.Where(t => t.IsRecycled).ToList();
        if (recycled.Count == 0) return;
        ShowError(await RecycleBin.DeleteAsync(Hwnd, recycled.Select(t => t.FullPath).ToList()));
        if (_nav.IsRecycleBin) await _nav.RefreshAsync();
    }

    async void EmptyRecycleBin()
    {
        ShowError(await RecycleBin.EmptyAsync(Hwnd));
        if (_nav.IsRecycleBin) await _nav.RefreshAsync();
    }

    /// <summary>「新規作成」: フォルダーと、Windows に登録された種類のファイル (Explorer の「新規作成」と同じ一覧)。</summary>
    MenuFlyoutSubItem NewItemMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = "新規作成", Icon = new FontIcon { Glyph = "" } };
        foreach (var item in NewItems()) menu.Items.Add(item);
        return menu;
    }

    /// <summary>「新規作成」の中身 (右クリックメニューとコマンド バーで共通)。</summary>
    List<MenuFlyoutItemBase> NewItems()
    {
        var items = new List<MenuFlyoutItemBase>();
        items.Add(MenuItem("フォルダー", "\uE8F4", () => _ = NewFolderAsync(), "Ctrl+Shift+N"));
        var kinds = ShellNewService.GetKindsAsync();
        if (kinds.IsCompletedSuccessfully && kinds.Result.Count > 0)
        {
            items.Add(new MenuFlyoutSeparator());
            foreach (var kind in kinds.Result)
            {
                var item = MenuItem(kind.TypeName, "", () => _ = NewFileAsync(kind));
                item.Icon = new FontIcon
                {
                    Glyph = FileKinds.IconFor(kind.Extension, FileKinds.FromPath("x" + kind.Extension)).Glyph,
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(FileKinds.IconFor(kind.Extension, FileKinds.FromPath("x" + kind.Extension)).Color),
                };
                items.Add(item);
            }
        }
        return items;
    }

    /// <summary>「送る」: SendTo フォルダーの項目とリムーバブル ドライブ。</summary>
    MenuFlyoutSubItem SendToMenu(List<string> paths)
    {
        var menu = new MenuFlyoutSubItem { Text = "送る", Icon = new FontIcon { Glyph = "\uE724" } };
        foreach (var target in SendToService.GetTargets())
        {
            menu.Items.Add(MenuItem(target.Name, target.IsDrive ? FileKinds.DriveGlyph : "", () =>
            {
                ShowError(SendToService.Send(Hwnd, target, paths));
                if (target.IsDrive) NotifyFoldersChanged([target.Path]);
            }));
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = "送り先がありません", IsEnabled = false });
        return menu;
    }

    MenuFlyoutItem CopyPathItem(Func<IEnumerable<string>> paths) =>
        MenuItem("パスのコピー", "", () => CopyPaths(paths()), "Ctrl+Shift+C");

    /// <summary>名前 (拡張子つき) だけをコピーする。複数は改行区切り。</summary>
    MenuFlyoutItem CopyNameItem(Func<IEnumerable<string>> names) =>
        MenuItem("名前のコピー", "", () => CopyPaths(names()));

    /// <summary>すべてピン留め済みなら「ピン留めを外す」、そうでなければ「ピン留め」。</summary>
    static MenuFlyoutItem PinItem(List<string> folders)
    {
        bool allPinned = folders.All(SettingsStore.IsPinned);
        return MenuItem(allPinned ? "ピン留めを外す" : "ピン留め", allPinned ? "" : "", () =>
        {
            foreach (var folder in folders) SettingsStore.SetPinned(folder, !allPinned);
        });
    }

    static MenuFlyoutItem MenuItem(string text, string glyph, Action action, string? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = text };
        if (glyph.Length > 0) item.Icon = new FontIcon { Glyph = glyph };
        if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
        item.Click += (_, _) => action();
        return item;
    }

    // ---- パスのコピー ----

    /// <summary>パスを "" で囲まずにクリップボードへ。複数は改行区切り。</summary>
    void CopyPaths(IEnumerable<string> paths)
    {
        string text = string.Join("\r\n", paths);
        if (text.Length == 0) return;
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // Hexa を終了してもクリップボードに残す
        }
        catch (Exception ex)
        {
            ShowError($"クリップボードにコピーできませんでした ({ex.Message})");
        }
    }

    /// <summary>Ctrl+Shift+C。選択があればその項目、なければ開いているフォルダーのパス。</summary>
    void CopySelectedPaths()
    {
        var selected = SelectedEntries().Select(e => e.FullPath).ToList();
        if (selected.Count > 0) CopyPaths(selected);
        else if (!_nav.IsVirtual) CopyPaths([_nav.CurrentPath]);
    }

    // ---- 切り取り・コピー・貼り付け・名前の変更・削除・共有 ----

    void CutOrCopy(List<FileEntry> targets, bool cut)
    {
        if (targets.Count == 0 || targets.Any(t => t.IsDrive || t.IsRecycled)) return;
        // パスのない項目 (スマホの中のファイルなど) は、シェルの形でコピーする (切り取りはできない)
        if (targets.Any(t => t.IsShellItem))
        {
            if (cut) ShowError("この場所の項目は切り取れません。コピーしてから貼り付け、元を削除してください。");
            else ShowError(ShellFolders.SetClipboard(targets.Select(t => t.FullPath).ToList()));
            return;
        }
        ShowError(FileOperations.SetClipboardFiles(Hwnd, targets.Select(t => t.FullPath).ToList(), cut));

    }

    async void PasteInto(string folder)
    {
        if (string.IsNullOrEmpty(folder) || NavigationState.IsRecycleBinPath(folder)) return;
        if (FileOperations.GetClipboardFiles(Hwnd) is not { } clip || clip.Paths.Count == 0) return;
        var (paths, cut) = clip;
        string? error = await FileOperations.TransferAsync(Hwnd, paths, folder, copy: !cut);
        ShowError(error);
        NotifyFoldersChanged(cut ? paths.Select(Path.GetDirectoryName).Append(folder) : [folder]);
        // 切り取りの貼り付けが済んだら、Explorer と同じくクリップボードを空にする
        if (error is null && cut) FileOperations.ClearClipboard(Hwnd);
    }

    /// <summary>Ctrl+Shift+N。名前を聞いて、開いているフォルダーに作り、作ったフォルダーを選ぶ。</summary>
    async Task NewFolderAsync()
    {
        if (_nav.IsVirtual) return;
        var tab = _nav;
        string parent = tab.CurrentPath;

        string baseName = SettingsStore.Current.NewFolderName;
        string initial = baseName;
        for (int i = 2; Path.Exists(Path.Combine(parent, initial)); i++) initial = $"{baseName} ({i})";

        if (await AskNameAsync("新しいフォルダー", "作成", initial, initial.Length) is not { } name) return;
        string path = Path.Combine(parent, name);
        if (Path.Exists(path))
        {
            ShowError($"「{name}」は、すでにあります。");
            return;
        }

        string? error = await FileOperations.CreateFolderAsync(Hwnd, parent, name);
        ShowError(error);
        if (error is not null) return;
        NotifyFoldersChanged([parent]);
        if (NavigationState.SamePath(parent, tab.CurrentPath)) await tab.RefreshAsync(path);
    }

    /// <summary>「新規作成」のファイル。名前を聞いて、開いているフォルダーに作り、作ったファイルを選ぶ。</summary>
    async Task NewFileAsync(NewFileKind kind)
    {
        if (_nav.IsVirtual) return;
        var tab = _nav;
        string parent = tab.CurrentPath;
        string baseName = kind.ItemName;
        string initial = baseName + kind.Extension;
        for (int i = 2; Path.Exists(Path.Combine(parent, initial)); i++) initial = $"{baseName} ({i}){kind.Extension}";
        if (kind.Command is not null)
        {
            // コマンドで作る種類は、名前を聞かずにアプリに任せる (Explorer と同じ)
            ShowError(ShellNewService.RunCommand(kind, Path.Combine(parent, initial)));
            return;
        }

        int nameLength = initial.Length - kind.Extension.Length;
        if (await AskNameAsync("新規作成", "作成", initial, nameLength) is not { } name) return;
        string path = Path.Combine(parent, name);
        if (Path.Exists(path))
        {
            ShowError($"「{name}」は、すでにあります。");
            return;
        }

        string? error = await FileOperations.CreateFileAsync(Hwnd, parent, name, kind.Template);
        if (error is null && kind.Data is { Length: > 0 } data)
        {
            try { await File.WriteAllBytesAsync(path, data); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = $"ファイルの作成で、中身を書き込めませんでした ({ex.Message})"; }
        }
        ShowError(error);
        if (error is not null) return;
        NotifyFoldersChanged([parent]);
        if (NavigationState.SamePath(parent, tab.CurrentPath)) await tab.RefreshAsync(path);
    }

    /// <summary>ショートカットを folder に作る (「名前 - ショートカット.lnk」)。Ctrl+Z で消せる。</summary>
    async void CreateShortcuts(IReadOnlyList<string> targets, string folder)
    {
        var created = new List<string>();
        string? error = await Task.Run(() =>
        {
            foreach (var target in targets)
            {
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
                if (string.IsNullOrEmpty(name)) name = target.TrimEnd('\\').Replace(":", "");
                string lnk = PathUtil.UniquePath(Path.Combine(folder, $"{name} - ショートカット.lnk"));
                if (ShellLink.Create(lnk, target) is { } failed) return failed;
                created.Add(lnk);
            }
            return null;
        });
        ShowError(error);
        if (created.Count > 0)
        {
            UndoService.Push(new UndoEntry(created.Count == 1 ? $"「{Path.GetFileName(created[0])}」の作成" : $"{created.Count} 個のショートカットの作成",
                UndoKind.DeleteCreated, created.Select(c => new OperationResult(c, c)).ToList()));
            NotifyFoldersChanged([folder]);
            if (NavigationState.SamePath(folder, _nav.CurrentPath)) await _nav.RefreshAsync(created[^1]);
        }
    }

    /// <summary>ファイル名を聞く。前後の空白は除く。キャンセルなら null。</summary>
    async Task<string?> AskNameAsync(string title, string button, string initial, int selectLength)
    {
        var box = new TextBox { Text = initial, IsSpellCheckEnabled = false, MinWidth = 360 };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = button,
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.Select(0, selectLength);
        };
        box.TextChanged += (_, _) =>
        {
            string name = box.Text.Trim();
            dialog.IsPrimaryButtonEnabled = name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        };

        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    async Task RenameAsync(FileEntry entry)
    {
        // ファイルは拡張子の前までを選ぶ (Explorer と同じ)
        int dot = entry.IsDirectory ? -1 : entry.Name.LastIndexOf('.');
        if (await AskNameAsync("名前の変更", "変更", entry.Name, dot > 0 ? dot : entry.Name.Length) is not { } newName) return;
        if (newName == entry.Name) return;

        string? error = await FileOperations.RenameAsync(Hwnd, entry.FullPath, newName);
        if (error is not null)
        {
            ShowError(error);
            return;
        }
        string? parent = Path.GetDirectoryName(entry.FullPath);
        if (parent is not null && NavigationState.SamePath(parent, _nav.CurrentPath))
        {
            await _nav.RefreshAsync(Path.Combine(parent, newName));
        }
    }

    /// <summary>ごみ箱へ。確認の有無は Windows の設定 (ごみ箱のプロパティ) に従う。permanently なら完全に削除 (確認は必ず出る)。</summary>
    async void Delete(List<FileEntry> targets, bool permanently = false)
    {
        if (targets.Count == 0 || targets.Any(t => t.IsDrive)) return;
        if (targets.Any(t => t.IsRecycled))
        {
            DeleteRecycled(targets);
            return;
        }
        var paths = targets.Select(t => t.FullPath).ToList();
        ShowError(permanently
            ? await FileOperations.DeletePermanentlyAsync(Hwnd, paths)
            : await FileOperations.RecycleAsync(Hwnd, paths));
        NotifyFoldersChanged(targets.Select(t => Path.GetDirectoryName(t.FullPath)));
    }

    /// <summary>Ctrl+Z。Hexa の中でした最後のファイル操作を元に戻す。</summary>
    async void Undo()
    {
        try
        {
            ShowError(await UndoService.UndoAsync(Hwnd));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowError($"元に戻せませんでした ({ex.Message})");
        }
        if (!_nav.IsVirtual) FolderSizeService.Invalidate(_nav.CurrentPath);
    }

    DataTransferManager? _shareManager;
    List<string> _sharePaths = [];

    /// <summary>Windows の共有画面を出す。</summary>
    void Share(List<string> paths)
    {
        try
        {
            _sharePaths = paths;
            var interop = DataTransferManager.As<ShellNative.IDataTransferManagerInterop>();
            if (_shareManager is null)
            {
                Guid iid = ShellNative.IID_DataTransferManager;
                IntPtr ptr = interop.GetForWindow(Hwnd, ref iid);
                _shareManager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(ptr);
                _shareManager.DataRequested += ShareManager_DataRequested;
            }
            interop.ShowShareUIForWindow(Hwnd);
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowError($"共有画面を出せませんでした ({ex.Message})");
        }
    }

    async void ShareManager_DataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        try
        {
            var items = new List<IStorageItem>();
            foreach (var path in _sharePaths) items.Add(await StorageFile.GetFileFromPathAsync(path));
            args.Request.Data.Properties.Title = items.Count == 1 ? items[0].Name : $"{items.Count} 個のファイル";
            args.Request.Data.SetStorageItems(items);
        }
        catch (Exception ex)
        {
            args.Request.FailWithDisplayText($"共有できませんでした ({ex.Message})");
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>ファイル操作のあと、合計サイズを数え直させる。</summary>
    static void NotifyFoldersChanged(IEnumerable<string?> folders)
    {
        foreach (var folder in folders.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            FolderSizeService.NotifyChanged(folder);
        }
    }

    // ---- 解凍・圧縮・変換 ----

    void Extract(List<FileEntry> archives, bool unwrapSingle = false)
    {
        foreach (var archive in archives)
        {
            JobService.Start($"展開: {archive.Name}", job => ArchiveService.ExtractAsync(archive.FullPath, job, AskPasswordAsync, unwrapSingle),
                Path.GetDirectoryName(archive.FullPath));
        }
    }

    void Compress(List<string> paths)
    {
        string title = paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : $"{paths.Count} 個の項目";
        JobService.Start($"圧縮: {title}", job => ArchiveService.CompressAsync(paths, job),
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0])));
    }

    /// <summary>選んだものすべてに共通する変換先。種類が混ざっていれば出さない。</summary>
    static IReadOnlyList<ConvertTarget> ConvertTargets(List<FileEntry> targets)
    {
        if (targets.Count == 0 || targets.Any(t => t.IsDirectory)) return [];
        var lists = targets.Select(t => ConvertService.TargetsFor(t.Kind, t.FullPath)).ToList();
        var first = lists[0];
        return lists.All(l => ReferenceEquals(l, first)) ? first : [];
    }

    void Convert(List<FileEntry> targets, ConvertTarget target)
    {
        foreach (var entry in targets)
        {
            JobService.Start($"変換: {entry.Name} → {target.Label}", job => ConvertService.ConvertAsync(entry.FullPath, target, job),
                Path.GetDirectoryName(entry.FullPath));
        }
    }

    /// <summary>書庫のパスワードを聞く (裏のスレッドから呼ばれる)。キャンセルなら null。</summary>
    Task<string?> AskPasswordAsync(string archiveName) => JobService.RunOnUiAsync(async () =>
    {
        if (!IsShown) AppWindow.Show(true);
        var box = new PasswordBox { MinWidth = 320 };
        var dialog = new ContentDialog
        {
            Title = "パスワードが必要です",
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { new TextBlock { Text = archiveName, TextWrapping = TextWrapping.Wrap }, box },
            },
            PrimaryButtonText = "OK",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary ? box.Password : null;
    });

    /// <summary>ダイアログの中身の幅。ウィンドウが狭いときは、はみ出さないよう縮める。</summary>
    double DialogWidth(double preferred) => Math.Clamp(Root.ActualWidth - 96, 240, preferred);

    /// <summary>ContentDialog は 1 つのウィンドウに同時に 1 つしか出せないので、順番に出す。</summary>

    readonly SemaphoreSlim _dialogGate = new(1, 1);

    async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            dialog.XamlRoot = Root.XamlRoot;
            dialog.RequestedTheme = Root.ActualTheme;
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }
}
