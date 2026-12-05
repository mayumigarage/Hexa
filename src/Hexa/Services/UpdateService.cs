using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Windows.Security.Credentials;

namespace Hexa.Services;

/// <summary>GitHub Releases にある新しい版。</summary>
public sealed record UpdateInfo(Version Version, string Tag, string Name, string Notes, string HtmlUrl, string AssetName, string AssetApiUrl, long AssetSize);

/// <summary>
/// アップデート。GitHub の mayumigarage/Hexa の Releases の最新版を見て、新しければ ZIP を取ってきて置き換える。
/// リポジトリが非公開の間は、設定画面で入れた GitHub のトークン (Windows の資格情報に保存) で読む。
/// 置き換えは Hexa が終わってから PowerShell の小さなスクリプトで行い、終わったら Hexa を起動し直す。
/// </summary>
public static class UpdateService
{
    public const string Repository = "mayumigarage/Hexa";
    const string VaultResource = "Hexa.GitHubToken";
    const string VaultUser = "github";

    /// <summary>自動で確かめる間隔。</summary>
    static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(24);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        // 別のホスト (ダウンロードの実体) へ移るときは、.NET が Authorization を付けずに送る
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Hexa-Updater", CurrentVersion.ToString(3)));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    /// <summary>動いている Hexa の版。</summary>
    public static Version CurrentVersion => typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>自動の確認で見つけた新しい版 (ウィンドウの上に案内を出す)。</summary>
    public static UpdateInfo? Available { get; private set; }

    /// <summary>自動の確認で新しい版が見つかった。</summary>
    public static event Action<UpdateInfo>? UpdateFound;

    // ---- トークン ----

    public static bool HasToken => ReadToken() is not null;

    static string? ReadToken()
    {
        try
        {
            var credential = new PasswordVault().Retrieve(VaultResource, VaultUser);
            credential.RetrievePassword();
            return string.IsNullOrWhiteSpace(credential.Password) ? null : credential.Password;
        }
        catch
        {
            return null; // 保存していない (Retrieve は見つからないと例外)
        }
    }

    /// <summary>GitHub のトークンを Windows の資格情報に保存する。空なら消す。</summary>
    public static void SaveToken(string? token)
    {
        var vault = new PasswordVault();
        try
        {
            foreach (var old in vault.FindAllByResource(VaultResource)) vault.Remove(old);
        }
        catch { }
        if (!string.IsNullOrWhiteSpace(token)) vault.Add(new PasswordCredential(VaultResource, VaultUser, token.Trim()));
    }

    // ---- 確認 ----

