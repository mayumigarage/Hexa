using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>ごみ箱の中の 1 項目。Path はごみ箱の中の実体 ($R で始まる名前)。</summary>
public sealed record RecycledItem(string Name, string Path, string OriginalFolder, DateTime Deleted, long Size, bool IsFolder);

/// <summary>
/// ごみ箱の一覧と復元。Windows の Shell.Application (ごみ箱の「元に戻す」と同じ処理) を使う。
/// COM の都合で、専用の STA スレッドで実行する。
/// </summary>
public static class RecycleBin
{
    const int BitBucket = 10; // ssfBITBUCKET

    /// <summary>
    /// ごみ箱の中の項目 (ごみ箱の中のパス) を元の場所へ戻す。「元に戻す」は裏で進むので、
    /// メッセージを回しながら、ごみ箱から消えるまで待つ。
    /// </summary>
    public static Task<string?> RestoreAsync(IReadOnlyList<string> binPaths) => StaWorker.Run(() =>
    {
        var wanted = binPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int found = 0;
        dynamic shell = StaWorker.CreateShell();
        dynamic bin = shell.NameSpace(BitBucket);
        foreach (dynamic item in bin.Items())
        {
            string path = item.Path;
            if (!wanted.Contains(path)) continue;
            item.InvokeVerb("undelete");
            found++;
        }
        var deadline = Environment.TickCount64 + 15000;
        while (wanted.Any(Path.Exists) && Environment.TickCount64 < deadline) StaWorker.PumpMessages(50);
        int left = wanted.Count(Path.Exists);
        if (found < wanted.Count) return $"ごみ箱に見つからない項目があり、{wanted.Count - found} 個を元に戻せませんでした";
        return left == 0 ? null : $"{left} 個の項目を、ごみ箱から元に戻せませんでした";
    });

    /// <summary>ごみ箱の中身。</summary>
    public static Task<List<RecycledItem>> ListAsync() => StaWorker.Run(List);

