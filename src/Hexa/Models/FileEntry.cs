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
    public FileKind Kind { get; init; }
    public string TypeText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string ModifiedText { get; init; } = "";

    /// <summary>ファイルの大きさ (フォルダーは 0)。ドライブは使用中の容量。</summary>
    public long Length { get; init; }
    public DateTime Modified { get; init; }
    /// <summary>ドライブの全容量 (ドライブ以外は 0)。</summary>
    public long Capacity { get; init; }

    public string Glyph => IsDrive ? FileKinds.DriveGlyph : IsDirectory ? FileKinds.FolderGlyph : FileKinds.Glyph(Kind);
    public Color IconColor => IsDrive ? FileKinds.DriveColor : IsDirectory ? FileKinds.FolderColor : FileKinds.Color(Kind);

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
        }
    }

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

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>画面読み上げ (UI オートメーション) で使われる名前。</summary>
    public override string ToString() => Name;

    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---- 作成 ----

    public static FileEntry FromInfo(FileSystemInfo info)
    {
        bool isDir = (info.Attributes & FileAttributes.Directory) != 0;
        long length = isDir ? 0 : ((FileInfo)info).Length;
        var kind = isDir ? FileKind.Other : FileKinds.FromPath(info.Name);
        var entry = new FileEntry
        {
            Name = info.Name,
            FullPath = info.FullName,
            IsDirectory = isDir,
            Kind = kind,
            TypeText = isDir ? "ファイル フォルダー" : ShellTypeName(info.Extension),
            SizeText = isDir ? "" : FormatKilobytes(length),
            ModifiedText = info.LastWriteTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            Length = length,
            Modified = info.LastWriteTime,
        };
        if (!isDir) entry._totalSize = length;
        return entry;
    }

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

    static readonly ConcurrentDictionary<string, string> TypeNameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>拡張子から Explorer と同じ種類名 (「テキスト ドキュメント」など) を得る。ディスクには触らない。</summary>
    static string ShellTypeName(string extension)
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

/// <summary>一覧の並べ方。</summary>
public enum SortColumn { Name, Modified, Type, Size, TotalSize }

/// <summary>フォルダーを先に、名前は自然順で並べる。合計サイズ順だけは、フォルダーとファイルを混ぜて大きい順にする。</summary>
public sealed class FileEntryComparer(SortColumn column, bool descending) : IComparer<FileEntry>
{
    public static readonly FileEntryComparer Instance = new(SortColumn.Name, false);

    public int Compare(FileEntry? x, FileEntry? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (column != SortColumn.TotalSize && x.IsDirectory != y.IsDirectory) return x.IsDirectory ? -1 : 1;

        int result = column switch
        {
            SortColumn.Modified => x.Modified.CompareTo(y.Modified),
            SortColumn.Type => string.Compare(x.TypeText, y.TypeText, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => x.Length.CompareTo(y.Length),
            SortColumn.TotalSize => (x.TotalSize ?? -1).CompareTo(y.TotalSize ?? -1),
            _ => 0,
        };
        if (descending) result = -result;
        if (result == 0) result = Win32.StrCmpLogicalW(x.Name, y.Name);
        return result;
    }
}
