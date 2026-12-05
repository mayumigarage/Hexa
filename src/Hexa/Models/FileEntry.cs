using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using Hexa.Native;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Hexa.Models;

/// <summary>
/// 一覧の 1 行 (ファイル・フォルダー・ドライブ)。表示の内容は作成後に変えない。
/// 「合計サイズ」の列 (ストレージ解析) だけは、計算が終わったものから後で埋まる。
/// </summary>
public sealed class FileEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsDrive { get; init; }
    /// <summary>隠し属性かシステム属性がある (Explorer と同じく薄く出す)。</summary>
    public bool IsHidden { get; init; }
    public FileKind Kind { get; init; }
    public string TypeText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string ModifiedText { get; init; } = "";

    /// <summary>ファイルの大きさ (フォルダーは 0)。ドライブは使用中の容量。</summary>
    public long Length { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public string CreatedText { get; init; } = "";
    /// <summary>属性 (Explorer の「属性」列と同じ R H S A などの文字)。</summary>
    public string AttributesText { get; init; } = "";
    /// <summary>ドライブの全容量 (ドライブ以外は 0)。</summary>
    public long Capacity { get; init; }
    public DateTime Accessed { get; init; }
    public string AccessedText { get; init; } = "";
    /// <summary>拡張子 (点なし。フォルダーは空)。</summary>
    public string ExtensionText { get; init; } = "";

    /// <summary>ドライブの容量の棒 (アイコン表示) を出すか。</summary>
    public Microsoft.UI.Xaml.Visibility DriveBarVisibility =>
        IsDrive && Capacity > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>カラム表示で、中へ進めるもの (フォルダー・ドライブ) に右向きの矢印を出す。</summary>
    public Microsoft.UI.Xaml.Visibility ChevronVisibility =>
        IsDirectory && !IsRecycled ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>空きが 1 割を切ったドライブ (棒を赤くする)。</summary>
    public bool IsNearlyFull => IsDrive && Capacity > 0 && Length > Capacity * 0.9;

    /// <summary>
    /// ファイル システムにない項目 (スマホの中のファイル、ZIP の中など)。FullPath は ShellFolders.Prefix + シェルのパース名。
    /// 開く・コピー・名前の変更・削除・プロパティは Windows のシェルに任せる。
    /// </summary>
    public bool IsShellItem { get; init; }
    /// <summary>PC に出す、ドライブ文字のないデバイス (スマホ・カメラなど)。</summary>
    public bool IsDevice { get; init; }

    /// <summary>ごみ箱の中の項目。FullPath はごみ箱の中の実体 ($R…) のパス、Name は元の名前。</summary>
    public bool IsRecycled { get; init; }
    /// <summary>ごみ箱の項目の元の場所 (フォルダー)。</summary>
    public string OriginalLocation { get; init; } = "";
    public DateTime Deleted { get; init; }
    public string DeletedText { get; init; } = "";

    (string Glyph, Color Color)? _fileIcon;
    /// <summary>ファイルの記号と色 (拡張子ごとの違いを含む)。</summary>
    (string Glyph, Color Color) FileIcon => _fileIcon ??= FileKinds.IconFor(Path.GetExtension(Name), Kind);

    public string Glyph => IsDrive ? FileKinds.DriveGlyph : IsDevice ? "" : IsDirectory ? FileKinds.FolderGlyph : FileIcon.Glyph;
    public Color IconColor => IsDrive || IsDevice ? FileKinds.DriveColor : IsDirectory ? FileKinds.FolderColor
        : Services.SettingsStore.Current.ColorIcons ? FileIcon.Color : FileKinds.PlainFileColor;

    /// <summary>中アイコン以上で、記号の上に重ねる拡張子の札 (「PNG」など)。</summary>
    public string BadgeText => IsDirectory || IsDrive || IsDevice ? "" : FileKinds.BadgeText(Path.GetExtension(Name));
    public Microsoft.UI.Xaml.Visibility BadgeVisibility =>
        BadgeText.Length > 0 && Services.SettingsStore.Current.ShowExtensionBadges ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    /// <summary>札の地の色 (アイコンの色)。文字は白か黒の読みやすい方。</summary>
    public Color BadgeColor => IconColor;
    public Color BadgeTextColor => IconColor.R * 0.299 + IconColor.G * 0.587 + IconColor.B * 0.114 > 170
        ? Windows.UI.Color.FromArgb(255, 0x1A, 0x1A, 0x1A) : Windows.UI.Color.FromArgb(255, 255, 255, 255);

    // ---- 縮小画像 (アイコン表示) ----

    ImageSource? _thumbnail;

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            Notify(nameof(Thumbnail));
            Notify(nameof(GlyphOpacity));
            Notify(nameof(SmallIcon));
            Notify(nameof(SmallGlyphOpacity));
        }
    }

    /// <summary>
    /// 自分のアイコンで見分けるファイル (ショートカット・アプリ・アイコン)。
    /// 詳細表示や小アイコンでも、Hexa の記号ではなく Windows のアイコンを出す。
    /// </summary>
    public bool UsesShellIcon => !IsDirectory && !IsDrive && !IsDevice && !IsShellItem
        && (Kind is FileKind.Shortcut || ExtensionText.ToLowerInvariant() is "exe" or "msi" or "com" or "scr" or "appx" or "msix" or "appref-ms" or "ico");

    /// <summary>詳細表示・小アイコンで出す絵 (UsesShellIcon のものだけ)。</summary>
    public ImageSource? SmallIcon => UsesShellIcon ? _thumbnail : null;
    public double SmallGlyphOpacity => SmallIcon is null ? 1 : 0;

    /// <summary>縮小画像が出たら、下のアイコンは隠す。</summary>
    public double GlyphOpacity => _thumbnail is null ? 1 : 0;

    /// <summary>読み込みを始めた縮小画像の大きさ (px)。</summary>
    public uint ThumbnailSize { get; set; }

    // ---- 合計サイズ (ストレージ解析) ----

    long? _totalSize;
    double _sizeRatio;
    bool _totalPending;

    /// <summary>フォルダーの中身すべての合計。ファイルは自身の大きさ。未計算なら null。</summary>
    public long? TotalSize
    {
        get => _totalSize;
        set
        {
            if (_totalSize == value) return;
            _totalSize = value;
            Notify(nameof(TotalSize));
            Notify(nameof(TotalSizeText));
        }
    }

    /// <summary>同じ一覧の中で一番大きいものに対する割合 (0〜100)。ドライブは使用率。</summary>
    public double SizeRatio
    {
        get => _sizeRatio;
        set
        {
            if (Math.Abs(_sizeRatio - value) < 0.01) return;
            _sizeRatio = value;
            Notify(nameof(SizeRatio));
        }
    }

    /// <summary>計算待ち・計算中。</summary>
    public bool TotalPending
    {
        get => _totalPending;
        set
        {
            if (_totalPending == value) return;
            _totalPending = value;
            Notify(nameof(TotalSizeText));
        }
    }

    public string TotalSizeText =>
        TotalSize is long size
            ? IsDrive && Capacity > 0 ? $"{FormatBytes(size)} / {FormatBytes(Capacity)}" : FormatBytes(size)
            : TotalPending ? "計算中…" : "";

    // ---- 画像の大きさ・撮影日時・長さ (Windows のプロパティ。見える行の分だけ後から読む) ----

    /// <summary>プロパティを読み始めたか。</summary>
    public bool PropertiesRequested { get; set; }
    public bool PropertiesLoaded { get; private set; }
    public uint ImageWidth { get; private set; }
    public uint ImageHeight { get; private set; }
    public DateTime? DateTaken { get; private set; }
    /// <summary>動画・音声の長さ。</summary>
    public TimeSpan? Duration { get; private set; }

    public string DimensionsText => ImageWidth > 0 && ImageHeight > 0 ? $"{ImageWidth} × {ImageHeight}" : "";
    public string DateTakenText => DateTaken is { } d ? d.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) : "";
    public string DurationText => Duration is { } t
        ? t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture)
        : "";

    public void SetProperties(uint width, uint height, DateTime? taken, TimeSpan? duration)
    {
        ImageWidth = width;
        ImageHeight = height;
        DateTaken = taken;
        Duration = duration;
        PropertiesLoaded = true;
        Notify(nameof(PropertiesLoaded));
    }

    /// <summary>一覧に出す内容 (と並べ替えに使う値) が同じか。同じなら、読み直しても前の項目を使い続ける。</summary>
    public bool SameContent(FileEntry other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal)
        && FullPath == other.FullPath
        && IsDirectory == other.IsDirectory && IsDrive == other.IsDrive && IsHidden == other.IsHidden && IsRecycled == other.IsRecycled
        && Length == other.Length && Capacity == other.Capacity
        && Modified == other.Modified && Created == other.Created
        && AttributesText == other.AttributesText && SizeText == other.SizeText && TypeText == other.TypeText
        && OriginalLocation == other.OriginalLocation && Deleted == other.Deleted && IsShellItem == other.IsShellItem;


    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>画面読み上げ (UI オートメーション) で使われる名前。</summary>
    public override string ToString() => Name;

    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---- 作成 ----

    /// <summary>location を渡すと、その場所を「フォルダー」の列に出す (サブフォルダーまで探した結果)。</summary>
    public static FileEntry FromInfo(FileSystemInfo info, string? location = null)
    {
        bool isDir = (info.Attributes & FileAttributes.Directory) != 0;
        long length = isDir ? 0 : ((FileInfo)info).Length;
        var kind = isDir ? FileKind.Other : FileKinds.FromPath(info.Name);
        var entry = new FileEntry
        {
            Name = info.Name,
            FullPath = info.FullName,
            IsDirectory = isDir,
            IsHidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0,
            Kind = kind,
            TypeText = isDir ? "ファイル フォルダー" : ShellTypeName(info.Extension),
            SizeText = isDir ? "" : FormatKilobytes(length),
            ModifiedText = info.LastWriteTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            Length = length,
            Modified = info.LastWriteTime,
            Created = info.CreationTime,
            CreatedText = info.CreationTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            Accessed = info.LastAccessTime,
            AccessedText = info.LastAccessTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            ExtensionText = isDir ? "" : info.Extension.TrimStart('.'),
            AttributesText = AttributeLetters(info.Attributes),
            OriginalLocation = location ?? "",
        };
        if (!isDir) entry._totalSize = length;
        return entry;
    }

    public static FileEntry FromRecycled(Services.RecycledItem item)
    {
        var entry = new FileEntry
        {
            Name = item.Name,
            FullPath = item.Path,
            IsDirectory = item.IsFolder,
            IsRecycled = true,
            Kind = item.IsFolder ? FileKind.Other : FileKinds.FromPath(item.Name),
            TypeText = item.IsFolder ? "ファイル フォルダー" : ShellTypeName(System.IO.Path.GetExtension(item.Name)),
            SizeText = FormatKilobytes(item.Size),
            Length = item.Size,
            // 更新日時の列・グループ化には、削除した日時を使う
            Modified = item.Deleted,
            ModifiedText = item.Deleted.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            OriginalLocation = item.OriginalFolder,
            Deleted = item.Deleted,
            DeletedText = item.Deleted.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
        };
        entry._totalSize = item.Size;
        return entry;
    }

    /// <summary>シェルの場所 (ライブラリ・スマホ・ZIP の中など) の項目。</summary>
    public static FileEntry FromShell(Services.ShellChild child)
    {
        bool isDir = child.IsFolder;
        var entry = new FileEntry
        {
            Name = child.Name,
            FullPath = child.Path,
            IsDirectory = isDir,
            IsShellItem = !child.IsFileSystem,
            IsHidden = child.IsHidden,
            Kind = isDir ? FileKind.Other : FileKinds.FromPath(child.Name),
            TypeText = child.TypeText.Length > 0 ? child.TypeText : isDir ? "フォルダー" : ShellTypeName(System.IO.Path.GetExtension(child.Name)),
            SizeText = isDir || child.Size == 0 && child.Modified == DateTime.MinValue ? "" : FormatKilobytes(child.Size),
            Length = isDir ? 0 : child.Size,
            Modified = child.Modified,
            ModifiedText = child.Modified == DateTime.MinValue ? "" : child.Modified.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            ExtensionText = isDir ? "" : System.IO.Path.GetExtension(child.Name).TrimStart('.'),
        };
        if (!isDir) entry._totalSize = child.Size;
        return entry;
    }

    /// <summary>PC に出す、ドライブ文字のないデバイス (スマホ・カメラなど)。</summary>
    public static FileEntry FromDevice(Services.ShellChild child) => new()
    {
        Name = child.Name,
        FullPath = child.Path,
        IsDirectory = true,
        IsShellItem = true,
        IsDevice = true,
        TypeText = child.TypeText.Length > 0 ? child.TypeText : "デバイス",
    };

    /// <summary>queryDetails が false なら、ドライブに問い合わせず (ラベル・容量なし) すぐに作る。</summary>
    public static FileEntry FromDrive(DriveInfo drive, bool queryDetails = true)
    {
        string label = "";
        string sizeText = "";
        long total = 0, used = 0;
        bool ready = false;
        try
        {
            if (queryDetails && drive.IsReady)
            {
                label = drive.VolumeLabel;
                total = drive.TotalSize;
                used = total - drive.TotalFreeSpace;
                ready = true;
                sizeText = $"空き {FormatBytes(drive.AvailableFreeSpace)} / {FormatBytes(total)}";
            }
        }
        catch (Exception)
        {
            // 接続が切れたネットワーク ドライブなどは、名前だけ出す
        }

        string typeText = drive.DriveType switch
        {
            DriveType.Fixed => "ローカル ディスク",
            DriveType.Removable => "リムーバブル ディスク",
            DriveType.Network => "ネットワーク ドライブ",
            DriveType.CDRom => "DVD ドライブ",
            _ => "ドライブ",
        };
        if (string.IsNullOrWhiteSpace(label)) label = typeText;

        var entry = new FileEntry
        {
            Name = $"{label} ({drive.Name.TrimEnd('\\')})",
            FullPath = drive.Name,
            IsDirectory = true,
            IsDrive = true,
            TypeText = typeText,
            SizeText = sizeText,
            Length = used,
            Capacity = total,
        };
        if (ready)
        {
            entry._totalSize = used;
            entry._sizeRatio = total > 0 ? used * 100.0 / total : 0;
        }
        return entry;
    }

    // ---- 表示用の整形 ----

    static string AttributeLetters(FileAttributes a)
    {
        var text = new System.Text.StringBuilder(6);
        if ((a & FileAttributes.ReadOnly) != 0) text.Append('R');
        if ((a & FileAttributes.Hidden) != 0) text.Append('H');
        if ((a & FileAttributes.System) != 0) text.Append('S');
        if ((a & FileAttributes.Archive) != 0) text.Append('A');
        if ((a & FileAttributes.Compressed) != 0) text.Append('C');
        if ((a & FileAttributes.Encrypted) != 0) text.Append('E');
        return text.ToString();
    }

    static readonly ConcurrentDictionary<string, string> TypeNameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>拡張子から Explorer と同じ種類名 (「テキスト ドキュメント」など) を得る。ディスクには触らない。</summary>
    internal static string ShellTypeName(string extension)
    {
        return TypeNameCache.GetOrAdd(extension, ext =>
        {
            try
            {
                var info = new Win32.SHFILEINFO();
                var result = Win32.SHGetFileInfo("x" + ext, Win32.FILE_ATTRIBUTE_NORMAL, ref info,
                    (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.SHFILEINFO>(),
                    Win32.SHGFI_TYPENAME | Win32.SHGFI_USEFILEATTRIBUTES);
                if (result != IntPtr.Zero && !string.IsNullOrEmpty(info.szTypeName)) return info.szTypeName;
            }
            catch { }
            return ext.Length > 1 ? $"{ext[1..].ToUpperInvariant()} ファイル" : "ファイル";
        });
    }

    /// <summary>Explorer と同じく KB 単位 (切り上げ) で表す。</summary>
    public static string FormatKilobytes(long bytes)
    {
        long kb = (bytes + 1023) / 1024;
        return kb.ToString("#,0", CultureInfo.InvariantCulture) + " KB";
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(unit == 0 ? "0" : value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}

/// <summary>一覧の列 (並べ替えの基準にもなる)。設定に数で保存するので、足すときは後ろに足す。</summary>
public enum SortColumn { Name, Modified, Type, Size, TotalSize, Created, Attributes, OriginalLocation, Deleted, Accessed, Extension, Dimensions, DateTaken, Duration }

/// <summary>フォルダーを先に、名前は自然順で並べる。合計サイズ順だけは、フォルダーとファイルを混ぜて大きい順にする。</summary>
public sealed class FileEntryComparer(SortColumn column, bool descending) : IComparer<FileEntry>
{
    public static readonly FileEntryComparer Instance = new(SortColumn.Name, false);

    public int Compare(FileEntry? x, FileEntry? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (column != SortColumn.TotalSize && x.IsDirectory != y.IsDirectory && Services.SettingsStore.Current.FoldersFirst)
        {
            return x.IsDirectory ? -1 : 1;
        }

        int result = column switch
        {
            SortColumn.Modified => x.Modified.CompareTo(y.Modified),
            SortColumn.Created => x.Created.CompareTo(y.Created),
            SortColumn.Attributes => string.CompareOrdinal(x.AttributesText, y.AttributesText),
            SortColumn.OriginalLocation => Win32.StrCmpLogicalW(x.OriginalLocation, y.OriginalLocation),
            SortColumn.Deleted => x.Deleted.CompareTo(y.Deleted),
            SortColumn.Type => string.Compare(x.TypeText, y.TypeText, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => x.Length.CompareTo(y.Length),
            SortColumn.TotalSize => (x.TotalSize ?? -1).CompareTo(y.TotalSize ?? -1),
            SortColumn.Accessed => x.Accessed.CompareTo(y.Accessed),
            SortColumn.Extension => string.Compare(x.ExtensionText, y.ExtensionText, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Dimensions => ((long)x.ImageWidth * x.ImageHeight).CompareTo((long)y.ImageWidth * y.ImageHeight),
            SortColumn.DateTaken => (x.DateTaken ?? DateTime.MinValue).CompareTo(y.DateTaken ?? DateTime.MinValue),
            SortColumn.Duration => (x.Duration ?? TimeSpan.MinValue).CompareTo(y.Duration ?? TimeSpan.MinValue),
            _ => 0,
        };
        if (descending) result = -result;
        if (result == 0) result = Win32.StrCmpLogicalW(x.Name, y.Name);
        return result;
    }
}
