using Hexa.Models;

namespace Hexa.Services;

/// <summary>詳細表示で実際に出す 1 列。Width が負なら、残りの幅いっぱい (名前の列)。</summary>
public readonly record struct ColumnSpec(SortColumn Id, double Width)
{
    public bool IsStar => Width < 0;
}

/// <summary>
/// 1 つの区画の詳細表示の列 (見出しと各行で共有する)。区画の幅で列が変わるので、区画ごとに持つ。
/// 一覧 (ListView) の Tag に入れておき、行 (DetailsRow) がそこから見つける。
/// </summary>
public sealed class ColumnLayout
{
    public IReadOnlyList<ColumnSpec> Columns { get; private set; } = [new(SortColumn.Name, -1)];

    /// <summary>列の組か幅が変わった。</summary>
    public event EventHandler? Changed;

    public void Set(IReadOnlyList<ColumnSpec> columns)
    {
        if (columns.SequenceEqual(Columns)) return;
        Columns = columns.ToList();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetWidth(SortColumn id, double width)
    {
        Set(Columns.Select(c => c.Id == id && !c.IsStar ? c with { Width = width } : c).ToList());
    }

    /// <summary>設定から、出す列を決める。狭いときは名前と、サイズ (合計サイズの列を出すなら合計サイズ) だけ。</summary>
    /// <summary>設定どおりの列。folderSizes が false (シェルの場所など、合計サイズを出せない所) なら合計サイズを出さない。</summary>
    public static List<ColumnSpec> FromSettings(AppSettings settings, bool narrow, bool folderSizes = true)
    {
        bool total = settings.ShowFolderSizes && folderSizes;
        if (narrow)
        {
            return total
                ? [new(SortColumn.Name, -1), new(SortColumn.TotalSize, 90)]
                : [new(SortColumn.Name, -1), new(SortColumn.Size, 80)];
        }
        return settings.Columns
            .Where(c => c.Id == SortColumn.TotalSize ? total : c.Visible)

            .Select(c => new ColumnSpec(c.Id, c.Id == SortColumn.Name ? -1 : c.Width))
            .ToList();
    }

    /// <summary>ごみ箱の列 (Explorer のごみ箱と同じ組。設定では変えない)。</summary>
    public static List<ColumnSpec> ForRecycleBin(bool narrow) => narrow
        ? [new(SortColumn.Name, -1), new(SortColumn.Deleted, 120)]
        : [new(SortColumn.Name, -1), new(SortColumn.OriginalLocation, 220), new(SortColumn.Deleted, 140), new(SortColumn.Size, 100), new(SortColumn.Type, 150)];

    /// <summary>PC (ドライブの一覧) の列。使用領域は棒で、空き領域は文字で出す。</summary>
    public static List<ColumnSpec> ForComputer(bool narrow) => narrow
        ? [new(SortColumn.Name, -1), new(SortColumn.TotalSize, 150)]
        : [new(SortColumn.Name, -1), new(SortColumn.Type, 150), new(SortColumn.TotalSize, 190), new(SortColumn.Size, 190)];

    /// <summary>サブフォルダーまで探した結果の列。「フォルダー」は見つかった場所。</summary>
    public static List<ColumnSpec> ForSearch(bool narrow) => narrow
        ? [new(SortColumn.Name, -1), new(SortColumn.OriginalLocation, 140)]
        : [new(SortColumn.Name, -1), new(SortColumn.OriginalLocation, 280), new(SortColumn.Modified, 140), new(SortColumn.Size, 100), new(SortColumn.Type, 150)];

    /// <summary>見出しの文字。computer なら PC (ドライブの一覧)、search なら検索結果での呼び方。</summary>
    public static string Label(SortColumn id, bool computer, bool search = false) => computer
        ? id switch
        {
            SortColumn.TotalSize => "使用領域",
            SortColumn.Size => "空き領域",
            _ => Label(id),
        }
        : search && id == SortColumn.OriginalLocation ? "フォルダー"
        : Label(id);

    public static string Label(SortColumn id) => id switch
    {
        SortColumn.OriginalLocation => "元の場所",
        SortColumn.Deleted => "削除した日時",
        SortColumn.Name => "名前",
        SortColumn.Modified => "更新日時",
        SortColumn.Type => "種類",
        SortColumn.Size => "サイズ",
        SortColumn.TotalSize => "合計サイズ",
        SortColumn.Created => "作成日時",
        SortColumn.Attributes => "属性",
        SortColumn.Accessed => "アクセス日時",
        SortColumn.Extension => "拡張子",
        SortColumn.Dimensions => "画像の大きさ",
        SortColumn.DateTaken => "撮影日時",
        SortColumn.Duration => "長さ",
        _ => id.ToString(),
    };

    /// <summary>右寄せにする列 (大きさ・長さ)。</summary>
    public static bool IsRightAligned(SortColumn id) => id is SortColumn.Size or SortColumn.TotalSize or SortColumn.Duration;
}
