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

    /// <summary>自分で変える前のアイコン (「既定に戻す」の見本)。</summary>
    public string DefaultGlyph { get; init; } = "";
    public Color DefaultColor { get; init; } = FileKinds.FolderColor;
    /// <summary>アイコンを自分で変えてある。</summary>
    public bool IsCustomized { get; init; }

    /// <summary>設定 (SidebarIcons) で変えたアイコンを当てたものを返す。</summary>
    public SidebarItem WithCustomIcon()
    {
        var icon = Services.SettingsStore.Current.SidebarIcons.GetValueOrDefault(Path);
        string glyph = icon?.Glyph is { Length: > 0 } g ? g : Glyph;
        Color color = icon?.Color is { Length: > 0 } c ? Services.ThemeService.ParseColor(c, Color) : Color;
        return new SidebarItem
        {
            Name = Name,
            Path = Path,
            Glyph = glyph,
            Color = color,
            DefaultGlyph = Glyph,
            DefaultColor = Color,
            IsCustomized = icon is not null,
            UsedRatio = UsedRatio,
            CapacityText = CapacityText,
            IsNearlyFull = IsNearlyFull,
        };
    }

    /// <summary>ツールチップ。ふつうはパス、ごみ箱など特別な場所は名前。</summary>
    public string ToolTip => System.IO.Path.IsPathFullyQualified(Path) ? Path : Name;

    /// <summary>アイコンだけのとき (サイドバーを閉じたとき) のツールチップ。名前と、ドライブなら容量も。</summary>
    public string RailToolTip => CapacityText.Length > 0 ? $"{Name}\n{CapacityText}" : Name;

    // ---- ドライブの容量 (いつも出す) ----
    /// <summary>使っている割合 (0〜100)。</summary>
    public double UsedRatio { get; init; }
    /// <summary>「空き 120 GB / 476 GB」。容量の分からないドライブは空。</summary>
    public string CapacityText { get; init; } = "";
    public bool IsNearlyFull { get; init; }
    public Microsoft.UI.Xaml.Visibility CapacityVisibility =>
        CapacityText.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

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
        items.Add(new SidebarItem
        {
            Name = Services.NavigationState.RecycleBinName,
            Path = Services.NavigationState.RecycleBinPath,
            Glyph = FileKinds.RecycleBinGlyph,
            Color = FileKinds.RecycleBinColor,
        });
        // Explorer の左側にある、パスのない場所 (シェルの場所として開く)
        items.Add(new SidebarItem { Name = "ギャラリー", Path = Services.ShellFolders.Location(Services.ShellFolders.GalleryParsing), Glyph = "", Color = FileKinds.Color(FileKind.Image) });
        items.Add(new SidebarItem { Name = "ライブラリ", Path = Services.ShellFolders.Location(Services.ShellFolders.LibrariesParsing), Glyph = "", Color = FileKinds.Rgb(0x8A, 0x6F, 0xD6) });
        items.Add(new SidebarItem { Name = "ネットワーク", Path = Services.ShellFolders.Location(Services.ShellFolders.NetworkParsing), Glyph = "", Color = FileKinds.Rgb(0x3A, 0x9E, 0xB5) });
        return items.Select(i => i.WithCustomIcon()).ToList();
    }

    public static SidebarItem Pinned(string path)
    {
        string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(name)) name = path;
        return new SidebarItem { Name = name, Path = path, Glyph = "", Color = FileKinds.FolderColor }.WithCustomIcon();
    }

    /// <summary>Explorer の「PC」(ドライブ一覧)。</summary>
    public static SidebarItem Computer() =>
        new SidebarItem { Name = "PC", Path = Services.NavigationState.ComputerPath, Glyph = "\uE977", Color = FileKinds.DriveColor }.WithCustomIcon();

    public static SidebarItem Drive(FileEntry drive) => new SidebarItem
    {
        Name = drive.Name,
        Path = drive.FullPath,
        Glyph = FileKinds.DriveGlyph,
        Color = FileKinds.DriveColor,
        UsedRatio = drive.Capacity > 0 ? drive.Length * 100.0 / drive.Capacity : 0,
        CapacityText = drive.Capacity > 0 ? drive.SizeText : "",
        IsNearlyFull = drive.IsNearlyFull,
    }.WithCustomIcon();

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
