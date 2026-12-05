using System.Runtime.InteropServices;
using Hexa.Native;
using static Hexa.Native.ShellNative;

namespace Hexa.Services;

/// <summary>
/// ファイルを変える操作 (貼り付け・名前の変更・削除・フォルダーの作成) は、Windows 標準の IFileOperation に任せる。
/// 確認・進行状況・同名の扱い・元に戻す (Explorer の Ctrl+Z) は Windows の画面がそのまま使える。
/// 全ウィンドウが 1 つの UI スレッドを共有するので、操作は別の STA スレッドで行い、UI を止めない。
/// </summary>
public static class FileOperations
{
    /// <summary>コピー・移動。copy が false なら移動。失敗はエラーメッセージで返す。元に戻せるよう記録する。</summary>
    public static Task<string?> TransferAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder, bool copy)
    {
        // 同じフォルダーへのコピーは、Explorer と同じく「- コピー」の名前で複製する
        bool sameFolder = sources.All(s =>
            string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), Path.TrimEndingDirectorySeparator(destinationFolder),
                StringComparison.OrdinalIgnoreCase));
        if (!copy && sameFolder) return Task.FromResult<string?>(null);

        uint flags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD;
        if (copy && sameFolder) flags |= FOF_RENAMEONCOLLISION;

        string verb = copy ? "コピー" : "移動";
        return RunAsync(owner, flags, verb, (op, release) =>
        {
            var destination = CreateItem(destinationFolder, release);
            var items = CreateItemArray(sources, release);
            return copy ? op.CopyItems(items, destination) : op.MoveItems(items, destination);
        }, results =>
        {
            var done = results.Done(sources);
            if (done.Count == 0) return null;
            return copy
                ? new UndoEntry($"{Describe(done.Select(d => d.To))}の{verb}", UndoKind.DeleteCreated, done)
                : new UndoEntry($"{Describe(done.Select(d => d.To))}の{verb}", UndoKind.MoveBack, done);
        });
    }

    public static Task<string?> RenameAsync(IntPtr owner, string path, string newName) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD, "名前の変更", (op, release) =>
            op.RenameItem(CreateItem(path, release), newName, IntPtr.Zero),
            results => results.Done([path]) is [var done]
                ? new UndoEntry($"「{Path.GetFileName(path)}」の名前の変更", UndoKind.RenameBack, [done])
                : null);

    /// <summary>
    /// まとめて名前を変える (名前の一括変更)。Ctrl+Z で全部まとめて戻せる。
    /// 名前を入れ替える (a→b と b→a) ようなときは、いったん仮の名前にしてから付け直す。
    /// </summary>
    public static async Task<string?> RenameManyAsync(IntPtr owner, IReadOnlyList<(string Path, string NewName)> renames)
    {
        if (renames.Count == 0) return null;
        var originals = renames.Select(r => r.Path).ToList();
        var current = renames.ToList();
        var fromOriginal = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in renames) fromOriginal[r.Path] = r.Path;

        var oldNames = renames.Select(r => Path.GetFileName(r.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool swaps = renames.Any(r => oldNames.Contains(r.NewName)
            && !string.Equals(Path.GetFileName(r.Path), r.NewName, StringComparison.OrdinalIgnoreCase));
        if (swaps)
        {
            string tag = Guid.NewGuid().ToString("N")[..8];
            var temps = renames.Select((r, i) => (r.Path, Temp: $"~hexa-{tag}-{i}{Path.GetExtension(r.Path)}")).ToList();
            string? error = await RunAsync(owner, FOF_ALLOWUNDO, "名前の変更", (op, release) =>
            {
                foreach (var (path, temp) in temps)
                {
                    int hr = op.RenameItem(CreateItem(path, release), temp, IntPtr.Zero);
                    if (hr < 0) return hr;
                }
                return 0;
            });
            if (error is not null) return error;
            current = renames.Select((r, i) =>
            {
                string tempPath = Path.Combine(Path.GetDirectoryName(r.Path)!, temps[i].Temp);
                fromOriginal[tempPath] = r.Path;
                return (tempPath, r.NewName);
            }).ToList();
        }

        var requested = current.Select(c => c.Item1).ToList();
        return await RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD, "名前の変更", (op, release) =>
        {
            foreach (var (path, name) in current)
            {
                int hr = op.RenameItem(CreateItem(path, release), name, IntPtr.Zero);
                if (hr < 0) return hr;
            }
            return 0;
        }, results =>
        {
            var done = results.Done(requested)
                .Select(d => new OperationResult(fromOriginal.GetValueOrDefault(d.From, d.From), d.To))
                .ToList();
            return done.Count == 0 ? null : new UndoEntry($"{Describe(done.Select(d => d.From))}の名前の変更", UndoKind.RenameBack, done);
        });
    }

    public static Task<string?> CreateFolderAsync(IntPtr owner, string parent, string name) =>

        CreateItemAsync(owner, parent, name, FileAttributes.Directory, null, "フォルダーの作成");

    /// <summary>新しいファイルを作る。template はテンプレート ファイル (Windows の ShellNew の FileName)。null なら空のファイル。</summary>
    public static Task<string?> CreateFileAsync(IntPtr owner, string parent, string name, string? template) =>
        CreateItemAsync(owner, parent, name, FileAttributes.Normal, template, "ファイルの作成");

    static Task<string?> CreateItemAsync(IntPtr owner, string parent, string name, FileAttributes attributes, string? template, string verb) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD, verb, (op, release) =>
            op.NewItem(CreateItem(parent, release), (uint)attributes, name, template, IntPtr.Zero),
            results => results.Created is { } created
                ? new UndoEntry($"「{name}」の作成", UndoKind.DeleteCreated, [new OperationResult(created, created)])
                : null);

    /// <summary>ごみ箱へ移す。</summary>
    public static Task<string?> RecycleAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD, "削除", (op, release) =>
            op.DeleteItems(CreateItemArray(paths, release)),
            results => results.Done(paths) is { Count: > 0 } done
                ? new UndoEntry($"{Describe(done.Select(d => d.From))}の削除", UndoKind.Restore, done)
                : null);

    /// <summary>元に戻す操作で使う、記録しないごみ箱送り。</summary>
    internal static Task<string?> RecycleWithoutUndoAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE, "元に戻す", (op, release) =>
            op.DeleteItems(CreateItemArray(paths, release)));

    /// <summary>ごみ箱を通さずに削除する (Shift+Delete)。確認は Windows 標準の画面が出す。元には戻せない。</summary>
    public static Task<string?> DeletePermanentlyAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, 0, "削除", (op, release) =>
            op.DeleteItems(CreateItemArray(paths, release)));

    /// <summary>元に戻す操作 (記録はしない)。項目ごとに移動・名前の変更をする。</summary>
    internal static Task<string?> MoveEachAsync(IntPtr owner, IReadOnlyList<(string Path, string Folder, string Name)> moves, bool rename, string verb) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR, verb, (op, release) =>
        {
            foreach (var (path, folder, name) in moves)
            {
                int hr = rename
                    ? op.RenameItem(CreateItem(path, release), name, IntPtr.Zero)
                    : op.MoveItem(CreateItem(path, release), CreateItem(folder, release), name, IntPtr.Zero);
                if (hr < 0) return hr;
            }
            return 0;
        });

    static string Describe(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        return list.Count == 1 ? $"「{Path.GetFileName(Path.TrimEndingDirectorySeparator(list[0]))}」" : $"{list.Count} 個の項目";
    }

    static Task<string?> RunAsync(IntPtr owner, uint flags, string verb, Func<IFileOperation, List<object>, int> queue,
        Func<OperationResults, UndoEntry?>? undo = null)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var release = new List<object>();
            var results = new OperationResults();
            IFileOperation? op = null;
            try
            {
                op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation, throwOnError: true)!)!;
                Check(op.SetOwnerWindow(owner));
                Check(op.SetOperationFlags(flags));
                if (undo is not null) Check(op.Advise(results, out _));
                Check(queue(op, release));
                int hr = op.PerformOperations();
                // 途中で取り消されても、済んだ分は元に戻せるようにする
                if (undo?.Invoke(results) is { } entry) UndoService.Push(entry);
                // 利用者が途中で取り消したときも E_ABORT / ERROR_CANCELLED が返る。エラーとしては出さない。
                if (hr == unchecked((int)0x80004004) || hr == unchecked((int)0x800704C7)) tcs.SetResult(null);
                else if (hr < 0) tcs.SetResult($"{verb}できませんでした ({Marshal.GetExceptionForHR(hr)?.Message ?? $"0x{hr:X8}"})");
                else tcs.SetResult(null);
            }
            catch (Exception ex)
            {
                tcs.SetResult($"{verb}できませんでした ({ex.Message})");
            }
            finally
            {
                foreach (var obj in release) Marshal.ReleaseComObject(obj);
                if (op is not null) Marshal.ReleaseComObject(op);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    static IShellItem CreateItem(string path, List<object> release)
    {
        Guid iid = IID_IShellItem;
        Check(SHCreateItemFromParsingName(ShellFolders.ToParsing(path), IntPtr.Zero, ref iid, out var item));
        release.Add(item);
        return item;
    }

    static object CreateItemArray(IReadOnlyList<string> paths, List<object> release)
    {
        var pidls = new IntPtr[paths.Count];
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Check(Win32.SHParseDisplayName(ShellFolders.ToParsing(paths[i]), IntPtr.Zero, out pidls[i], 0, out _));

            }
            Check(Win32.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var items));
            release.Add(items);
            return items;
        }
        finally
        {
            foreach (var pidl in pidls) if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    // ---- クリップボード (Explorer と同じ形式。Explorer との間で切り取り・コピー・貼り付けができる) ----

    static readonly uint PreferredDropEffect = RegisterClipboardFormat("Preferred DropEffect");

    /// <summary>ファイルとしてクリップボードに載せる。cut なら「切り取り」。</summary>
    public static string? SetClipboardFiles(IntPtr owner, IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return null;

        // DROPFILES 構造体 (20 バイト) の後に、NUL 区切り・NUL 2 つで終わる UTF-16 のパスの並び
        string list = string.Join('\0', paths) + "\0\0";
        int size = 20 + list.Length * 2;
        IntPtr hDrop = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)size);
        IntPtr hEffect = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)4);
        if (hDrop == IntPtr.Zero || hEffect == IntPtr.Zero)
        {
            GlobalFree(hDrop);
            GlobalFree(hEffect);
            return "クリップボードに載せられませんでした (メモリ不足)";
        }

        IntPtr p = GlobalLock(hDrop);
        Marshal.WriteInt32(p, 0, 20);  // pFiles
        Marshal.WriteInt32(p, 4, 0);   // pt.x
        Marshal.WriteInt32(p, 8, 0);   // pt.y
        Marshal.WriteInt32(p, 12, 0);  // fNC
        Marshal.WriteInt32(p, 16, 1);  // fWide
        Marshal.Copy(list.ToCharArray(), 0, p + 20, list.Length);
        GlobalUnlock(hDrop);

        p = GlobalLock(hEffect);
        Marshal.WriteInt32(p, cut ? DROPEFFECT_MOVE : DROPEFFECT_COPY | DROPEFFECT_LINK);
        GlobalUnlock(hEffect);

        if (!OpenClipboardWithRetry(owner))
        {
            GlobalFree(hDrop);
            GlobalFree(hEffect);
            return "クリップボードを開けませんでした (他のアプリが使用中)";
        }
        try
        {
            EmptyClipboard();
            // 成功したらメモリはクリップボードのものになる
            if (SetClipboardData(CF_HDROP, hDrop) == IntPtr.Zero) GlobalFree(hDrop);
            if (SetClipboardData(PreferredDropEffect, hEffect) == IntPtr.Zero) GlobalFree(hEffect);
        }
        finally
        {
            CloseClipboard();
        }
        return null;
    }

    public static bool ClipboardHasFiles() => IsClipboardFormatAvailable(CF_HDROP);

    /// <summary>クリップボードのファイルと、切り取りかどうか。ファイルがなければ null。</summary>
    public static (List<string> Paths, bool Cut)? GetClipboardFiles(IntPtr owner)
    {
        if (!ClipboardHasFiles() || !OpenClipboardWithRetry(owner)) return null;
        try
        {
            IntPtr hDrop = GetClipboardData(CF_HDROP);
            if (hDrop == IntPtr.Zero) return null;
            uint count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
            var paths = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                uint length = DragQueryFile(hDrop, i, null, 0);
                var buffer = new char[length + 1];
                DragQueryFile(hDrop, i, buffer, length + 1);
                paths.Add(new string(buffer, 0, (int)length));
            }

            bool cut = false;
            IntPtr hEffect = GetClipboardData(PreferredDropEffect);
            if (hEffect != IntPtr.Zero)
            {
                IntPtr p = GlobalLock(hEffect);
                if (p != IntPtr.Zero)
                {
                    int effect = Marshal.ReadInt32(p);
                    GlobalUnlock(hEffect);
                    cut = (effect & DROPEFFECT_MOVE) != 0 && (effect & DROPEFFECT_COPY) == 0;
                }
            }
            return (paths, cut);
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>切り取り → 貼り付けが終わったら、Explorer と同じくクリップボードを空にする。</summary>
    public static void ClearClipboard(IntPtr owner)
    {
        if (!OpenClipboardWithRetry(owner)) return;
        try { EmptyClipboard(); }
        finally { CloseClipboard(); }
    }

    static bool OpenClipboardWithRetry(IntPtr owner)
    {
        for (int i = 0; i < 10; i++)
        {
            if (OpenClipboard(owner)) return true;
            Thread.Sleep(20);
        }
        return false;
    }
}
