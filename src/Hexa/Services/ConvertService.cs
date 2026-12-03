using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Hexa.Models;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace Hexa.Services;

/// <summary>変換先の形式 1 つ。右クリックメニューの「変換」に並ぶ。</summary>
public sealed record ConvertTarget(string Label, string Extension, FileKind Source, string[] FfmpegArgs, Guid? ImageEncoder = null);

/// <summary>
/// ファイル変換。画像は Windows 標準の画像機能、動画・音声は PC の FFmpeg (別プロセス) を使う。
/// 出力は元ファイルと同じフォルダー。同じ名前があれば上書きせず「名前 (2)」にする。
/// </summary>
public static partial class ConvertService
{
    public static readonly IReadOnlyList<ConvertTarget> ImageTargets =
    [
        new("JPEG", ".jpg", FileKind.Image, [], BitmapEncoder.JpegEncoderId),
        new("PNG", ".png", FileKind.Image, [], BitmapEncoder.PngEncoderId),
        new("BMP", ".bmp", FileKind.Image, [], BitmapEncoder.BmpEncoderId),
        new("GIF", ".gif", FileKind.Image, [], BitmapEncoder.GifEncoderId),
        new("TIFF", ".tif", FileKind.Image, [], BitmapEncoder.TiffEncoderId),
    ];

    public static readonly IReadOnlyList<ConvertTarget> VideoTargets =
    [
        new("MP4 (H.264 / AAC)", ".mp4", FileKind.Video, ["-c:v", "libx264", "-preset", "medium", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart"]),
        new("WebM (VP9 / Opus)", ".webm", FileKind.Video, ["-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-row-mt", "1", "-c:a", "libopus", "-b:a", "128k"]),
        new("GIF アニメ (幅 640)", ".gif", FileKind.Video, ["-an", "-vf", "fps=12,scale='min(640,iw)':-2:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse"]),
        new("MP3 (音声だけ取り出す)", ".mp3", FileKind.Video, ["-vn", "-c:a", "libmp3lame", "-q:a", "2"]),
        new("M4A (音声だけ取り出す)", ".m4a", FileKind.Video, ["-vn", "-c:a", "aac", "-b:a", "192k"]),
    ];

    public static readonly IReadOnlyList<ConvertTarget> AudioTargets =
    [
        new("MP3", ".mp3", FileKind.Audio, ["-vn", "-c:a", "libmp3lame", "-q:a", "2"]),
        new("M4A (AAC)", ".m4a", FileKind.Audio, ["-vn", "-c:a", "aac", "-b:a", "192k"]),
        new("WAV", ".wav", FileKind.Audio, ["-vn", "-c:a", "pcm_s16le"]),
        new("FLAC", ".flac", FileKind.Audio, ["-vn", "-c:a", "flac"]),
        new("Opus", ".opus", FileKind.Audio, ["-vn", "-c:a", "libopus", "-b:a", "128k"]),
    ];

    /// <summary>Windows の画像機能で読める拡張子 (HEIC・WebP などは対応する拡張機能が入っている場合)。</summary>
    static readonly HashSet<string> DecodableImages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".dib", ".ico", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp", ".dng",
    };

    public static IReadOnlyList<ConvertTarget> TargetsFor(FileKind kind, string path) => kind switch
    {
        FileKind.Image when DecodableImages.Contains(Path.GetExtension(path)) => ImageTargets,
        FileKind.Video => VideoTargets,
        FileKind.Audio => AudioTargets,
        _ => [],
    };

    /// <summary>FFmpeg は 1 つで CPU を使い切るので、動画・音声の変換は 1 つずつ順に行う。</summary>
    static readonly SemaphoreSlim MediaGate = new(1, 1);

    public static async Task<string> ConvertAsync(string source, ConvertTarget target, Job job)
    {
        bool media = target.ImageEncoder is null;
        if (media)
        {
            job.Report(null, "順番待ち…");
            await MediaGate.WaitAsync(job.Token);
        }
        try
        {
            return await ConvertCoreAsync(source, target, job);
        }
        finally
        {
            if (media) MediaGate.Release();
        }
    }

    static async Task<string> ConvertCoreAsync(string source, ConvertTarget target, Job job)
    {
        string dir = Path.GetDirectoryName(source) ?? throw new JobException("保存先のフォルダーが分かりません");
        string output = PathUtil.UniquePath(Path.Combine(dir, Path.GetFileNameWithoutExtension(source) + target.Extension));
        bool completed = false;
        try
        {
            if (target.ImageEncoder is Guid encoder) await ConvertImageAsync(source, output, encoder, job);
            else await ConvertMediaAsync(source, output, target, job);
            completed = true;
        }
        finally
        {
            // 途中で止まった出力は壊れているので消す (Hexa が今作ったファイル)
            if (!completed)
            {
                try { File.Delete(output); } catch { }
            }
        }
        return $"{Path.GetFileName(output)} を作りました";
    }

    // ---- 画像 ----

    static async Task ConvertImageAsync(string source, string output, Guid encoderId, Job job)
    {
        job.Report(null, Path.GetFileName(source));
        byte[] pixels;
        uint width, height;
        double dpiX, dpiY;
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            BitmapDecoder decoder;
            try
            {
                decoder = await BitmapDecoder.CreateAsync(input.AsRandomAccessStream());
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x88982F50) || ex.HResult == unchecked((int)0x88982F07))
            {
                throw new JobException($"この画像は読めません: {Path.GetFileName(source)} (形式に対応する Windows の拡張機能が必要です)");
            }
            width = decoder.OrientedPixelWidth;
            height = decoder.OrientedPixelHeight;
            dpiX = decoder.DpiX > 0 ? decoder.DpiX : 96;
            dpiY = decoder.DpiY > 0 ? decoder.DpiY : 96;
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            pixels = data.DetachPixelData();
        }
        job.Token.ThrowIfCancellationRequested();

