using System.Text.RegularExpressions;
using Hexa.Models;

namespace Hexa.Services;

/// <summary>
/// 名前での絞り込み。ふつうは「名前にこの文字を含む」。* や ? を含むときはワイルドカード (*.txt など) として名前全体と比べる。
/// 空白で区切ると、すべてを満たすものだけを残す。大文字と小文字、全角と半角は区別しない。
/// </summary>
public sealed class NameFilter
{
    readonly List<Func<string, bool>> _parts;

    public string Text { get; }

    NameFilter(string text, List<Func<string, bool>> parts)
    {
        Text = text;
        _parts = parts;
    }

    /// <summary>空なら null (絞り込みなし)。</summary>
    public static NameFilter? Create(string? text)
    {
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return null;
        var parts = new List<Func<string, bool>>();
        foreach (var word in trimmed.Split([' ', '　'], StringSplitOptions.RemoveEmptyEntries))
        {
            string w = Normalize(word);
            if (w.IndexOfAny(['*', '?']) >= 0)
            {
                var regex = new Regex("^" + Regex.Escape(w).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                    RegexOptions.CultureInvariant | RegexOptions.Singleline);
                parts.Add(name => regex.IsMatch(name));
            }
            else
            {
                parts.Add(name => name.Contains(w, StringComparison.Ordinal));
            }
        }
        return new NameFilter(trimmed, parts);
    }

    public bool Matches(FileEntry entry) => Matches(entry.Name);

    public bool Matches(string name)
    {
        string normalized = Normalize(name);
        return _parts.All(p => p(normalized));
    }

    /// <summary>全角英数を半角に、大文字を小文字にそろえる。</summary>
    static string Normalize(string s) => s.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();
}
