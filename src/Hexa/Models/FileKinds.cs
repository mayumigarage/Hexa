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
    public static readonly Color FolderColor = Rgb(0xE8, 0xB3, 0x3C);
    public static readonly Color DriveColor = Rgb(0x60, 0x9C, 0xD8);
    public static readonly Color FileColor = Rgb(0x9A, 0x9A, 0x9A);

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

    public static string Glyph(FileKind kind) => kind switch
    {
        FileKind.Image => "",
        FileKind.Video => "",
        FileKind.Audio => "",
        FileKind.Archive => "",
        FileKind.Pdf => "",
        FileKind.Code => "",
        FileKind.Executable => "",
        FileKind.Font => "",
        FileKind.DiskImage => "",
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

    public static Color Rgb(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
}
