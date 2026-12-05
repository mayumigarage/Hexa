using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>書庫の中の 1 項目 (プレビューの一覧用)。</summary>
public sealed record ArchiveItem(string Path, bool IsDirectory, long Size);

/// <summary>
/// 解凍 (ZIP は C# 標準、それ以外は同梱の 7z.dll) と、ZIP への圧縮。
/// 展開先フォルダーの外へ書き出すエントリ (「..」や絶対パスを含むもの) は書き出さない。
/// </summary>
public static class ArchiveService
{
    /// <summary>tar を包んだ圧縮 (.tar.gz など)。展開後に中の tar も展開する。</summary>
    static readonly string[] CompressedTarSuffixes =
        [".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst", ".tar.lzma", ".tar.z", ".tgz", ".tbz", ".tbz2", ".txz", ".tzst"];

    static readonly HashSet<string> ZipExtensions = new(StringComparer.OrdinalIgnoreCase) { ".zip" };

    static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz", ".zst", ".tzst", ".lzma",
        ".cab", ".lzh", ".lha", ".arj", ".wim", ".cpio", ".rpm", ".deb", ".z", ".iso", ".001",
    };

    public static bool IsArchive(string path) => ArchiveExtensions.Contains(Path.GetExtension(path));

    /// <summary>書庫の名前から、展開先のフォルダー名を作る (「data.tar.gz」→「data」)。</summary>
    static string BaseName(string archivePath)
    {
        string name = Path.GetFileName(archivePath);
        foreach (var suffix in CompressedTarSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        }
        // 分割書庫: data.7z.001 → data、data.part1.rar → data
        if (name.EndsWith(".001", StringComparison.Ordinal)) name = name[..^4];
        name = Path.GetFileNameWithoutExtension(name);
        var part = System.Text.RegularExpressions.Regex.Match(name, @"^(.*)\.part0*1$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (part.Success) name = part.Groups[1].Value;
        return name.Length > 0 ? name : "展開";
    }

    // ---- 解凍 ----

    /// <summary>
    /// 書庫と同じフォルダーに、書庫の名前のフォルダーを作って展開する (同名があれば別名)。
    /// askPassword は、パスワードが必要なときに呼ばれる (UI スレッドでダイアログを出して待つ)。null を返したら中止。
    /// unwrapSingle なら、中身が 1 つだけのときはフォルダーで包まず、書庫と同じ場所に直接置く (Finder と同じ)。
    /// </summary>
    public static async Task<string> ExtractAsync(string archivePath, Job job, Func<string, Task<string?>> askPassword,
        bool unwrapSingle = false)
    {
        string parent = Path.GetDirectoryName(archivePath) ?? throw new JobException("展開先のフォルダーが分かりません");
        string destination = PathUtil.UniqueDirectory(Path.Combine(parent, BaseName(archivePath)));
        Directory.CreateDirectory(destination);

        var result = new ExtractResult();
        try
        {
            if (ZipExtensions.Contains(Path.GetExtension(archivePath)) && !ZipNeedsSevenZip(archivePath))
            {
                ExtractZip(archivePath, destination, job, result);
            }
            else
            {
                ExtractWithSevenZip(archivePath, destination, job, askPassword, result);

                // .tar.gz などは、出てきた tar も続けて展開して消す (自分で作ったファイルなので直接消してよい)
                if (CompressedTarSuffixes.Any(s => archivePath.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
                {
                    var files = Directory.GetFileSystemEntries(destination);
                    if (files.Length == 1 && File.Exists(files[0]) && files[0].EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                    {
                        var inner = new ExtractResult();
                        ExtractWithSevenZip(files[0], destination, job, askPassword, inner);
                        File.Delete(files[0]);
                        result.Files = inner.Files;
                        result.Rejected += inner.Rejected;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw new JobException(DeleteIfEmpty(destination) ? "中止しました" : $"中止しました (途中まで展開: {Path.GetFileName(destination)})");
        }
        catch (Exception)
        {
            DeleteIfEmpty(destination);
            throw;
        }

        string message = $"{Path.GetFileName(destination)} に {result.Files} 個のファイルを展開しました";
        if (result.Rejected > 0) message += $" (展開先の外を指す {result.Rejected} 個は書き出していません)";
        if (result.Errors.Count > 0)
        {
            throw new JobException($"一部を展開できませんでした: {string.Join(", ", result.Errors.Take(3))}" +
                                   (result.Errors.Count > 3 ? $" ほか {result.Errors.Count - 3} 件" : ""));
        }
        if (unwrapSingle && result.Rejected == 0 && Unwrap(destination, parent) is { } unwrapped)
        {
            message = $"{Path.GetFileName(unwrapped)} を展開しました";
        }
        return message;
    }

    /// <summary>
    /// 展開先の中身が 1 つだけなら parent に移して (同名があれば別名)、空になった展開先を消す。
    /// 移した先を返す。1 つでないときや移せないときは、展開先に残したまま null。
    /// </summary>
    static string? Unwrap(string destination, string parent)
    {
        try
        {
            if (Directory.GetFileSystemEntries(destination) is not [var only]) return null;
            bool isDirectory = Directory.Exists(only);
            // 中身が展開先と同じ名前でも元の名前を使えるように、先に展開先をよける
            string temp = Path.Combine(parent, $".hexa-{Guid.NewGuid():N}");
            Directory.Move(destination, temp);
            string source = Path.Combine(temp, Path.GetFileName(only));
            string wanted = Path.Combine(parent, Path.GetFileName(only));
            string target = isDirectory ? PathUtil.UniqueDirectory(wanted) : PathUtil.UniquePath(wanted);
            try
            {
                if (isDirectory) Directory.Move(source, target);
                else File.Move(source, target);
            }
            catch (Exception)
            {
                Directory.Move(temp, destination);
                throw;
            }
            DeleteIfEmpty(temp);
            return target;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>空のフォルダーなら消す (自分で作った展開先の後始末)。消したら true。</summary>
    static bool DeleteIfEmpty(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                return true;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    internal sealed class ExtractResult
    {
        public int Files;
        public int Rejected;
        public List<string> Errors = [];
    }

    /// <summary>
    /// エントリ名から、展開先の中に収まる安全なパスを作る。外を指す (「..」、絶対パス、ドライブ名) なら null。
    /// Windows で使えない文字は「_」に置き換える。
    /// </summary>
    /// <summary>「./」のように展開先そのものを指すエントリ。書き出すものがないので、拒否とは数えない。</summary>
    static bool IsRootEntry(string entryName) =>
        entryName.Length > 0 && entryName.Split('/', '\\').All(p => p is "" or ".");

    internal static string? SafeTarget(string destination, string entryName)
    {
        string name = entryName.Replace('/', '\\');
        if (name.StartsWith('\\') || (name.Length >= 2 && name[1] == ':')) return null;

        var parts = new List<string>();
        foreach (var raw in name.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw == ".") continue;
            if (raw == "..") return null;
            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw) sb.Append(c < 32 || "<>:\"|?*".Contains(c) ? '_' : c);
            string part = sb.ToString().TrimEnd(' ', '.');
            if (part.Length == 0) part = "_";
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            {
                part = "_" + part;
            }
            parts.Add(part);
        }
        if (parts.Count == 0) return null;

        // GetFullPath は短い名前 (MAYUMI~1 など) を長い名前に直すので、比べる側もそろえる
        string root = Path.GetFullPath(destination);
        string full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts.ToArray())));
        return PathUtil.IsUnder(full, root) ? full : null;
    }

    // ---- ZIP (C# 標準) ----

    /// <summary>暗号化や、.NET が対応しない圧縮方式を含む ZIP は 7z.dll で展開する。</summary>
    static bool ZipNeedsSevenZip(string path)
    {
        try
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.Latin1);
            return zip.Entries.Any(e => e.IsEncrypted);
        }
        catch (InvalidDataException)
        {
            return true;
        }
    }

    /// <summary>
    /// ZIP のエントリ名を正しく読む。UTF-8 の印のない名前は、UTF-8 として正しければ UTF-8、そうでなければ Shift_JIS (CP932)。
    /// .NET は印の有無を教えてくれないので、2 つの 1 バイト文字コードで開き、名前が変わるかどうかで見分ける。
    /// </summary>
    static List<string> ZipEntryNames(string path)
    {
        using var latin = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.Latin1);
        using var cp437 = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.GetEncoding(437));
        var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        var cp932 = Encoding.GetEncoding(932);
        var names = new List<string>(latin.Entries.Count);
        for (int i = 0; i < latin.Entries.Count; i++)
        {
            string a = latin.Entries[i].FullName;
            string b = cp437.Entries[i].FullName;
            if (a == b)
            {
                // UTF-8 の印がある、または ASCII だけの名前
                names.Add(a);
                continue;
            }
            byte[] raw = Encoding.Latin1.GetBytes(a);
            try { names.Add(strictUtf8.GetString(raw)); }
            catch (DecoderFallbackException) { names.Add(cp932.GetString(raw)); }
        }
        return names;
    }

    static void ExtractZip(string path, string destination, Job job, ExtractResult result)
    {
        var names = ZipEntryNames(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.Latin1);
        long total = Math.Max(1, zip.Entries.Sum(e => e.Length));
        long done = 0;
        var buffer = new byte[1 << 20];

        for (int i = 0; i < zip.Entries.Count; i++)
        {
            job.Token.ThrowIfCancellationRequested();
            var entry = zip.Entries[i];
            string name = names[i];
            if (IsRootEntry(name)) continue;
            string? target = SafeTarget(destination, name);
            if (target is null)
            {
                result.Rejected++;
                continue;
            }

            bool isDir = name.EndsWith('/') || name.EndsWith('\\');
            if (isDir)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            job.Report(done * 100.0 / total, name);
            try
            {
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        done += read;
                        job.Report(done * 100.0 / total);
                    }
                }
                try { File.SetLastWriteTime(target, entry.LastWriteTime.DateTime); } catch { }
                result.Files++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
            {
                result.Errors.Add($"{name} ({ex.Message})");
            }
        }
    }

    // ---- 7z.dll ----

    /// <summary>書庫を開く。拡張子に合う形式を先に、だめなら全形式を試す。</summary>
    static (IInArchive Archive, SevenZipInStream Stream, OpenCallback Callback) Open(string path, Func<string, Task<string?>> askPassword, CancellationToken token)
    {
        var formats = SevenZipLibrary.Formats;
        string ext = Path.GetExtension(path).TrimStart('.');
        var candidates = formats.Where(f => f.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            .Concat(formats.Where(f => !f.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        // 分割書庫 (.001) は、中身の形式 (data.7z.001 なら 7z) を先に試す
        if (ext == "001")
        {
            string innerExt = Path.GetExtension(Path.GetFileNameWithoutExtension(path)).TrimStart('.');
            candidates = candidates.OrderBy(f => f.Extensions.Contains(innerExt, StringComparer.OrdinalIgnoreCase) ? 0 : 1).ToList();
        }

        const int MaxPasswordTries = 3;
        for (int attempt = 1; ; attempt++)
        {
            string label = attempt == 1 ? Path.GetFileName(path) : $"{Path.GetFileName(path)} (パスワードが違います)";
            var callback = new OpenCallback(path, label, askPassword, token);
            var opened = TryOpen(path, candidates, callback, token);
            if (opened is { } result) return result;
            if (callback.Password is null) break;
            // パスワードを聞かれたのに開けなかった = ヘッダーが暗号化された書庫で、パスワードが違う
            if (attempt >= MaxPasswordTries) throw new JobException("パスワードが違います");
        }
        throw new JobException($"書庫として開けませんでした: {Path.GetFileName(path)} (壊れているか、対応していない形式です)");
    }

    static (IInArchive, SevenZipInStream, OpenCallback)? TryOpen(string path, List<SevenZipLibrary.Format> candidates,
        OpenCallback callback, CancellationToken token)
    {
        foreach (var format in candidates)
        {
            token.ThrowIfCancellationRequested();
            var stream = new SevenZipInStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16));
            IInArchive? archive = null;
            try
            {
                archive = SevenZipLibrary.CreateArchive(format.ClassId);
                ulong maxCheck = 1 << 22;
                int hr = archive.Open(stream, ref maxCheck, callback);
                if (hr == HResult.S_OK) return (archive, stream, callback);
                if (hr == HResult.E_ABORT || callback.PasswordCanceled) throw new OperationCanceledException();
            }
            catch (COMException)
            {
            }
            if (archive is not null)
            {
                archive.Close();
                Marshal.ReleaseComObject(archive);
            }
            stream.Dispose();
            callback.DisposeVolumes();
            if (callback.PasswordCanceled) throw new OperationCanceledException();
        }
        return null;
    }

    static void Close(IInArchive archive, SevenZipInStream stream, OpenCallback callback)
    {
        archive.Close();
        Marshal.ReleaseComObject(archive);
        stream.Dispose();
        callback.DisposeVolumes();
    }

    static void ExtractWithSevenZip(string path, string destination, Job job, Func<string, Task<string?>> askPassword, ExtractResult result)
    {
        var (archive, stream, openCallback) = Open(path, askPassword, job.Token);
        try
        {
            var callback = new ExtractCallback(archive, path, destination, job, openCallback.Password, askPassword, result);
            int hr = archive.Extract(IntPtr.Zero, uint.MaxValue, 0, callback);
            callback.CloseCurrent();
            if (job.Token.IsCancellationRequested || callback.PasswordCanceled) throw new OperationCanceledException();
            if (hr < 0) throw new JobException($"展開できませんでした: {Path.GetFileName(path)} (0x{hr:X8})");
            if (callback.WrongPassword) throw new JobException("パスワードが違います");
        }
        finally
        {
            Close(archive, stream, openCallback);
        }
    }

    /// <summary>プレビュー用に、中の項目を最大 limit 件まで読む。</summary>
    public static (List<ArchiveItem> Items, int Total) List(string path, int limit, CancellationToken token)
    {
        if (ZipExtensions.Contains(Path.GetExtension(path)))
        {
            try
            {
                var names = ZipEntryNames(path);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Read, Encoding.Latin1);
                var items = new List<ArchiveItem>();
                for (int i = 0; i < zip.Entries.Count && items.Count < limit; i++)
                {
                    string name = names[i];
                    bool isDir = name.EndsWith('/');
                    items.Add(new ArchiveItem(name.TrimEnd('/'), isDir, zip.Entries[i].Length));
                }
                return (items, zip.Entries.Count);
            }
            catch (InvalidDataException)
            {
                // 7z.dll で試す
            }
        }

        // プレビューではパスワードを聞かない
        var (archive, stream, callback) = Open(path, _ => Task.FromResult<string?>(null), token);
        try
        {
            archive.GetNumberOfItems(out uint count);
            var items = new List<ArchiveItem>();
            for (uint i = 0; i < count && items.Count < limit; i++)
            {
                token.ThrowIfCancellationRequested();
                string name = EntryPath(archive, i, path);
                items.Add(new ArchiveItem(name, GetBool(archive, i, SevenZipPropId.IsDir), (long)(GetUInt64(archive, i, SevenZipPropId.Size) ?? 0)));
            }
            return (items, (int)count);
        }
        finally
        {
            Close(archive, stream, callback);
        }
    }

    /// <summary>エントリのパス。名前を持たない形式 (.gz など) は、書庫の名前から拡張子を 1 つ外した名前にする。</summary>
    static string EntryPath(IInArchive archive, uint index, string archivePath)
    {
        string name = GetString(archive, index, SevenZipPropId.Path) ?? "";
        if (name.Length > 0) return name;
        name = Path.GetFileNameWithoutExtension(archivePath);
        if (archivePath.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)) name += ".tar";
        return name;
    }

    static string? GetString(IInArchive archive, uint index, uint propId)
    {
        var value = default(PropVariant);
        try
        {
            archive.GetProperty(index, propId, ref value);
            return value.AsString();
        }
        finally
        {
            value.Clear();
        }
    }

    static bool GetBool(IInArchive archive, uint index, uint propId)
    {
        var value = default(PropVariant);
        archive.GetProperty(index, propId, ref value);
        bool result = value.AsBool();
        value.Clear();
        return result;
    }

    static ulong? GetUInt64(IInArchive archive, uint index, uint propId)
    {
        var value = default(PropVariant);
        archive.GetProperty(index, propId, ref value);
        var result = value.AsUInt64();
        value.Clear();
        return result;
    }

    static DateTime? GetTime(IInArchive archive, uint index, uint propId)
    {
        var value = default(PropVariant);
        archive.GetProperty(index, propId, ref value);
        var result = value.AsFileTime();
        value.Clear();
        return result;
    }

    /// <summary>パスワードの入力を UI に頼み、裏のスレッドで待つ。</summary>
    static string? AskPasswordBlocking(Func<string, Task<string?>> ask, string archivePath) =>
        ask(Path.GetFileName(archivePath)).GetAwaiter().GetResult();

    /// <summary>書庫を開くときの呼び出し口。分割書庫の続き (.002 など) と、ヘッダーの暗号化のパスワードに答える。</summary>
    [ComVisible(true)]
    public sealed class OpenCallback(string path, string label, Func<string, Task<string?>> askPassword, CancellationToken token)
        : IArchiveOpenCallback, IArchiveOpenVolumeCallback, ICryptoGetTextPassword
    {
        readonly List<SevenZipInStream> _volumes = [];
        public string? Password { get; private set; }
        public bool PasswordCanceled { get; private set; }

        public int SetTotal(IntPtr files, IntPtr bytes) => HResult.S_OK;
        public int SetCompleted(IntPtr files, IntPtr bytes) => token.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;

        public int GetProperty(uint propId, IntPtr value)
        {
            if (propId == SevenZipPropId.Name)
            {
                var v = new PropVariant { VarType = PropVariant.VT_BSTR, Pointer = Marshal.StringToBSTR(Path.GetFileName(path)) };
                Marshal.StructureToPtr(v, value, false);
            }
            else
            {
                Marshal.StructureToPtr(default(PropVariant), value, false);
            }
            return HResult.S_OK;
        }

        public int GetStream(string name, out IInStream? stream)
        {
            stream = null;
            try
            {
                string full = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileName(name));
                if (!File.Exists(full)) return HResult.S_FALSE;
                var s = new SevenZipInStream(new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16));
                _volumes.Add(s);
                stream = s;
                return HResult.S_OK;
            }
            catch (Exception)
            {
                return HResult.S_FALSE;
            }
        }

        public int CryptoGetTextPassword(out string? password)
        {
            Password ??= askPassword(label).GetAwaiter().GetResult();
            password = Password;
            if (Password is null)
            {
                PasswordCanceled = true;
                return HResult.E_ABORT;
            }
            return HResult.S_OK;
        }

        public void DisposeVolumes()
        {
            foreach (var v in _volumes) v.Dispose();
            _volumes.Clear();
        }
    }

    /// <summary>展開の呼び出し口。項目ごとに書き出し先を答え、進み具合を Job に伝える。</summary>
    [ComVisible(true)]
    public sealed class ExtractCallback : IArchiveExtractCallback, ICryptoGetTextPassword
    {
        readonly IInArchive _archive;
        readonly string _archivePath;
        readonly string _destination;
        readonly Job _job;
        readonly Func<string, Task<string?>> _askPassword;
        readonly ExtractResult _result;
        string? _password;
        ulong _total = 1;
        SevenZipOutStream? _current;
        string? _currentPath;
        DateTime? _currentTime;

        public bool PasswordCanceled { get; private set; }
        public bool WrongPassword { get; private set; }

        internal ExtractCallback(IInArchive archive, string archivePath, string destination, Job job, string? password,
            Func<string, Task<string?>> askPassword, ExtractResult result)
        {
            _archive = archive;
            _archivePath = archivePath;
            _destination = destination;
            _job = job;
            _password = password;
            _askPassword = askPassword;
            _result = result;
        }

        public int SetTotal(ulong total)
        {
            _total = Math.Max(1, total);
            return HResult.S_OK;
        }

        public int SetCompleted(IntPtr completeValue)
        {
            if (_job.Token.IsCancellationRequested) return HResult.E_ABORT;
            if (completeValue != IntPtr.Zero)
            {
                ulong done = (ulong)Marshal.ReadInt64(completeValue);
                _job.Report(done * 100.0 / _total);
            }
            return HResult.S_OK;
        }

        public int GetStream(uint index, out ISequentialOutStream? stream, int askExtractMode)
        {
            stream = null;
            if (_job.Token.IsCancellationRequested) return HResult.E_ABORT;
            if (askExtractMode != 0) return HResult.S_OK; // テスト・読み飛ばし

            try
            {
                string name = EntryPath(_archive, index, _archivePath);
                if (IsRootEntry(name)) return HResult.S_OK; // tar の「./」など、展開先そのもの
                string? target = SafeTarget(_destination, name);
                if (target is null)
                {
                    _result.Rejected++;
                    return HResult.S_OK; // 書き出さずに読み飛ばす
                }

                if (GetBool(_archive, index, SevenZipPropId.IsDir))
                {
                    Directory.CreateDirectory(target);
                    return HResult.S_OK;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                _job.Report(null, name);
                _currentPath = target;
                _currentTime = GetTime(_archive, index, SevenZipPropId.MTime);
                _current = new SevenZipOutStream(new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16));
                stream = _current;
                return HResult.S_OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _result.Errors.Add($"{ex.Message}");
                return HResult.S_OK;
            }
        }

        public int PrepareOperation(int askExtractMode) => HResult.S_OK;

        public int SetOperationResult(int opResult)
        {
            bool wrote = _current is not null;
            string? path = _currentPath;
            CloseCurrent();
            if (path is null) return HResult.S_OK;

            // NArchive::NExtract::NOperationResult: 0 = OK, 9 = パスワード違い, 2/3 = データ/CRC エラー
            if (opResult == 0)
            {
                if (wrote) _result.Files++;
                if (_currentTime is DateTime time)
                {
                    try { File.SetLastWriteTime(path, time); } catch { }
                }
            }
            else if (opResult == 9 || (_password is not null && opResult is 2 or 3))
            {
                WrongPassword = true;
                return HResult.E_ABORT;
            }
            else
            {
                string reason = opResult switch
                {
                    1 => "対応していない圧縮方式",
                    2 => "データの破損",
                    3 => "CRC エラー",
                    4 => "データがない",
                    5 => "途中で終わっている",
                    _ => $"エラー {opResult}",
                };
                _result.Errors.Add($"{Path.GetFileName(path)} ({reason})");
            }
            _currentPath = null;
            return HResult.S_OK;
        }

        public int CryptoGetTextPassword(out string? password)
        {
            _password ??= AskPasswordBlocking(_askPassword, _archivePath);
            password = _password;
            if (_password is null)
            {
                PasswordCanceled = true;
                return HResult.E_ABORT;
            }
            return HResult.S_OK;
        }

        internal void CloseCurrent()
        {
            _current?.Dispose();
            _current = null;
        }
    }

    // ---- 圧縮 (ZIP のみ) ----

    /// <summary>
    /// 選んだ項目を ZIP にまとめる。1 つなら「その名前.zip」、複数なら「親フォルダー名.zip」。
    /// 名前は UTF-8 で書く (今の Windows の Explorer・7-Zip などで文字化けしない)。
    /// </summary>
    public static Task<string> CompressAsync(IReadOnlyList<string> sources, Job job)
    {
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(sources[0]))
                        ?? throw new JobException("保存先のフォルダーが分かりません");
        string baseName = sources.Count == 1
            ? (Directory.Exists(sources[0]) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0])) : Path.GetFileNameWithoutExtension(sources[0]))
            : Path.GetFileName(parent);
        if (string.IsNullOrEmpty(baseName)) baseName = "圧縮";
        string zipPath = PathUtil.UniquePath(Path.Combine(parent, baseName + ".zip"));

        // まとめる対象を先に洗い出す (進み具合の分母と、作る ZIP 自身を入れないため)
        var files = new List<(string Full, string EntryName)>();
        var emptyDirs = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var source in sources)
        {
            job.Token.ThrowIfCancellationRequested();
            string root = Path.TrimEndingDirectorySeparator(source);
            string rootName = Path.GetFileName(root);
            if (Directory.Exists(root))
            {
                bool any = false;
                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    any = true;
                    files.Add((file, rootName + "/" + Path.GetRelativePath(root, file).Replace('\\', '/')));
                }
                foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        emptyDirs.Add(rootName + "/" + Path.GetRelativePath(root, dir).Replace('\\', '/') + "/");
                }
                if (!any && !Directory.EnumerateFileSystemEntries(root).Any()) emptyDirs.Add(rootName + "/");
            }
            else
            {
                files.Add((root, rootName));
            }
        }

        long total = Math.Max(1, files.Sum(f => { try { return new FileInfo(f.Full).Length; } catch { return 0; } }));
        long done = 0;
        var buffer = new byte[1 << 20];
        bool completed = false;
        try
        {
            using (var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (var dir in emptyDirs) zip.CreateEntry(dir);
                foreach (var (full, entryName) in files)
                {
                    job.Token.ThrowIfCancellationRequested();
                    job.Report(done * 100.0 / total, entryName);
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    try { entry.LastWriteTime = File.GetLastWriteTime(full); } catch { }
                    using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                    using var entryStream = entry.Open();
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        entryStream.Write(buffer, 0, read);
                        done += read;
                        job.Report(done * 100.0 / total);
                    }
                }
            }
            completed = true;
        }
        finally
        {
            // 途中で止まった ZIP は壊れているので消す (Hexa が今作ったファイル)
            if (!completed)
            {
                try { File.Delete(zipPath); } catch { }
            }
        }
        return Task.FromResult($"{Path.GetFileName(zipPath)} を作りました ({files.Count} 個のファイル)");
    }
}
