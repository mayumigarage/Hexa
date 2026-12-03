using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Hexa.Services;

public enum JobState { Running, Succeeded, Failed, Canceled }

/// <summary>
/// 解凍・圧縮・変換などの、時間のかかる処理 1 つ。進み具合は全ウィンドウの下部に出る。
/// Report はどのスレッドから呼んでもよい (表示の更新は UI スレッドへ回す)。
/// </summary>
public sealed class Job : INotifyPropertyChanged
{
    readonly CancellationTokenSource _cts = new();
    double _progress;
    bool _indeterminate = true;
    string _detail = "";
    JobState _state = JobState.Running;
    long _lastReportTicks;

    public required string Title { get; init; }
    public CancellationToken Token => _cts.Token;

    public double Progress { get => _progress; private set => Set(ref _progress, value, nameof(Progress)); }
    public bool IsIndeterminate { get => _indeterminate; private set => Set(ref _indeterminate, value, nameof(IsIndeterminate)); }
    public string Detail { get => _detail; private set => Set(ref _detail, value, nameof(Detail)); }

    public JobState State
    {
        get => _state;
        private set
        {
            Set(ref _state, value, nameof(State));
            Notify(nameof(IsRunning));
            Notify(nameof(IsFailed));
            Notify(nameof(ActionGlyph));
            Notify(nameof(ActionTip));
            Notify(nameof(ProgressVisibility));
            Notify(nameof(ErrorVisibility));
        }
    }

    public bool IsRunning => State == JobState.Running;
    public bool IsFailed => State == JobState.Failed;
    public Visibility ProgressVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ErrorVisibility => IsFailed ? Visibility.Visible : Visibility.Collapsed;
    public string ActionGlyph => IsRunning ? "" : "";
    public string ActionTip => IsRunning ? "中止" : "閉じる";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>進み具合を知らせる。percent が null なら「進行中」だけを表す。頻繁に呼んでも表示は間引く。</summary>
    public void Report(double? percent, string? detail = null)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastReportTicks) < 80 && percent is not (>= 100)) return;
        Interlocked.Exchange(ref _lastReportTicks, now);
        JobService.Post(() =>
        {
            if (State != JobState.Running) return;
            if (percent is double p)
            {
                IsIndeterminate = false;
                Progress = Math.Clamp(p, 0, 100);
            }
            else
            {
                IsIndeterminate = true;
            }
            if (detail is not null) Detail = detail;
        });
    }

    public void Cancel() => _cts.Cancel();

    internal void Finish(JobState state, string detail)
    {
        State = state;
        Detail = detail;
        IsIndeterminate = false;
        Progress = 100;
    }

    void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Notify(name);
    }

    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>時間のかかる処理を裏で動かし、全ウィンドウに進み具合を見せる。</summary>
public static class JobService
{
    static DispatcherQueue? _dispatcher;

    /// <summary>実行中と、終わったばかりの処理。UI スレッドからだけ変更する。</summary>
    public static ObservableCollection<Job> Jobs { get; } = [];

    public static void Initialize(DispatcherQueue dispatcher) => _dispatcher = dispatcher;

    public static void Post(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess) action();
        else _dispatcher.TryEnqueue(() => action());
    }

    /// <summary>UI スレッドで action を実行し、結果を待つ (裏のスレッドからダイアログを出すときなど)。</summary>
    public static Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { tcs.SetResult(await action()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 処理を裏で始める。work は終わったときの説明 (「〇〇 に展開しました」など) を返す。
    /// 失敗は例外で知らせる。中止は OperationCanceledException。
    /// </summary>
    /// <summary>changedFolder: 終わったら合計サイズを数え直させるフォルダー (結果を書き出す先)。</summary>
    public static Job Start(string title, Func<Job, Task<string>> work, string? changedFolder = null)
    {
        var job = new Job { Title = title };
        Jobs.Add(job);
        _ = RunAsync(job, work, changedFolder);
        return job;
    }

    static async Task RunAsync(Job job, Func<Job, Task<string>> work, string? changedFolder)
    {
        JobState state;
        string detail;
        try
        {
            detail = await Task.Run(() => work(job), job.Token);
            state = JobState.Succeeded;
        }
        catch (OperationCanceledException)
        {
            state = JobState.Canceled;
            detail = "中止しました";
        }
        catch (Exception ex)
        {
            App.Log(ex);
            state = JobState.Failed;
            detail = ex is JobException ? ex.Message : $"失敗しました: {ex.Message}";
        }

        job.Finish(state, detail);
        if (changedFolder is not null) FolderSizeService.NotifyChanged(changedFolder);
        if (state != JobState.Failed)
        {
            // 成功・中止は少し見せてから消す。失敗は閉じるまで残す。
            await Task.Delay(TimeSpan.FromSeconds(state == JobState.Succeeded ? 5 : 2));
            Jobs.Remove(job);
        }
    }

    /// <summary>中止ボタン、または終わった処理の「閉じる」。</summary>
    public static void CancelOrDismiss(Job job)
    {
        if (job.IsRunning) job.Cancel();
        else Jobs.Remove(job);
    }

    public static void CancelAll()
    {
        foreach (var job in Jobs.ToList()) job.Cancel();
    }
}

/// <summary>利用者にそのまま見せるメッセージを持つ失敗。</summary>
public sealed class JobException(string message) : Exception(message);

public static class PathUtil
{
    /// <summary>path がすでにあれば「名前 (2).拡張子」のように、空いている名前を返す。上書きはしない。</summary>
    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    /// <summary>フォルダー用。拡張子のように見える部分 (「v1.2」の「.2」など) を拡張子として扱わない。</summary>
    public static string UniqueDirectory(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        for (int i = 2; ; i++)
        {
            string candidate = $"{path} ({i})";
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    public static bool IsUnder(string path, string folder)
    {
        string f = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }
}
