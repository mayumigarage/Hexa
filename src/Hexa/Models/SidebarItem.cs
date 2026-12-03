using Hexa.Native;
using Windows.UI;

namespace Hexa.Models;

/// <summary>左側の一覧 (クイック アクセス・ピン留め・ドライブ) の 1 項目。アイコンの色で見分けられるようにする。</summary>
public sealed class SidebarItem
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string Glyph { get; init; }
    public Color Color { get; init; } = FileKinds.FolderColor;

    /// <summary>画面読み上げ (UI オートメーション) で使われる名前。</summary>
    public override string ToString() => Name;

    static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static List<SidebarItem> QuickAccess()
    {
        var items = new List<SidebarItem>();
        void Add(string name, string? path, string glyph, Color color)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                items.Add(new SidebarItem { Name = name, Path = path, Glyph = glyph, Color = color });
        }

        Add("デスクトップ", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "", FileKinds.Rgb(0x3D, 0x8F, 0xE0));
        Add("ダウンロード", KnownFolder(DownloadsFolderId), "", FileKinds.Rgb(0x2F, 0xA3, 0x6B));
        Add("ドキュメント", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "", FileKinds.Rgb(0x6E, 0x7B, 0xE0));
        Add("ピクチャ", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "", FileKinds.Color(FileKind.Image));
        Add("ミュージック", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "", FileKinds.Color(FileKind.Audio));
        Add("ビデオ", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "", FileKinds.Color(FileKind.Video));
        Add("ホーム", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "", FileKinds.Rgb(0xC9, 0x8B, 0x2E));
        return items;
    }

    public static SidebarItem Pinned(string path)
    {
        string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(name)) name = path;
        return new SidebarItem { Name = name, Path = path, Glyph = "", Color = FileKinds.FolderColor };
    }

    public static SidebarItem Drive(FileEntry drive) =>
        new() { Name = drive.Name, Path = drive.FullPath, Glyph = FileKinds.DriveGlyph, Color = FileKinds.DriveColor };

    static string? KnownFolder(Guid id)
    {
        if (Win32.SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var ptr) != 0) return null;
        try
        {
            return System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr);
        }
    }
}
