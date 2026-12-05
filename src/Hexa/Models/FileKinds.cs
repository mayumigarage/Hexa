using Windows.UI;

namespace Hexa.Models;

/// <summary>拡張子から分ける、ファイルの大まかな種類。アイコンの形と色、プレビューの方法、変換の対象を決める。</summary>
public enum FileKind
{
    Other,
    Image,
    Video,
    Audio,
    Archive,
    Word,
    Spreadsheet,
    Presentation,
    Pdf,
    Text,
    Code,
    Executable,
    Font,
    DiskImage,
    Shortcut,
}

public static class FileKinds
{
    public static readonly Color DefaultFolderColor = Rgb(0xE8, 0xB3, 0x3C);
    /// <summary>フォルダーの色。自分で作った配色で変えられる。</summary>
    public static Color FolderColor => Services.ThemeService.Current.Folder ?? DefaultFolderColor;
    /// <summary>「アイコンの色付け」を切ったときのファイルの色。</summary>
    public static readonly Color PlainFileColor = Rgb(0x8A, 0x8F, 0x98);
    public static readonly Color DriveColor = Rgb(0x60, 0x9C, 0xD8);
    public static readonly Color FileColor = Rgb(0x9A, 0x9A, 0x9A);
    public static readonly Color RecycleBinColor = Rgb(0x8F, 0xA8, 0xBF);
    public const string RecycleBinGlyph = "";

    public const string FolderGlyph = "";
    public const string DriveGlyph = "";
    public const string FileGlyph = "";

    static readonly Dictionary<string, FileKind> ByExtension = Build();

    static Dictionary<string, FileKind> Build()
    {
        var map = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        void Add(FileKind kind, string extensions)
        {
            foreach (var ext in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries)) map["." + ext] = kind;
        }

