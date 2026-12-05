using Hexa.Services;

namespace Hexa.Models;

/// <summary>アドレスバーのパンくずの 1 つ (PC > ドライブ > フォルダー…)。</summary>
public sealed class AddressSegment
{
    public required string Name { get; init; }
    /// <summary>移動先。PC は空文字。</summary>
    public required string Path { get; init; }

    /// <summary>パンくずに出す文字 (BreadcrumbBar は ToString を出す)。</summary>
    public override string ToString() => Name;

    public static List<AddressSegment> For(NavigationState nav, IReadOnlyList<FileEntry> drives)
    {
        var list = new List<AddressSegment> { new() { Name = "PC", Path = NavigationState.ComputerPath } };
        if (nav.IsComputer) return list;
        if (nav.IsRecycleBin) return [new AddressSegment { Name = NavigationState.RecycleBinName, Path = NavigationState.RecycleBinPath }];

        // 検索結果は、探したフォルダーまでのパンくずの後ろに「「…」の検索結果」を足す
        if (nav.IsSearch)
        {
            var folder = ForPath(nav.SearchRoot, drives, list);
            folder.Add(new AddressSegment { Name = nav.DisplayName, Path = nav.CurrentPath });
            return folder;
        }
        if (nav.IsShell) return ForShell(nav.CurrentPath, drives, list);
        return ForPath(nav.CurrentPath, drives, list);
    }

    /// <summary>シェルの場所 (ライブラリ・スマホの中など)。親をたどり、ファイルの場所か PC に着いたらそこから並べる。</summary>
    static List<AddressSegment> ForShell(string path, IReadOnlyList<FileEntry> drives, List<AddressSegment> list)
    {
        var chain = new List<AddressSegment>();
        string? current = path;
        for (int i = 0; i < 32 && current is not null && ShellFolders.IsShellPath(current); i++)
        {
            chain.Insert(0, new AddressSegment { Name = ShellFolders.NameOf(current) ?? current, Path = current });
            current = ShellFolders.ParentOf(current);
        }
        // 上がファイルの場所なら、そのパンくずの後ろに続ける。PC の下 (スマホなど) なら PC の後ろ。それ以外はシェルの場所だけ
        List<AddressSegment> head = current is null ? []
            : current.Length == 0 ? list
            : System.IO.Path.IsPathFullyQualified(current) ? ForPath(current, drives, list)
            : [];
        head.AddRange(chain);
        return head;
    }


    static List<AddressSegment> ForPath(string path, IReadOnlyList<FileEntry> drives, List<AddressSegment> list)
    {
        string root = System.IO.Path.GetPathRoot(path) ?? path;
        var drive = drives.FirstOrDefault(d => string.Equals(d.FullPath, root, StringComparison.OrdinalIgnoreCase));
        list.Add(new AddressSegment
        {
            Name = drive?.Name ?? System.IO.Path.TrimEndingDirectorySeparator(root),
            Path = root,
        });

        string current = root;
        foreach (var part in path[root.Length..].Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = System.IO.Path.Combine(current, part);
            list.Add(new AddressSegment { Name = part, Path = current });
        }
        return list;
    }
}
