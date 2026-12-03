using System.Text.Json;

namespace Hexa.Services;

public sealed class AppSettings
{
    public List<string> Pinned { get; set; } = [];
    /// <summary>旧版の「最後に開いていたフォルダー」。Tabs が空のときだけ使う。</summary>
    public string? LastPath { get; set; }
    /// <summary>開いているタブのフォルダー (左から順に)。PC は空文字。</summary>
    public List<string> Tabs { get; set; } = [];
    public bool Compact { get; set; }
    public bool SidebarOpen { get; set; } = true;
    /// <summary>「合計サイズ」の列 (ストレージ解析) を出す。</summary>
    public bool ShowFolderSizes { get; set; }
    public double TerminalHeight { get; set; } = 260;
}

/// <summary>%LOCALAPPDATA%\Hexa\settings.json に設定を保存する。</summary>
public static class SettingsStore
{
    public static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hexa");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Current { get; private set; } = new();

    /// <summary>ピン留めが変わった (すべてのウィンドウの左側一覧を更新する)。</summary>
    public static event EventHandler? PinnedChanged;

    /// <summary>表示の設定 (コンパクト、サイドバー、合計サイズ) が変わった。すべてのウィンドウに反映する。</summary>
    public static event EventHandler? ViewChanged;

    public static void Load()
    {
        if (!File.Exists(FilePath)) return;
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 壊れた設定ファイルは上書きで消さず、退避しておく
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
            Current = new();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Current, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
        }
    }

    public static bool IsPinned(string path) =>
        Current.Pinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    public static void SetPinned(string path, bool pinned)
    {
        if (string.IsNullOrEmpty(path) || IsPinned(path) == pinned) return;
        if (pinned) Current.Pinned.Add(path);
        else Current.Pinned.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Save();
        PinnedChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ChangeView(Action<AppSettings> change)
    {
        change(Current);
        Save();
        ViewChanged?.Invoke(null, EventArgs.Empty);
    }
}
