using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>ファイルを関連付けで開く、Explorer に渡す。</summary>
public static class ShellLauncher
{
    const int ERROR_NO_ASSOCIATION = 1155;
    const int ERROR_CANCELLED = 1223;

    /// <summary>関連付けられたアプリで開く。失敗したらエラーメッセージを返す。</summary>
    public static string? Open(string path)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            });
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_NO_ASSOCIATION)
        {
            // 関連付けがなければ「プログラムから開く」を出す
            return Start("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            return null;
        }
        catch (Exception ex)
        {
            return $"開けませんでした: {Path.GetFileName(path)} ({ex.Message})";
        }
    }

    static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".msi", ".com", ".scr",
    };

    /// <summary>「管理者として実行」を出す種類 (プログラムと、プログラムへのショートカット)。</summary>
    public static bool IsRunnable(string path)
    {
        if (RunnableExtensions.Contains(Path.GetExtension(path))) return true;
        return ShellLink.IsShortcut(path) && ShellLink.GetTarget(path) is { } target && RunnableExtensions.Contains(Path.GetExtension(target));
    }

    /// <summary>管理者として実行する (UAC の確認が出る)。取り消しはエラーにしない。</summary>
    public static string? RunAsAdmin(string path)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            });
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
        {
            return null;
        }
        catch (Exception ex)
        {
            return $"管理者として実行できませんでした: {Path.GetFileName(path)} ({ex.Message})";
        }
    }

    /// <summary>Explorer でフォルダーを開く。selectPath を渡すと、その項目を選んだ状態で開く。</summary>
    public static string? OpenInExplorer(string folder, string? selectPath)
    {
        if (selectPath is not null) return Start("explorer.exe", $"/select,\"{selectPath}\"");
        if (folder.Length == 0) return Start("explorer.exe", "shell:MyComputerFolder");
        return Start("explorer.exe", $"\"{folder}\"");
    }

    /// <summary>Windows 標準の「別のプログラムを選択」画面を出す。選んだアプリでそのまま開く。</summary>
    public static string? OpenWith(IntPtr owner, string path)
    {
        var info = new Win32.OPENASINFO
        {
            pcszFile = path,
            oaifInFlags = Win32.OAIF_ALLOW_REGISTRATION | Win32.OAIF_REGISTER_EXT | Win32.OAIF_EXEC,
        };
        int hr = Win32.SHOpenWithDialog(owner, ref info);
        // キャンセルは HRESULT_FROM_WIN32(ERROR_CANCELLED)
        if (hr >= 0 || hr == unchecked((int)0x800704C7)) return null;
        return $"「プログラムから開く」を表示できませんでした: {Path.GetFileName(path)} (0x{hr:X8})";
    }

    /// <summary>Windows 標準のプロパティ画面を出す。複数のときは「まとめたプロパティ」を出す。</summary>
    public static string? ShowProperties(IntPtr owner, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        // シェルの場所 (hexa-shell:…) は、パスでなく項目の ID で開く
        if (paths.Count == 1 && !ShellFolders.IsShellPath(paths[0]))
        {
            return Win32.SHObjectProperties(owner, Win32.SHOP_FILEPATH, paths[0], null)
                ? null
                : $"プロパティを表示できませんでした: {paths[0]}";
        }

        var pidls = new IntPtr[paths.Count];
        IntPtr dataObject = IntPtr.Zero;
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                int hr = Win32.SHParseDisplayName(ShellFolders.ToParsing(paths[i]), IntPtr.Zero, out pidls[i], 0, out _);
                if (hr < 0) return $"プロパティを表示できませんでした: {paths[i]} (0x{hr:X8})";

            }
            int result = Win32.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var items);
            if (result >= 0)
            {
                Guid bhid = Win32.BHID_DataObject;
                Guid iid = Win32.IID_IDataObject;
                result = items.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out dataObject);
                Marshal.ReleaseComObject(items);
            }
            if (result >= 0) result = Win32.SHMultiFileProperties(dataObject, 0);
            return result >= 0 ? null : $"プロパティを表示できませんでした (0x{result:X8})";
        }
        finally
        {
            if (dataObject != IntPtr.Zero) Marshal.Release(dataObject);
            foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl);
        }
    }

    static string? Start(string fileName, string arguments)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return $"起動できませんでした: {fileName} ({ex.Message})";
        }
    }
}
