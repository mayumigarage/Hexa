using Hexa.Models;
using Windows.Storage;

namespace Hexa.Services;

/// <summary>
/// 画像の大きさ・撮影日時・動画や音声の長さ (Windows のプロパティ) を読む。時間がかかるので、
/// その列を出しているときに、見える行の分だけ後から読む (その列で並べ替えるときは全部)。
/// </summary>
public static class FilePropertyService
{
    static readonly SemaphoreSlim Gate = new(4);

    static readonly string[] Keys =
    [
        "System.Image.HorizontalSize",
        "System.Image.VerticalSize",
        "System.Photo.DateTaken",
        "System.Media.Duration",
    ];

    /// <summary>この列は、後から読むプロパティを使うか。</summary>
    public static bool IsLazy(SortColumn column) => column is SortColumn.Dimensions or SortColumn.DateTaken or SortColumn.Duration;

    /// <summary>まだなら読み始める。フォルダーなどプロパティのないものは、何もしないで読み終えたことにする。</summary>
    public static Task EnsureAsync(FileEntry entry)
    {
        if (entry.PropertiesRequested) return Task.CompletedTask;
        entry.PropertiesRequested = true;
        if (entry.IsDirectory || entry.IsRecycled || entry.IsDrive)
        {
            entry.SetProperties(0, 0, null, null);
            return Task.CompletedTask;
        }
        return LoadAsync(entry);
    }

    static async Task LoadAsync(FileEntry entry)
    {
        uint width = 0, height = 0;
        DateTime? taken = null;
        TimeSpan? duration = null;
        await Gate.WaitAsync();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(entry.FullPath);
            var props = await file.Properties.RetrievePropertiesAsync(Keys);
            if (props.TryGetValue(Keys[0], out var w) && w is uint wv) width = wv;
            if (props.TryGetValue(Keys[1], out var h) && h is uint hv) height = hv;
            if (props.TryGetValue(Keys[2], out var t) && t is DateTimeOffset tv) taken = tv.LocalDateTime;
            if (props.TryGetValue(Keys[3], out var d) && d is ulong dv && dv > 0) duration = TimeSpan.FromTicks((long)dv);
        }
        catch (Exception)
        {
            // 読めないもの (権限がない、消えた) は空のまま
        }
        finally
        {
            Gate.Release();
        }
        entry.SetProperties(width, height, taken, duration);
    }
}
