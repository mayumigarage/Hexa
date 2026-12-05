using Microsoft.Win32;

namespace Hexa.Services;

/// <summary>「新規作成」で作れるファイルの種類 (Windows の ShellNew の登録)。</summary>
/// <summary>
/// 「新規作成」で作れるファイルの種類。Template はテンプレート、Data は中身、Command は作るためのコマンド (%1 が新しいファイルのパス)。
/// どれもなければ空のファイル。ItemName は新しいファイルの名前 (拡張子なし)。
/// </summary>
public sealed record NewFileKind(string Extension, string TypeName, string ItemName, string? Template, byte[]? Data, string? Command);

/// <summary>
/// レジストリの HKCR\.拡張子\ShellNew (と HKCR\.拡張子\ProgID\ShellNew) から、Explorer の「新規作成」と同じ一覧を作る。
/// 空のファイル (NullFile)、テンプレート (FileName)、中身 (Data)、コマンド (Command) のものを扱う。
/// Windows の部品 (Handler) で作るもの (ショートカットの作成ウィザードなど) は出さない。
/// </summary>
public static class ShellNewService
{
    static Task<List<NewFileKind>>? _kinds;

    /// <summary>一覧 (初回だけレジストリを読む)。</summary>
    public static Task<List<NewFileKind>> GetKindsAsync() => _kinds ??= Task.Run(Load);

    static List<NewFileKind> Load()
    {
        var list = new List<NewFileKind>();
        var root = Registry.ClassesRoot;
        foreach (var ext in root.GetSubKeyNames())
        {
            if (!ext.StartsWith('.') || ext.Length < 2) continue;
            try
            {
                using var extKey = root.OpenSubKey(ext);
                if (extKey is null) continue;
                var kind = Read(extKey.OpenSubKey("ShellNew"), ext);
                if (kind is null && extKey.GetValue(null) is string progId && progId.Length > 0)
                {
                    kind = Read(extKey.OpenSubKey(Path.Combine(progId, "ShellNew")), ext);
                }
                if (kind is not null) list.Add(kind);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // 読めないキーは飛ばす
            }
        }
        return list
            .GroupBy(k => k.TypeName, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.First())
            .OrderBy(k => k.TypeName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static NewFileKind? Read(RegistryKey? key, string ext)
    {
        if (key is null) return null;
        using (key)
        {
            if (key.GetValue("Handler") is not null) return null;
            string typeName = Resource(key.GetValue("MenuText") as string) ?? Models.FileEntry.ShellTypeName(ext);
            string itemName = Resource(key.GetValue("ItemName") as string) is { Length: > 0 } item
                ? Path.GetFileNameWithoutExtension(item)
                : $"新規 {typeName}";
            string? command = (key.GetValue("Command") ?? key.GetValue("command")) as string;
            if (key.GetValue("NullFile") is not null) return new NewFileKind(ext, typeName, itemName, null, null, null);
            if (key.GetValue("FileName") is string template && template.Length > 0) return new NewFileKind(ext, typeName, itemName, template, null, null);
            switch (key.GetValue("Data"))
            {
                case byte[] bytes:
                    return new NewFileKind(ext, typeName, itemName, null, bytes, null);
                case string text:
                    return new NewFileKind(ext, typeName, itemName, null, System.Text.Encoding.UTF8.GetBytes(text), null);
            }
            if (!string.IsNullOrWhiteSpace(command)) return new NewFileKind(ext, typeName, itemName, null, null, command);
            return null;
        }
    }

    /// <summary>「@shell32.dll,-30397」のような書き方を、実際の文字にする。</summary>
    static string? Resource(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (!value.StartsWith('@')) return value;
        var buffer = new System.Text.StringBuilder(512);
        return Native.Win32.SHLoadIndirectString(value, buffer, buffer.Capacity, IntPtr.Zero) >= 0 ? buffer.ToString() : null;
    }

    /// <summary>Command の種類を作る: %1 を新しいファイルのパスにして実行する (作るのはそのアプリ)。</summary>
    public static string? RunCommand(NewFileKind kind, string path)
    {
        string command = Environment.ExpandEnvironmentVariables(kind.Command!).Trim();
        string exe, args;
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end < 0) return $"「{kind.TypeName}」を作るコマンドが読めません";
            exe = command[1..end];
            args = command[(end + 1)..].Trim();
        }
        else
        {
            int space = command.IndexOf(' ');
            exe = space < 0 ? command : command[..space];
            args = space < 0 ? "" : command[(space + 1)..].Trim();
        }
        args = args.Contains("%1") ? args.Replace("%1", path) : args;
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            });
            return null;
        }
        catch (Exception ex)
        {
            return $"「{kind.TypeName}」を作れませんでした ({ex.Message})";
        }
    }
}
