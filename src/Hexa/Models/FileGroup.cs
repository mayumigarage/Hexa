using System.Globalization;

namespace Hexa.Models;

/// <summary>一覧のグループ化の基準 (Explorer の「グループで表示」)。</summary>
public enum GroupBy { None, Type, Modified, Size, Name }

/// <summary>グループ 1 つ分の項目。見出しは Header。</summary>
public sealed class FileGroup(string header) : List<FileEntry>
{
    public string Header { get; } = header;
    public string HeaderWithCount => $"{Header} ({Count})";

    /// <summary>並べ済みの項目をグループに分ける。グループの中の順は、渡した順のまま。</summary>
    public static List<FileGroup> Make(IReadOnlyList<FileEntry> entries, GroupBy by)
    {
        var now = DateTime.Now;
        var keyed = entries.Select(e => (Entry: e, Key: KeyOf(e, by, now))).ToList();
        var groups = new List<FileGroup>();
        foreach (var key in keyed.Select(k => k.Key).Distinct().OrderBy(k => k.Order).ThenBy(k => k.Text, StringComparer.CurrentCultureIgnoreCase))
        {
            var group = new FileGroup(key.Text);
            group.AddRange(keyed.Where(k => k.Key == key).Select(k => k.Entry));
            groups.Add(group);
        }
        return groups;
    }

    readonly record struct GroupKey(int Order, string Text);

    static GroupKey KeyOf(FileEntry e, GroupBy by, DateTime now) => by switch
    {
        GroupBy.Type => new(0, e.TypeText.Length > 0 ? e.TypeText : "種類なし"),
        GroupBy.Modified => DateGroup(e.Modified, now),
        GroupBy.Size => SizeGroup(e),
        GroupBy.Name => NameGroup(e.Name),
        _ => new(0, ""),
    };

    static GroupKey DateGroup(DateTime date, DateTime now)
    {
        var today = now.Date;
        // 週は月曜から (日本の Explorer と同じ)
        int sinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var thisWeek = today.AddDays(-sinceMonday);
        if (date >= today) return new(0, "今日");
        if (date >= today.AddDays(-1)) return new(1, "昨日");
        if (date >= thisWeek) return new(2, "今週");
        if (date >= thisWeek.AddDays(-7)) return new(3, "先週");
        if (date >= new DateTime(today.Year, today.Month, 1)) return new(4, "今月");
        if (date >= new DateTime(today.Year, today.Month, 1).AddMonths(-1)) return new(5, "先月");
        if (date >= new DateTime(today.Year, 1, 1)) return new(6, "今年");
        if (date == DateTime.MinValue) return new(8, "日付なし");
        return new(7, "それ以前");
    }

    static GroupKey SizeGroup(FileEntry e)
    {
        if (e.IsDrive) return new(0, "ドライブ");
        if (e.IsDirectory) return new(1, "フォルダー");
        long kb = e.Length / 1024;
        return e.Length switch
        {
            0 => new(2, "空 (0 KB)"),
            _ when kb < 16 => new(3, "極小 (0 - 16 KB)"),
            _ when kb < 1024 => new(4, "小 (16 KB - 1 MB)"),
            _ when kb < 128 * 1024 => new(5, "中 (1 - 128 MB)"),
            _ when kb < 1024 * 1024 => new(6, "大 (128 MB - 1 GB)"),
            _ when kb < 4L * 1024 * 1024 => new(7, "特大 (1 - 4 GB)"),
            _ => new(8, "巨大 (4 GB 以上)"),
        };
    }

    static GroupKey NameGroup(string name)
    {
        if (name.Length == 0) return new(9, "その他");
        string first = name.Normalize(System.Text.NormalizationForm.FormKC)[..1].ToUpper(CultureInfo.CurrentCulture);
        char c = first[0];
        if (c is >= '0' and <= '9') return new(0, "0 - 9");
        if (c is >= 'A' and <= 'Z') return new(1, first);
        if (c is >= 'ぁ' and <= 'ゟ' or >= 'ァ' and <= 'ヿ') return new(2, "かな");
        if (char.IsLetter(c)) return new(3, "その他の文字");
        return new(4, "記号");
    }
}
