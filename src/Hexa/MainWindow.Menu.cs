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

    MenuFlyout BuildEntryMenu(List<FileEntry> targets)
    {
        var menu = new MenuFlyout();
        var paths = targets.Select(t => t.FullPath).ToList();
        bool anyDrive = targets.Any(t => t.IsDrive);
        bool allFiles = targets.All(t => !t.IsDirectory);

        menu.Items.Add(MenuItem("開く", "", () => OpenEntries(targets)));
        if (targets is [{ IsDirectory: true } folder])
        {
            menu.Items.Add(MenuItem("新しいタブで開く", "", () => NewTab(folder.FullPath)));
        }
        if (targets is [{ IsDirectory: false } file])
        {
            menu.Items.Add(MenuItem("プログラムから開く", "", () => ShowError(ShellLauncher.OpenWith(Hwnd, file.FullPath))));
        }
        if (targets.Count == 1)
        {
            menu.Items.Add(MenuItem("プレビュー", "", () => OpenPreview(targets[0]), "Space"));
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

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CopyPathItem(() => paths));
        if (targets.All(t => t.IsDirectory)) menu.Items.Add(PinItem(paths));

        if (!anyDrive)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (targets is [var single]) menu.Items.Add(MenuItem("名前の変更", "", () => _ = RenameAsync(single), "F2"));
            menu.Items.Add(MenuItem("削除", "", () => Delete(targets), "Delete"));
            if (allFiles) menu.Items.Add(MenuItem("共有", "", () => Share(paths)));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("プロパティ", "", () => ShowError(ShellLauncher.ShowProperties(Hwnd, paths))));
        return menu;
    }

    /// <summary>何もない所の右クリック。開いているフォルダー自身が対象。PC (ドライブ一覧) では出さない。</summary>
    MenuFlyout? BuildFolderMenu()
    {
        if (_nav.IsComputer) return null;
        string folder = _nav.CurrentPath;
        var menu = new MenuFlyout();
        var paste = MenuItem("貼り付け", "", () => PasteInto(folder), "Ctrl+V");
        paste.IsEnabled = FileOperations.ClipboardHasFiles();
        var viewMenu = new MenuFlyoutSubItem { Text = "表示", Icon = new FontIcon { Glyph = "\uE8A9" } };
        foreach (var item in ViewModeItems()) viewMenu.Items.Add(item);
        menu.Items.Add(viewMenu);
        menu.Items.Add(MenuItem("新しいタブで開く", "\uE8A7", () => NewTab(folder)));
        menu.Items.Add(new MenuFlyoutSeparator());
        // ドライブの直下は、丸ごとのコピーと圧縮を出さない (一覧のドライブと同じ)
        bool isRoot = Path.GetDirectoryName(folder) is null;
        if (!isRoot)
        {
            menu.Items.Add(MenuItem("コピー", "\uE8C8", () => ShowError(FileOperations.SetClipboardFiles(Hwnd, [folder], false))));
        }
        menu.Items.Add(paste);
        menu.Items.Add(MenuItem("新しいフォルダー", "", () => _ = NewFolderAsync(), "Ctrl+Shift+N"));
        if (!isRoot)
        {
            var compress = new MenuFlyoutSubItem { Text = "圧縮先", Icon = new FontIcon { Glyph = "\uF012" } };
            compress.Items.Add(MenuItem("ZIP ファイル", "", () => Compress([folder])));
            menu.Items.Add(compress);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CopyPathItem(() => [folder]));
        menu.Items.Add(PinItem([folder]));
        menu.Items.Add(MenuItem("ターミナルで開く", "", OpenTerminalHere, "Ctrl+@"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("プロパティ", "", () => ShowError(ShellLauncher.ShowProperties(Hwnd, [folder]))));
        return menu;
    }

    MenuFlyoutItem CopyPathItem(Func<IEnumerable<string>> paths) =>
        MenuItem("パスのコピー", "", () => CopyPaths(paths()), "Ctrl+Shift+C");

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
        else if (!_nav.IsComputer) CopyPaths([_nav.CurrentPath]);
    }

    // ---- 切り取り・コピー・貼り付け・名前の変更・削除・共有 ----

    void CutOrCopy(List<FileEntry> targets, bool cut)
    {
        if (targets.Count == 0 || targets.Any(t => t.IsDrive)) return;
        ShowError(FileOperations.SetClipboardFiles(Hwnd, targets.Select(t => t.FullPath).ToList(), cut));
    }

    async void PasteInto(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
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
        if (_nav.IsComputer) return;
        var tab = _nav;
        string parent = tab.CurrentPath;

        string initial = "新しいフォルダー";
        for (int i = 2; Path.Exists(Path.Combine(parent, initial)); i++) initial = $"新しいフォルダー ({i})";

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

    /// <summary>ごみ箱へ。確認の有無は Windows の設定 (ごみ箱のプロパティ) に従う。</summary>
    async void Delete(List<FileEntry> targets)
    {
        if (targets.Count == 0 || targets.Any(t => t.IsDrive)) return;
        ShowError(await FileOperations.RecycleAsync(Hwnd, targets.Select(t => t.FullPath).ToList()));
        NotifyFoldersChanged(targets.Select(t => Path.GetDirectoryName(t.FullPath)));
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

    void Extract(List<FileEntry> archives)
    {
        foreach (var archive in archives)
        {
            JobService.Start($"展開: {archive.Name}", job => ArchiveService.ExtractAsync(archive.FullPath, job, AskPasswordAsync),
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
