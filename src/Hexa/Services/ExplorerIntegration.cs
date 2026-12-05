using Microsoft.Win32;

namespace Hexa.Services;

/// <summary>
/// Explorer の右クリックメニューに「Hexa で開く」を足す / 外す (HKCU\Software\Classes。このユーザーだけ、管理者権限は要らない)。
/// フォルダー・フォルダーの何もない所・ドライブに出す。選ぶと Hexa をそのパスつきで起動し、動いている Hexa の新しいタブで開く。
/// Windows 11 では、右クリックの「その他のオプションを確認」(Shift+F10) の中に出る。
/// </summary>
public static class ExplorerIntegration
{
    const string VerbName = "Hexa";
    const string MenuText = "Hexa で開く";

    /// <summary>メニューを足す場所 (キー) と、渡すパスの書き方。</summary>
    static readonly (string Key, string Argument)[] Targets =
    [
        (@"Software\Classes\Directory\shell\" + VerbName, "%V"),
        (@"Software\Classes\Directory\Background\shell\" + VerbName, "%V"),
        (@"Software\Classes\Drive\shell\" + VerbName, "%V"),
    ];

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Targets[0].Key + @"\command");
                return key?.GetValue(null) is string;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>登録・解除する。失敗したらその理由。</summary>
    public static string? Set(bool enabled)
    {
        try
        {
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Hexa の場所が分かりません");
                foreach (var (keyPath, argument) in Targets)
                {
                    using var key = Registry.CurrentUser.CreateSubKey(keyPath);
                    key.SetValue(null, MenuText);
                    key.SetValue("Icon", $"\"{exe}\",0");
                    using var command = key.CreateSubKey("command");
                    command.SetValue(null, $"\"{exe}\" \"{argument}\"");
                }
            }
            else
            {
                foreach (var (keyPath, _) in Targets) Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            }
            return null;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return ex.Message;
        }
    }

    /// <summary>登録してあれば、今の Hexa の場所で登録し直す (Hexa を別の場所へ移したときのため)。</summary>
    public static void Refresh()
    {
        if (IsEnabled) Set(true);
    }
}
