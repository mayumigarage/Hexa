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
    /// <summary>コピー・移動。copy が false なら移動。失敗はエラーメッセージで返す。</summary>
    public static Task<string?> TransferAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder, bool copy)
    {
        // 同じフォルダーへのコピーは、Explorer と同じく「- コピー」の名前で複製する
        bool sameFolder = sources.All(s =>
            string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)), Path.TrimEndingDirectorySeparator(destinationFolder),
                StringComparison.OrdinalIgnoreCase));
        if (!copy && sameFolder) return Task.FromResult<string?>(null);

        uint flags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD;
        if (copy && sameFolder) flags |= FOF_RENAMEONCOLLISION;

        return RunAsync(owner, flags, copy ? "コピー" : "移動", (op, release) =>
        {
            var destination = CreateItem(destinationFolder, release);
            var items = CreateItemArray(sources, release);
            return copy ? op.CopyItems(items, destination) : op.MoveItems(items, destination);
        });
    }

    public static Task<string?> RenameAsync(IntPtr owner, string path, string newName) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD, "名前の変更", (op, release) =>
            op.RenameItem(CreateItem(path, release), newName, IntPtr.Zero));

    public static Task<string?> CreateFolderAsync(IntPtr owner, string parent, string name) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD, "フォルダーの作成", (op, release) =>
            op.NewItem(CreateItem(parent, release), (uint)FileAttributes.Directory, name, null, IntPtr.Zero));

    /// <summary>ごみ箱へ移す。</summary>
    public static Task<string?> RecycleAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD, "削除", (op, release) =>
            op.DeleteItems(CreateItemArray(paths, release)));

    static Task<string?> RunAsync(IntPtr owner, uint flags, string verb, Func<IFileOperation, List<object>, int> queue)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var release = new List<object>();
            IFileOperation? op = null;
            try
            {
                op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation, throwOnError: true)!)!;
                Check(op.SetOwnerWindow(owner));
                Check(op.SetOperationFlags(flags));
                Check(queue(op, release));
                int hr = op.PerformOperations();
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
        Check(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item));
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
                Check(Win32.SHParseDisplayName(paths[i], IntPtr.Zero, out pidls[i], 0, out _));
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