        // JPEG と BMP は透明を持てないので、白の上に重ねる
        bool flatten = encoderId == BitmapEncoder.JpegEncoderId || encoderId == BitmapEncoder.BmpEncoderId;
        if (flatten)
        {
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int a = pixels[i + 3];
                if (a == 255) continue;
                for (int c = 0; c < 3; c++) pixels[i + c] = (byte)((pixels[i + c] * a + 255 * (255 - a)) / 255);
                pixels[i + 3] = 255;
            }
        }

        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var ras = stream.AsRandomAccessStream();
        BitmapEncoder encoder;
        if (encoderId == BitmapEncoder.JpegEncoderId)
        {
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.92f, PropertyType.Single) };
            encoder = await BitmapEncoder.CreateAsync(encoderId, ras, options);
        }
        else
        {
            encoder = await BitmapEncoder.CreateAsync(encoderId, ras);
        }
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, flatten ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight,
            width, height, dpiX, dpiY, pixels);
        await encoder.FlushAsync();
        job.Report(100);
    }

    // ---- 動画・音声 (FFmpeg) ----

    /// <summary>Hexa.exe と同じ場所 (または ffmpeg フォルダー)、なければ PATH から ffmpeg.exe を探す。</summary>
    public static string? FindFfmpeg()
    {
        string[] local =
        [
            Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe"),
        ];
        foreach (var path in local) if (File.Exists(path)) return path;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string path = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }

    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex DurationRegex();

    static async Task ConvertMediaAsync(string source, string output, ConvertTarget target, Job job)
    {
        string ffmpeg = FindFfmpeg() ?? throw new JobException(
            "FFmpeg が見つかりません。「winget install Gyan.FFmpeg」で入れるか、ffmpeg.exe を Hexa.exe と同じフォルダーに置いてください。");

        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };
        foreach (var arg in new[] { "-hide_banner", "-nostdin", "-n", "-i", source }) info.ArgumentList.Add(arg);
        foreach (var arg in target.FfmpegArgs) info.ArgumentList.Add(arg);
        foreach (var arg in new[] { "-progress", "pipe:1", "-nostats", output }) info.ArgumentList.Add(arg);

        using var process = Process.Start(info) ?? throw new JobException("FFmpeg を起動できませんでした");
        double duration = 0;
        var errorTail = new Queue<string>();

        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is string line)
            {
                if (duration == 0 && DurationRegex().Match(line) is { Success: true } m)
                {
                    duration = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
                               + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                }
                lock (errorTail)
                {
                    errorTail.Enqueue(line);
                    while (errorTail.Count > 8) errorTail.Dequeue();
                }
            }
        });

        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync() is string line)
            {
                // -progress の出力。out_time_us (古い版は out_time_ms も中身はマイクロ秒)
                if ((line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms=")) && duration > 0
                    && long.TryParse(line.AsSpan(12), out long us))
                {
                    job.Report(us / 1_000_000.0 * 100 / duration, Path.GetFileName(source));
                }
            }
        });

        using (job.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }))
        {
            await process.WaitForExitAsync();
            await Task.WhenAll(stderrTask, stdoutTask);
        }

        job.Token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string tail;
            lock (errorTail) tail = errorTail.LastOrDefault(l => l.Trim().Length > 0) ?? "";
            throw new JobException($"変換に失敗しました: {Path.GetFileName(source)} ({tail.Trim()})");
        }
    }
}