    /// <summary>
    /// 最新版を調べる。新しい版がなければ null。調べられなかったら例外 (メッセージは画面に出せる日本語)。
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        AddToken(request);

        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"GitHub に接続できませんでした。({ex.Message})", ex);
        }
        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(HasToken
                    ? "リリースが見つかりません。まだリリースがないか、トークンにこのリポジトリを読む権限がありません。"
                    : "リリースが見つかりません。リポジトリが非公開なら、下の「GitHub のトークン」を入れてください。");
            }
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                throw new InvalidOperationException("GitHub のトークンが正しくないか、期限が切れています。");
            }
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"GitHub から読めませんでした ({(int)response.StatusCode} {response.ReasonPhrase})。");
            }

            SettingsStore.Current.LastUpdateCheck = DateTime.UtcNow;
            SettingsStore.Save();

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            var root = json.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!TryParseVersion(tag, out var version)) throw new InvalidOperationException($"リリースの版「{tag}」を読めません (v1.2.3 の形にしてください)。");
            if (version <= Normalize(CurrentVersion)) return null;

            // 配る ZIP: 「Hexa-…-win-x64.zip」を優先し、なければ最初の ZIP
            JsonElement? asset = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                string name = a.GetProperty("name").GetString() ?? "";
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (asset is null || name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)) asset = a;
            }
            if (asset is not { } found) throw new InvalidOperationException($"{tag} に ZIP のファイルが付いていません。");

            return new UpdateInfo(
                version,
                tag,
                root.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } title ? title : tag,
                root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
                root.GetProperty("html_url").GetString() ?? "",
                found.GetProperty("name").GetString() ?? "",
                found.GetProperty("url").GetString() ?? "",
                found.GetProperty("size").GetInt64());
        }
    }

    /// <summary>起動のあと、前の確認から 1 日たっていれば、裏で調べる。見つかったら UpdateFound。</summary>
    public static async void CheckInBackground()
    {
        var s = SettingsStore.Current;
        if (!s.AutoCheckUpdates || DateTime.UtcNow - s.LastUpdateCheck < AutoCheckInterval) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            var info = await CheckAsync();
            if (info is null || info.Tag == SettingsStore.Current.SkippedUpdate) return;
            Available = info;
            UpdateFound?.Invoke(info);
        }
        catch (Exception ex)
        {
            App.Trace($"update check: {ex.Message}");
        }
    }

    /// <summary>この版は案内しない (「この版をスキップ」)。</summary>
    public static void Skip(UpdateInfo info)
    {
        SettingsStore.Current.SkippedUpdate = info.Tag;
        SettingsStore.Save();
        Available = null;
    }

    static void AddToken(HttpRequestMessage request)
    {
        if (ReadToken() is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        string text = tag.Trim().TrimStart('v', 'V');
        int dash = text.IndexOfAny(['-', '+']);
        if (dash >= 0) text = text[..dash];
        if (Version.TryParse(text, out var v))
        {
            version = Normalize(v);
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    /// <summary>1.2 と 1.2.0.0 を同じに比べられるよう、4 つの数にそろえる。</summary>
    static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    // ---- ダウンロードと置き換え ----

    /// <summary>新しい版の ZIP を取ってきて展開する。展開したフォルダー (中に Hexa.exe がある) を返す。</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken cancel = default)
    {
        string work = Path.Combine(SettingsStore.Folder, "update");
        if (Directory.Exists(work))
        {
            try { Directory.Delete(work, recursive: true); } catch { }
        }
        Directory.CreateDirectory(work);
        string zipPath = Path.Combine(work, "package.zip");

        using (var request = new HttpRequestMessage(HttpMethod.Get, info.AssetApiUrl))
        {
            // API の URL に application/octet-stream で頼むと、非公開のリポジトリでもファイルそのものが返る
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
            AddToken(request);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"{info.AssetName} を取得できませんでした ({(int)response.StatusCode} {response.ReasonPhrase})。");
            }
            long total = response.Content.Headers.ContentLength ?? info.AssetSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(zipPath);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                done += read;
                if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
            }
        }

        string extracted = Path.Combine(work, "files");
        await Task.Run(() => ExtractSafely(zipPath, extracted), cancel);
        File.Delete(zipPath);

        // ZIP の中が 1 つのフォルダーで包まれていれば、その中を使う
        string package = extracted;
        if (!File.Exists(Path.Combine(package, "Hexa.exe")))
        {
            var dirs = Directory.GetDirectories(extracted);
            if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], "Hexa.exe"))) package = dirs[0];
            else throw new InvalidOperationException($"{info.AssetName} の中に Hexa.exe がありません。");
        }
        return package;
    }

    /// <summary>展開先の外に書き出すもの (.. を含むパスなど) は拒む。</summary>
    static void ExtractSafely(string zipPath, string destination)
    {
        string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"ZIP に不正なパスがあります: {entry.FullName}");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>
    /// Hexa が終わるのを待って、展開したファイルで今の場所を上書きし、起動し直すスクリプトを動かす。
    /// 呼んだあと、すぐ Hexa を終わらせること。
    /// </summary>
    public static void StartInstaller(string package)
    {
        string install = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string exe = Environment.ProcessPath ?? Path.Combine(install, "Hexa.exe");
        string script = Path.Combine(SettingsStore.Folder, "update", "install.ps1");
        string log = Path.Combine(SettingsStore.Folder, "update", "install.log");
        File.WriteAllText(script, InstallScript, new System.Text.UTF8Encoding(true));

        bool needsAdmin = !CanWrite(install);
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = needsAdmin,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (needsAdmin) info.Verb = "runas"; // Program Files などに置いたときは、置き換えだけ管理者で
        string args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" -ProcessId {Environment.ProcessId} " +
                      $"-Source \"{package}\" -Target \"{install}\" -Exe \"{exe}\" -Log \"{log}\"" + (needsAdmin ? " -Elevated" : "");
        info.Arguments = args;
        Process.Start(info);
    }

    static bool CanWrite(string folder)
    {
        try
        {
            string probe = Path.Combine(folder, $".hexa-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>置き換えのスクリプト。古い版にだけあるファイルは消さない (設定は %LOCALAPPDATA% にあるので触らない)。</summary>
    const string InstallScript = """
        param([int]$ProcessId, [string]$Source, [string]$Target, [string]$Exe, [string]$Log, [switch]$Elevated)
        $ErrorActionPreference = 'Stop'
        function Write-Log($text) { Add-Content -LiteralPath $Log -Value ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) -Encoding UTF8 }
        try {
            Write-Log "waiting for $ProcessId"
            try { Wait-Process -Id $ProcessId -Timeout 60 -ErrorAction Stop } catch { }
            Start-Sleep -Milliseconds 500
            Write-Log "copy $Source -> $Target"
            robocopy $Source $Target /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }
            Write-Log "done"
        } catch {
            Write-Log "error: $_"
        }
        # 管理者で動いているときは、Explorer に起動させて、ふつうの権限の Hexa にする
        if ($Elevated) { Start-Process -FilePath explorer.exe -ArgumentList ('"{0}"' -f $Exe) } else { Start-Process -FilePath $Exe }
        """;
}