    /// <summary>ごみ箱の中身を、呼び出したスレッドで読む (STA のスレッドから呼ぶか、ListAsync を使う)。</summary>
    public static List<RecycledItem> List()
    {
        var list = new List<RecycledItem>();
        dynamic shell = StaWorker.CreateShell();
        dynamic bin = shell.NameSpace(BitBucket);
        foreach (dynamic item in bin.Items())
        {
            string path = item.Path;
            string name = item.Name;
            string from = Convert.ToString(item.ExtendedProperty("System.Recycle.DeletedFrom")) ?? "";
            // 削除日時は UTC で返ってくるので、この PC の時刻にする
            DateTime deleted = item.ExtendedProperty("System.Recycle.DateDeleted") is DateTime d
                ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime()
                : DateTime.MinValue;
            long size = item.ExtendedProperty("System.Size") is object s ? Convert.ToInt64(s) : 0;
            bool isFolder = item.IsFolder;
            // ごみ箱の Name は拡張子を隠す設定に従うことがあるので、実体の拡張子を足す
            if (!isFolder && !string.IsNullOrEmpty(System.IO.Path.GetExtension(path))
                && !name.EndsWith(System.IO.Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
            {
                name += System.IO.Path.GetExtension(path);
            }
            list.Add(new RecycledItem(name, path, from, deleted, size, isFolder));
        }
        return list;
    }

    /// <summary>
    /// ごみ箱の中の項目を完全に削除する。ごみ箱の「削除」をそのまま呼ぶので、確認の画面も、
    /// ごみ箱の記録 ($I…) の後始末も Windows がする (ファイル操作で $R… だけを消すと、記録が残る)。
    /// </summary>
    public static Task<string?> DeleteAsync(IntPtr owner, IReadOnlyList<string> binPaths) => StaWorker.Run<string?>(() =>
    {
        var wanted = binPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pidls = new List<IntPtr>();
        var release = new List<object>();
        IntPtr menuHandle = IntPtr.Zero, verb = IntPtr.Zero;
        try
        {
            Guid iidItem = ShellNative.IID_IShellItem;
            int hr = ShellNative.SHCreateItemFromParsingName(NavigationState.RecycleBinPath, IntPtr.Zero, ref iidItem, out var bin);
            if (hr < 0) return $"ごみ箱を開けませんでした (0x{hr:X8})";
            release.Add(bin);
            Guid bhidEnum = ShellNative.BHID_EnumItems, iidEnum = ShellNative.IID_IEnumShellItems;
            hr = bin.BindToHandler(IntPtr.Zero, ref bhidEnum, ref iidEnum, out var enumPtr);
            if (hr < 0) return $"ごみ箱を読めませんでした (0x{hr:X8})";
            var children = (ShellNative.IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            Marshal.Release(enumPtr);
            release.Add(children);
            while (children.Next(1, out var child, out uint fetched) == 0 && fetched == 1)
            {
                release.Add(child);
                if (ShellNative.GetDisplayName(child, ShellNative.SIGDN_DESKTOPABSOLUTEPARSING) is { } path && wanted.Contains(path)
                    && SHGetIDListFromObject(child, out var pidl) >= 0)
                {
                    pidls.Add(pidl);
                }
            }
            if (pidls.Count == 0) return null; // もうごみ箱にない

            hr = Native.Win32.SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var items);
            if (hr < 0) return $"削除できませんでした (0x{hr:X8})";
            release.Add(items);
            Guid bhidUi = BHID_SFUIObject, iidMenu = IID_IContextMenu;
            hr = items.BindToHandler(IntPtr.Zero, ref bhidUi, ref iidMenu, out var menuPtr);
            if (hr < 0) return $"削除できませんでした (0x{hr:X8})";
            var menu = (IContextMenu)Marshal.GetObjectForIUnknown(menuPtr);
            Marshal.Release(menuPtr);
            release.Add(menu);

            menuHandle = CreatePopupMenu();
            menu.QueryContextMenu(menuHandle, 0, 1, 0x7FFF, 0);
            verb = Marshal.StringToHGlobalAnsi("delete");
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                hwnd = owner,
                lpVerb = verb,
                nShow = 1, // SW_SHOWNORMAL
            };
            hr = menu.InvokeCommand(ref info);
            if (hr < 0 && hr != unchecked((int)0x800704C7)) return $"削除できませんでした (0x{hr:X8})";
            // 削除は確認の後に裏で進むことがあるので、少しの間メッセージを回して待つ
            var deadline = Environment.TickCount64 + 5000;
            while (wanted.Any(Path.Exists) && Environment.TickCount64 < deadline) StaWorker.PumpMessages(50);
            return null;
        }
        finally
        {
            if (verb != IntPtr.Zero) Marshal.FreeHGlobal(verb);
            if (menuHandle != IntPtr.Zero) DestroyMenu(menuHandle);
            foreach (var obj in release) Marshal.ReleaseComObject(obj);
            foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl);
        }
    });

    static readonly Guid BHID_SFUIObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    static readonly Guid IID_IContextMenu = new("000214E4-0000-0000-C000-000000000046");

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFO info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint max);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CMINVOKECOMMANDINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
    }

    [DllImport("shell32.dll")]
    static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr pidl);

    [DllImport("user32.dll")]
    static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    static extern bool DestroyMenu(IntPtr menu);

    /// <summary>ごみ箱の項目の数と合計サイズ (変わったかどうかを見るのに使う)。</summary>
    public static (long Count, long Size) QueryState()
    {
        var info = new SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64NumItems, info.i64Size) : (-1, -1);
    }

    /// <summary>ごみ箱を空にする。確認は Windows 標準の画面が出す。</summary>
    public static Task<string?> EmptyAsync(IntPtr owner) => StaWorker.Run<string?>(() =>
    {
        int hr = SHEmptyRecycleBin(owner, null, 0);
        // 取り消し (ERROR_CANCELLED) と、もともと空 (E_UNEXPECTED) はエラーにしない
        return hr >= 0 || hr == unchecked((int)0x800704C7) || hr == unchecked((int)0x8000FFFF)
            ? null
            : $"ごみ箱を空にできませんでした (0x{hr:X8})";
    });

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr owner, string? rootPath, uint flags);
}
