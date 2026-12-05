using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Hexa.Models;
using Hexa.Native;
using static Hexa.Native.ShellNative;

namespace Hexa.Services;

/// <summary>シェルの場所の中の 1 項目。Path はファイル システムのパスか、なければ ShellFolders.Prefix + シェルのパース名。</summary>
public sealed record ShellChild(string Name, string Path, bool IsFolder, bool IsFileSystem, bool IsHidden, long Size, DateTime Modified, string TypeText);

/// <summary>
/// ファイル システムのフォルダーではない場所 (Explorer の名前空間) を開く。スマホやカメラ (MTP)、ネットワーク上の PC と共有、
/// ライブラリ、ギャラリー、ホーム (最近使った項目)、ZIP の中など。Explorer と同じ Windows の仕組み (IShellItem) で中身を読む。
/// 場所は「hexa-shell:」+ シェルのパース名で表す。中の項目にファイル システムのパスがあれば (ライブラリの中のファイルなど)、ふつうのパスで扱う。
/// COM の都合で、専用の STA スレッドで読む。
/// </summary>
public static class ShellFolders
{
    public const string Prefix = "hexa-shell:";

    public const string ComputerParsing = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public const string HomeParsing = "::{F874310E-B6B7-47DC-BC84-B9E6B38F5903}";
    public const string GalleryParsing = "::{E88865EA-0E1C-4E20-9AA6-EDCD0212C87C}";
    public const string LibrariesParsing = "::{031E4825-7B94-4DC3-B131-E946B44C8DD5}";
    public const string NetworkParsing = "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}";

    /// <summary>一度に読む項目の数の上限 (ギャラリーなどで何万枚もあるとき)。</summary>
    public const int MaxItems = 20000;

    static readonly Guid PropertyFormat = new("B725F130-47EF-101A-A5F1-02608C9EEBAC");
    static PROPERTYKEY KeyItemTypeText = new(PropertyFormat, 4);
    static PROPERTYKEY KeySize = new(PropertyFormat, 12);
    static PROPERTYKEY KeyDateModified = new(PropertyFormat, 14);
    static PROPERTYKEY KeyFileName = new(new Guid("41CF5AE0-F75A-4806-BD87-59C7D9248EB9"), 100);

    /// <summary>開いたことのある場所の名前・アドレス・上の場所 (表示と「上へ」のため)。</summary>
    sealed record LocationInfo(string Name, string Address, string? Parent);
    static readonly ConcurrentDictionary<string, LocationInfo> Locations = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsShellPath(string path) => path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>シェルに渡す名前 (印を外したパース名。ふつうのパスはそのまま)。</summary>
    public static string ToParsing(string path) => IsShellPath(path) ? path[Prefix.Length..] : path;

    public static string Location(string parsing) => Prefix + parsing;

    /// <summary>場所の名前 (タブ・タイトルに出す)。まだ読んでいなければ null。</summary>
    public static string? NameOf(string path) => Locations.TryGetValue(path, out var info) ? info.Name : null;

    /// <summary>場所のアドレス (Explorer のアドレス バーと同じ「PC\Pixel 7\内部共有ストレージ」など。入力しても開ける)。</summary>
    public static string? AddressOf(string path) => Locations.TryGetValue(path, out var info) ? info.Address : null;

    /// <summary>上の場所 (PC は空文字)。分からなければ null。</summary>
    public static string? ParentOf(string path) => Locations.TryGetValue(path, out var info) ? info.Parent : null;

    /// <summary>
    /// 入力 (shell:Libraries、::{…}、\\サーバー、PC\…、C:\a.zip\中 など) を、開ける場所にする。
    /// ファイル システムのフォルダーならそのパス、PC は空文字、ごみ箱はごみ箱のパス、それ以外は印つきのパース名。開けなければ null。
    /// </summary>
    public static string? Resolve(string input) => StaWorker.Run(() =>
    {
        if (Create(ToParsing(input)) is not { } item) return null;
        try
        {
            return LocationOf(item);
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }).GetAwaiter().GetResult();

    static IShellItem? Create(string parsing)
    {
        Guid iid = IID_IShellItem;
        return SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out var item) >= 0 ? item : null;
    }