        Add(FileKind.Image, "png jpg jpeg jpe jfif gif bmp dib ico tif tiff webp heic heif avif jxr wdp svg psd raw cr2 cr3 nef arw dng");
        Add(FileKind.Video, "mp4 m4v mov mkv webm avi wmv flv mpg mpeg ts m2ts mts 3gp ogv");
        Add(FileKind.Audio, "mp3 m4a aac wav flac ogg oga opus wma aiff aif mid midi");
        Add(FileKind.Archive, "zip 7z rar tar gz tgz bz2 tbz tbz2 xz txz zst tzst lzma lz cab lzh lha arj wim cpio rpm deb z 001");
        Add(FileKind.Word, "doc docx docm dot dotx rtf odt");
        Add(FileKind.Spreadsheet, "xls xlsx xlsm xlsb xlt xltx ods csv tsv");
        Add(FileKind.Presentation, "ppt pptx pptm pot potx odp key");
        Add(FileKind.Pdf, "pdf");
        Add(FileKind.Text, "txt md markdown log ini cfg conf config env gitignore gitattributes editorconfig");
        Add(FileKind.Code, "cs csx vb fs xaml csproj vbproj fsproj sln slnx props targets js mjs cjs ts tsx jsx json jsonc " +
                           "html htm css scss sass less xml xsd yml yaml toml py pyw rb php java kt kts go rs c h cpp cc cxx hpp hh " +
                           "swift m mm dart lua pl r sql sh bash zsh ps1 psm1 psd1 bat cmd vue svelte gradle cmake makefile dockerfile");
        Add(FileKind.Executable, "exe msi msix appx appxbundle msixbundle com scr dll sys");
        Add(FileKind.Font, "ttf otf ttc woff woff2 fon");
        Add(FileKind.DiskImage, "iso img vhd vhdx vmdk");
        Add(FileKind.Shortcut, "lnk url");
        return map;
    }

    public static FileKind FromPath(string path)
    {
        string ext = Path.GetExtension(path);
        if (ext.Length == 0) return FileKind.Other;
        return ByExtension.TryGetValue(ext, out var kind) ? kind : FileKind.Other;
    }

    /// <summary>種類ごとの既定の記号 (Segoe Fluent Icons)。拡張子ごとの細かい違いは IconFor。</summary>
    public static string Glyph(FileKind kind) => kind switch
    {
        FileKind.Image => "",
        FileKind.Video => "",
        FileKind.Audio => "",
        FileKind.Archive => "",
        FileKind.Word => "",
        FileKind.Spreadsheet => "",
        FileKind.Presentation => "",
        FileKind.Pdf => "",
        FileKind.Text => "",
        FileKind.Code => "",
        FileKind.Executable => "",
        FileKind.Font => "",
        FileKind.DiskImage => "",
        FileKind.Shortcut => "",
        _ => FileGlyph,
    };

    public static Color Color(FileKind kind) => kind switch
    {
        FileKind.Image => Rgb(0x19, 0xA7, 0xB8),
        FileKind.Video => Rgb(0xE5, 0x68, 0x3A),
        FileKind.Audio => Rgb(0xD2, 0x52, 0xA7),
        FileKind.Archive => Rgb(0x8B, 0x6C, 0xD9),
        FileKind.Word => Rgb(0x2F, 0x7B, 0xD8),
        FileKind.Spreadsheet => Rgb(0x23, 0x9A, 0x57),
        FileKind.Presentation => Rgb(0xD2, 0x47, 0x26),
        FileKind.Pdf => Rgb(0xD3, 0x3A, 0x3A),
        FileKind.Text => Rgb(0x8C, 0x9A, 0xAB),
        FileKind.Code => Rgb(0x6E, 0x8B, 0xFF),
        FileKind.Executable => Rgb(0x7A, 0x8C, 0xA8),
        FileKind.Font => Rgb(0xB0, 0x84, 0x4A),
        FileKind.DiskImage => Rgb(0x6D, 0x8B, 0x9E),
        FileKind.Shortcut => Rgb(0x3D, 0x9B, 0xE9),
        _ => FileColor,
    };

    // ---- 拡張子ごとのアイコン (同じ種類の中でも見分けられるように、記号や色を変える) ----

    /// <summary>拡張子ごとの記号と色。null の項目は種類の既定を使う。</summary>
    static readonly Dictionary<string, (string? Glyph, Color? Color)> ByExtensionIcon = BuildIcons();

    static Dictionary<string, (string? Glyph, Color? Color)> BuildIcons()
    {
        var map = new Dictionary<string, (string? Glyph, Color? Color)>(StringComparer.OrdinalIgnoreCase);
        void Add(string? glyph, Color? color, string extensions)
        {
            foreach (var ext in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries)) map["." + ext] = (glyph, color);
        }

        // 画像: カメラの RAW、デザイン (レイヤーのあるもの)、ベクター、アイコン
        Add("", Rgb(0x15, 0x8C, 0x9A), "raw cr2 cr3 nef arw dng orf rw2 raf");
        Add("", Rgb(0x31, 0x6D, 0xC9), "psd psb xcf kra clip");
        Add("", Rgb(0xE0, 0x8A, 0x1E), "svg ai eps");
        Add(null, Rgb(0x2B, 0xB6, 0x8C), "gif webp avif");
        Add(null, Rgb(0x1E, 0x90, 0xC8), "heic heif");

        // 動画・音声
        Add("", Rgb(0xC9, 0x7B, 0x2E), "srt vtt ass ssa sub sbv");
        Add(null, Rgb(0xC9, 0x46, 0x2B), "mkv webm");
        Add("", Rgb(0xB0, 0x4A, 0xC9), "mid midi");
        Add(null, Rgb(0x9B, 0x4F, 0xD0), "flac wav aiff aif");

        // 書庫
        Add(null, Rgb(0x6A, 0x52, 0xC4), "7z");
        Add(null, Rgb(0xA0, 0x5A, 0xC8), "rar");
        Add(null, Rgb(0x8E, 0x76, 0x5A), "tar gz tgz bz2 tbz tbz2 xz txz zst tzst lzma lz");

        // 文書
        Add("", Rgb(0x51, 0x6B, 0x8A), "md markdown");
        Add("", Rgb(0x7D, 0x8A, 0x6A), "log");
        Add("", Rgb(0x7A, 0x84, 0x95), "ini cfg conf config env editorconfig gitignore gitattributes reg inf");
        Add("", Rgb(0x2F, 0x7B, 0xD8), "rtf odt");
        Add("", Rgb(0x3E, 0x9E, 0x6E), "csv tsv");
        Add("", Rgb(0xA8, 0x6B, 0x3C), "epub mobi azw azw3 fb2 djvu cbz cbr");
        Add("", Rgb(0x2D, 0x8C, 0xC9), "eml msg mbox");
        Add("", Rgb(0xD1, 0x4B, 0x5A), "ics vcs");
        Add("", Rgb(0x3A, 0x9E, 0x86), "vcf");

        // コード: 言語ごとの色
        Add(null, Rgb(0x9B, 0x4F, 0x96), "cs csx");
        Add(null, Rgb(0x94, 0x5D, 0xB8), "vb fs");
        Add(null, Rgb(0xD8, 0xB4, 0x1E), "js mjs cjs jsx");
        Add(null, Rgb(0x31, 0x78, 0xC6), "ts tsx");
        Add(null, Rgb(0x37, 0x76, 0xAB), "py pyw ipynb");
        Add(null, Rgb(0xB0, 0x72, 0x19), "java kt kts gradle");
        Add(null, Rgb(0x00, 0xAD, 0xD8), "go");
        Add(null, Rgb(0xCE, 0x42, 0x2B), "rs");
        Add(null, Rgb(0x65, 0x9A, 0xD2), "c h cpp cc cxx hpp hh");
        Add(null, Rgb(0x77, 0x7B, 0xB4), "php");
        Add(null, Rgb(0xCC, 0x34, 0x2D), "rb");
        Add(null, Rgb(0xF0, 0x51, 0x38), "swift");
        Add(null, Rgb(0x41, 0xB8, 0x83), "vue");
        Add(null, Rgb(0xFF, 0x3E, 0x00), "svelte");
        Add(null, Rgb(0x00, 0x7A, 0xCC), "lua dart");
        Add("", Rgb(0xE3, 0x4F, 0x26), "html htm xhtml");
        Add("", Rgb(0x29, 0x65, 0xF1), "css scss sass less");
        Add("", Rgb(0xCB, 0x9A, 0x2E), "json jsonc json5 yml yaml toml xml xsd");
        Add("", Rgb(0x7E, 0x8C, 0xA3), "sh bash zsh bat cmd");
        Add("", Rgb(0x01, 0x7A, 0xD4), "ps1 psm1 psd1");
        Add("", Rgb(0x68, 0x4C, 0xC0), "csproj vbproj fsproj sln slnx props targets cmake makefile dockerfile");
        Add("", Rgb(0xE3, 0x8D, 0x1C), "sql");

        // データベース・3D・証明書と鍵・バックアップ
        Add("", Rgb(0x4F, 0x7C, 0xAC), "db sqlite sqlite3 mdb accdb dbf");
        Add("", Rgb(0xE0, 0x7A, 0x5F), "obj fbx stl 3mf glb gltf blend dae ply 3ds max");
        Add("", Rgb(0xC6, 0x9B, 0x1B), "pem cer crt der pfx p12 key pub gpg asc sig ppk");
        Add("", Rgb(0x8A, 0x8F, 0x98), "bak old tmp temp swp");
        Add("", Rgb(0x3F, 0xA3, 0x4D), "gpx kml kmz geojson");
        Add("", Rgb(0x3A, 0x8D, 0xDE), "torrent crdownload part");

        // アプリ: インストーラー・ライブラリ
        Add("", Rgb(0x4C, 0x8B, 0xD6), "msi msix appx appxbundle msixbundle");
        Add("", Rgb(0x6F, 0x7F, 0x99), "dll sys ocx drv");
        Add("", Rgb(0x6D, 0x8B, 0x9E), "vhd vhdx vmdk");
        return map;
    }

    /// <summary>ファイルのアイコンの記号と色 (拡張子ごとの違いを含む)。extension は「.png」の形。</summary>
    public static (string Glyph, Color Color) IconFor(string extension, FileKind kind)
    {
        string glyph = Glyph(kind);
        Color color = Color(kind);
        if (extension.Length > 0 && ByExtensionIcon.TryGetValue(extension, out var icon))
        {
            glyph = icon.Glyph ?? glyph;
            color = icon.Color ?? color;
        }
        return (glyph, color);
    }

    /// <summary>アイコンの上に出す拡張子の札 (5 文字まで。長いものと拡張子のないものは出さない)。</summary>
    public static string BadgeText(string extension)
    {
        string ext = extension.TrimStart('.');
        return ext.Length is > 0 and <= 5 ? ext.ToUpperInvariant() : "";
    }

    public static Color Rgb(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
}
