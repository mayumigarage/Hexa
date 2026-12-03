using System.Collections.Concurrent;
using System.IO.Enumeration;
using Microsoft.UI.Dispatching;

namespace Hexa.Services;

/// <summary>
/// ストレージ解析の「合計サイズ」。フォルダーの中身すべての大きさを裏で数える。
/// 見ているウィンドウが 1 つもなくなったフォルダーの計算は止める。結果は覚えておき、戻ってきたときにすぐ出す。
/// UI スレッドからだけ呼ぶ。結果のコールバックも UI スレッドで呼ぶ。
/// </summary>
public static class FolderSizeService
{
    sealed class Request
    {
        public required string Parent;
        public required List<string> Dirs;
        public readonly CancellationTokenSource Cts = new();
        public readonly Dictionary<object, (Action<string, long> OnResult, Action OnCompleted)> Owners = [];
        public bool Completed;
    }

    static readonly ConcurrentDictionary<string, long> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Request> Requests = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<object, Request> ByOwner = [];
    static readonly SemaphoreSlim Throttle = new(2);

    public static bool TryGetCached(string dir, out long size) => Cache.TryGetValue(dir, out size);

    /// <summary>owner (ウィンドウ) が parent の中のフォルダー dirs を見始めた。前に見ていたものは取り消す。</summary>
    public static void Watch(object owner, string parent, IReadOnlyList<string> dirs,
        Action<string, long> onResult, Action onCompleted)
    {
        Unwatch(owner);
        var dispatcher = DispatcherQueue.GetForCurrentThread();

        if (!Requests.TryGetValue(parent, out var request) || !SameDirs(request.Dirs, dirs))
        {
            if (request is not null) Cancel(request);
            request = new Request { Parent = parent, Dirs = dirs.ToList() };
            Requests[parent] = request;
            _ = RunAsync(request, dispatcher);
        }
        request.Owners[owner] = (onResult, onCompleted);
        ByOwner[owner] = request;

        foreach (var dir in dirs)
        {
            if (Cache.TryGetValue(dir, out long size)) onResult(dir, size);
        }
        if (request.Completed) onCompleted();
    }

    public static void Unwatch(object owner)
    {
        if (!ByOwner.Remove(owner, out var request)) return;
        request.Owners.Remove(owner);
        if (request.Owners.Count == 0) Cancel(request);
    }

    /// <summary>F5 などで、parent の中の計算結果を捨てて数え直す。</summary>
    public static void Invalidate(string parent)
    {
        foreach (var key in Cache.Keys)
        {
            if (PathUtil.IsUnder(key, parent) || string.Equals(key, parent, StringComparison.OrdinalIgnoreCase)) Cache.TryRemove(key, out _);
        }
        if (Requests.TryGetValue(parent, out var request)) Cancel(request);
    }

    /// <summary>folder の中身が変わったとき (展開・貼り付け・削除など)。数え直しが要るフォルダーの parent を渡す。</summary>
    public static event Action<string>? Changed;

    /// <summary>
    /// Hexa 自身が folder の中を変えた。folder と、その中・その上のフォルダーの計算結果を捨て、見ているウィンドウに数え直させる。
    /// (FileSystemWatcher は開いているフォルダーの直下しか見ないので、サブフォルダーの中の変化はここで知らせる)
    /// </summary>
    public static void NotifyChanged(string folder)
    {
        static bool Related(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || PathUtil.IsUnder(a, b) || PathUtil.IsUnder(b, a);

        foreach (var key in Cache.Keys)
        {
            if (Related(key, folder)) Cache.TryRemove(key, out _);
        }
        foreach (var request in Requests.Values.ToList())
        {
            if (Related(request.Parent, folder)) Cancel(request);
        }
        Changed?.Invoke(folder);
    }

    static void Cancel(Request request)
    {
        request.Cts.Cancel();
        if (Requests.TryGetValue(request.Parent, out var current) && current == request) Requests.Remove(request.Parent);
    }

    static bool SameDirs(List<string> a, IReadOnlyList<string> b) =>
        a.Count == b.Count && a.Zip(b).All(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase));

    static async Task RunAsync(Request request, DispatcherQueue dispatcher)
    {
        var token = request.Cts.Token;
        try
        {
            foreach (var dir in request.Dirs)
            {
                if (Cache.ContainsKey(dir)) continue;
                await Throttle.WaitAsync(token);
                long size;
                try
                {
                    size = await Task.Run(() => Measure(dir, token), token);
                }
                finally
                {
                    Throttle.Release();
                }
                Cache[dir] = size;
                dispatcher.TryEnqueue(() =>
                {
                    foreach (var (onResult, _) in request.Owners.Values.ToList()) onResult(dir, size);
                });
            }
            dispatcher.TryEnqueue(() =>
            {
                request.Completed = true;
                foreach (var (_, onCompleted) in request.Owners.Values.ToList()) onCompleted();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    /// <summary>フォルダーの中のファイルの大きさの合計。入れないフォルダーと、ジャンクションなどの先は数えない。</summary>
    static long Measure(string dir, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var files = new FileSystemEnumerable<long>(dir, (ref FileSystemEntry e) => e.Length, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
        };
        long total = 0;
        int count = 0;
        try
        {
            foreach (long length in files)
            {
                total += length;
                if ((++count & 1023) == 0) token.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 数えている途中で消えたなど。そこまでの合計を返す。
        }
        return total;
    }
}