    /// <summary>フォルダーとして開ける項目の場所。ZIP なども開ける (Windows が中を見せられるもの)。</summary>
    static string? LocationOf(IShellItem item)
    {
        item.GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM | SFGAO_STREAM, out uint attributes);
        if ((attributes & SFGAO_FOLDER) == 0) return null;
        // ふつうのフォルダー (ZIP などのファイルではないもの) は、ふつうのパスで開く
        if ((attributes & SFGAO_STREAM) == 0 && GetPath(item) is { } fs && Directory.Exists(fs)) return Path.TrimEndingDirectorySeparator(fs);
        string? parsing = GetDisplayName(item, SIGDN_DESKTOPABSOLUTEPARSING);
        if (string.IsNullOrEmpty(parsing)) return null;
        if (parsing.Equals(ComputerParsing, StringComparison.OrdinalIgnoreCase)) return NavigationState.ComputerPath;
        if (parsing.Equals(RecycleBinParsingName, StringComparison.OrdinalIgnoreCase)) return NavigationState.RecycleBinPath;
        string path = Location(parsing);
        Remember(path, item);
        return path;
    }

    static void Remember(string path, IShellItem item)
    {
        string name = GetDisplayName(item, SIGDN_NORMALDISPLAY) ?? ToParsing(path);
        string address = GetDisplayName(item, SIGDN_DESKTOPABSOLUTEEDITING) ?? ToParsing(path);
        Locations[path] = new LocationInfo(name, address, ParentLocation(item));
    }

    /// <summary>上の場所。デスクトップ (名前空間の一番上) の直下なら PC へ戻す。</summary>
    static string? ParentLocation(IShellItem item)
    {
        if (item.GetParent(out var parent) < 0 || parent is null) return NavigationState.ComputerPath;
        try
        {
            if (parent.GetParent(out var grand) < 0 || grand is null) return NavigationState.ComputerPath;
            Marshal.ReleaseComObject(grand);
            parent.GetAttributes(SFGAO_FOLDER | SFGAO_STREAM, out uint attributes);
            if ((attributes & SFGAO_STREAM) == 0 && GetPath(parent) is { } fs && Directory.Exists(fs)) return Path.TrimEndingDirectorySeparator(fs);
            string? parsing = GetDisplayName(parent, SIGDN_DESKTOPABSOLUTEPARSING);
            if (string.IsNullOrEmpty(parsing) || parsing.Equals(ComputerParsing, StringComparison.OrdinalIgnoreCase)) return NavigationState.ComputerPath;
            string location = Location(parsing);
            if (!Locations.ContainsKey(location))
            {
                string name = GetDisplayName(parent, SIGDN_NORMALDISPLAY) ?? parsing;
                string address = GetDisplayName(parent, SIGDN_DESKTOPABSOLUTEEDITING) ?? parsing;
                Locations[location] = new LocationInfo(name, address, null);
            }
            return location;
        }
        finally
        {
            Marshal.ReleaseComObject(parent);
        }
    }

    /// <summary>上の場所を調べる (まだ分かっていないとき)。</summary>
    public static Task<string?> ParentAsync(string path) => StaWorker.Run(() =>
    {
        if (ParentOf(path) is { } known) return known;
        if (Create(ToParsing(path)) is not { } item) return null;
        try
        {
            Remember(path, item);
            return ParentOf(path);
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    });

    /// <summary>場所の中身を読む (STA のスレッドで読み、終わるまで待つ。裏のスレッドから呼ぶ)。</summary>
    public static List<ShellChild> List(string path, CancellationToken token) => StaWorker.Run(() =>
    {
        var item = Create(ToParsing(path)) ?? throw new DirectoryNotFoundException(path);
        IEnumShellItems? children = null;
        try
        {
            Remember(path, item);
            Guid bhid = BHID_EnumItems;
            Guid iid = IID_IEnumShellItems;
            int hr = item.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var enumPtr);
            if (hr < 0) throw new IOException($"開けませんでした (0x{hr:X8})");
            try
            {
                children = (IEnumShellItems)Marshal.GetObjectForIUnknown(enumPtr);
            }
            finally
            {
                Marshal.Release(enumPtr);
            }

            var list = new List<ShellChild>();
            while (list.Count < MaxItems && children.Next(1, out var child, out uint fetched) == 0 && fetched == 1)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (Describe(child) is { } described) list.Add(described);
                }
                finally
                {
                    Marshal.ReleaseComObject(child);
                }
            }
            return list;
        }
        finally
        {
            if (children is not null) Marshal.ReleaseComObject(children);
            Marshal.ReleaseComObject(item);
        }
    }).GetAwaiter().GetResult();

    static ShellChild? Describe(IShellItem child)
    {
        child.GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM | SFGAO_STREAM | SFGAO_HIDDEN, out uint attributes);
        // ZIP などは「フォルダーでもありファイルでもある」。一覧ではファイルとして出す
        bool folder = (attributes & SFGAO_FOLDER) != 0 && (attributes & SFGAO_STREAM) == 0;
        bool hidden = (attributes & SFGAO_HIDDEN) != 0;
        string? fs = GetPath(child);
        bool fileSystem = fs is not null && (folder ? Directory.Exists(fs) : true);
        string? parsing = GetDisplayName(child, SIGDN_DESKTOPABSOLUTEPARSING);
        if (!fileSystem && string.IsNullOrEmpty(parsing)) return null;

        var item2 = child as IShellItem2;
        string name = (folder ? null : GetString(item2, ref KeyFileName))
                      ?? GetDisplayName(child, SIGDN_NORMALDISPLAY) ?? parsing ?? fs!;
        string typeText = GetString(item2, ref KeyItemTypeText) ?? (folder ? "フォルダー" : "");
        long size = item2 is not null && item2.GetUInt64(ref KeySize, out ulong s) >= 0 ? (long)s : 0;
        DateTime modified = item2 is not null && item2.GetFileTime(ref KeyDateModified, out long ft) >= 0 && ft > 0
            ? DateTime.FromFileTime(ft) : DateTime.MinValue;

        string path;
        if (fileSystem) path = Path.TrimEndingDirectorySeparator(fs!);

        else if (parsing!.Equals(ComputerParsing, StringComparison.OrdinalIgnoreCase)) path = NavigationState.ComputerPath;
        else if (parsing.Equals(RecycleBinParsingName, StringComparison.OrdinalIgnoreCase)) path = NavigationState.RecycleBinPath;
        else path = Location(parsing);
        return new ShellChild(name, path, folder, fileSystem, hidden, size, modified, typeText);
    }

    static string? GetString(IShellItem2? item, ref PROPERTYKEY key)
    {
        if (item is null || item.GetString(ref key, out var ptr) < 0 || ptr == IntPtr.Zero) return null;
        try
        {
            string? value = Marshal.PtrToStringUni(ptr);
            return string.IsNullOrEmpty(value) ? null : value;
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    /// <summary>PC に出す、ドライブ文字のないデバイス (スマホ・カメラ・メディア サーバーなど)。</summary>
    static readonly System.Text.RegularExpressions.Regex DriveLetterName = new(@"\([A-Za-z]:\)\s*$");

    public static List<ShellChild> ListDevices(CancellationToken token)

    {
        try
        {
            // 「USB ドライブ (F:)」のようにドライブ文字のあるものは、ドライブとして別に出しているので除く
            return List(Location(ComputerParsing), token)
                .Where(c => c.IsFolder && !c.IsFileSystem && c.Path.Length > 0 && c.Name.Length > 0 && !DriveLetterName.IsMatch(c.Name))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Log(ex);
            return [];
        }
    }

    // ---- 開く・コピー ----

    /// <summary>シェルの項目 (スマホの中のファイルなど) を開く。Windows が一時的な場所へ写してから開く。</summary>
    public static Task<string?> OpenAsync(IntPtr owner, string path) => StaWorker.Run<string?>(() =>
    {
        int hr = Win32.SHParseDisplayName(ToParsing(path), IntPtr.Zero, out var pidl, 0, out _);
        if (hr < 0) return $"開けませんでした (0x{hr:X8})";
        try
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = SEE_MASK_INVOKEIDLIST | SEE_MASK_FLAG_NO_UI,
                hwnd = owner,
                lpIDList = pidl,
                nShow = 1, // SW_SHOWNORMAL
            };
            if (ShellExecuteEx(ref info)) return null;
            int error = Marshal.GetLastWin32Error();
            return error == 1223 ? null : $"開けませんでした ({new System.ComponentModel.Win32Exception(error).Message})";
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    });

    const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
    const uint SEE_MASK_FLAG_NO_UI = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIconOrMonitor;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    /// <summary>
    /// 項目をクリップボードへ (Explorer と同じ形。スマホの中のファイルなど、パスのないものもコピーでき、Explorer にも貼り付けられる)。
    /// UI スレッドで呼ぶ (クリップボードの中身は、このスレッドが持ち続ける)。
    /// </summary>
    public static string? SetClipboard(IReadOnlyList<string> paths)
    {
        var pidls = new IntPtr[paths.Count];
        IntPtr dataObject = IntPtr.Zero;
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                int hr = Win32.SHParseDisplayName(ToParsing(paths[i]), IntPtr.Zero, out pidls[i], 0, out _);
                if (hr < 0) return $"コピーできませんでした (0x{hr:X8})";
            }
            int result = Win32.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var items);
            if (result >= 0)
            {
                Guid bhid = Win32.BHID_DataObject;
                Guid iid = Win32.IID_IDataObject;
                result = items.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out dataObject);
                Marshal.ReleaseComObject(items);
            }
            if (result >= 0) result = OleSetClipboard(dataObject);
            return result >= 0 ? null : $"コピーできませんでした (0x{result:X8})";
        }
        finally
        {
            if (dataObject != IntPtr.Zero) Marshal.Release(dataObject);
            foreach (var pidl in pidls) if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    [DllImport("ole32.dll")]
    static extern int OleSetClipboard(IntPtr dataObject);
}
