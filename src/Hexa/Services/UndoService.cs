using System.Runtime.InteropServices;
using static Hexa.Native.ShellNative;

namespace Hexa.Services;

/// <summary>1 つの項目の操作結果。From は操作前のパス、To は操作後のパス (ごみ箱へ送ったときはごみ箱の中のパス)。</summary>
public sealed record OperationResult(string From, string To);

public enum UndoKind
{
    /// <summary>コピー・作成したものを、ごみ箱へ送る。</summary>
    DeleteCreated,
    /// <summary>移動したものを、元のフォルダーへ戻す。</summary>
    MoveBack,
    /// <summary>名前を元に戻す。</summary>
    RenameBack,
    /// <summary>ごみ箱から元の場所へ戻す。</summary>
    Restore,
}

public sealed record UndoEntry(string Description, UndoKind Kind, IReadOnlyList<OperationResult> Items);

/// <summary>
/// Ctrl+Z で元に戻す操作の記録 (全ウィンドウで 1 つ)。Explorer の「元に戻す」は外から呼び出せないので、Hexa が自分で記録する。
/// Hexa の中でした操作だけが対象。
/// </summary>
public static class UndoService
{
    const int MaxEntries = 50;
    static readonly object Gate = new();
    static readonly List<UndoEntry> Entries = [];

    /// <summary>次に元に戻す操作の説明 (「「a.txt」の名前の変更」など)。なければ null。</summary>
    public static string? NextDescription
    {
        get { lock (Gate) return Entries.Count > 0 ? Entries[^1].Description : null; }
    }

    internal static void Push(UndoEntry entry)
    {
        lock (Gate)
        {
            Entries.Add(entry);
            if (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        }
    }

    /// <summary>最後の操作を元に戻す。戻すものがなければ何もしない。失敗はエラーメッセージで返す。</summary>
    public static async Task<string?> UndoAsync(IntPtr owner)
    {
        UndoEntry? entry;
        lock (Gate)
        {
            if (Entries.Count == 0) return null;
            entry = Entries[^1];
            Entries.RemoveAt(Entries.Count - 1);
        }

        switch (entry.Kind)
        {
            case UndoKind.DeleteCreated:
                // ここで送ったごみ箱は、さらに元に戻す対象にはしない
                var created = entry.Items.Select(i => i.To).Where(Path.Exists).ToList();
                return created.Count == 0 ? null : await FileOperations.RecycleWithoutUndoAsync(owner, created);

            case UndoKind.MoveBack:
                var moves = entry.Items.Where(i => Path.Exists(i.To))
                    .Select(i => (i.To, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(i.From))!, Path.GetFileName(Path.TrimEndingDirectorySeparator(i.From))))
                    .ToList();
                return moves.Count == 0 ? null : await FileOperations.MoveEachAsync(owner, moves, rename: false, "元に戻す");

            case UndoKind.RenameBack:
                var renames = entry.Items.Where(i => Path.Exists(i.To))
                    .Select(i => (i.To, "", Path.GetFileName(Path.TrimEndingDirectorySeparator(i.From))))
                    .ToList();
                return renames.Count == 0 ? null : await FileOperations.MoveEachAsync(owner, renames, rename: true, "元に戻す");

            case UndoKind.Restore:
                return await RecycleBin.RestoreAsync(entry.Items.Select(i => i.To).ToList());
        }
        return null;
    }
}

/// <summary>IFileOperation から、済んだ操作の結果を受け取る。</summary>
[ComVisible(true)]
internal sealed class OperationResults : IFileOperationProgressSink
{
    readonly List<OperationResult> _items = [];

    /// <summary>作った項目 (新しいフォルダー・ファイル)。</summary>
    public string? Created { get; private set; }

    /// <summary>指定した項目 (中身ではなく、渡した一番上の項目) の結果だけ。</summary>
    public List<OperationResult> Done(IReadOnlyList<string> requested)
    {
        var set = requested.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_items) return _items.Where(i => set.Contains(Path.TrimEndingDirectorySeparator(i.From))).ToList();
    }

    void Add(IShellItem item, int result, IShellItem? created)
    {
        if (result < 0 || GetPath(item) is not { } from || GetPath(created) is not { } to) return;
        lock (_items) _items.Add(new OperationResult(from, to));
    }

    public void PostRenameItem(uint flags, IShellItem item, string? newName, int result, IShellItem? newlyCreated) => Add(item, result, newlyCreated);
    public void PostMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? newlyCreated) => Add(item, result, newlyCreated);
    public void PostCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? newlyCreated) => Add(item, result, newlyCreated);
    public void PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? newlyCreated) => Add(item, result, newlyCreated);

    public void PostNewItem(uint flags, IShellItem destination, string? newName, string? templateName, uint attributes, int result, IShellItem? newItem)
    {
        if (result >= 0 && GetPath(newItem) is { } path) Created = path;
    }

    public void StartOperations() { }
    public void FinishOperations(int result) { }
    public void PreRenameItem(uint flags, IShellItem item, string? newName) { }
    public void PreMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName) { }
    public void PreCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName) { }
    public void PreDeleteItem(uint flags, IShellItem item) { }
    public void PreNewItem(uint flags, IShellItem destination, string? newName) { }
    public void UpdateProgress(uint workTotal, uint workSoFar) { }
    public void ResetTimer() { }
    public void PauseTimer() { }
    public void ResumeTimer() { }
}
