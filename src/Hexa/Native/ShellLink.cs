using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Hexa.Native;

/// <summary>ショートカット (.lnk) のリンク先を読む。</summary>
internal static class ShellLink
{
    static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");

    /// <summary>メソッドの並び順は Windows SDK (shobjidl_core.h) と同じ。</summary>
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr pidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        [PreserveSig] int GetHotkey(out ushort hotkey);
        [PreserveSig] int SetHotkey(ushort hotkey);
        [PreserveSig] int GetShowCmd(out int showCmd);
        [PreserveSig] int SetShowCmd(int showCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        [PreserveSig] int Resolve(IntPtr hwnd, uint flags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    /// <summary>target を指すショートカットを lnkPath に作る。失敗はエラーメッセージで返す。</summary>
    public static string? Create(string lnkPath, string target)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink, throwOnError: true)!)!;
            var shellLink = (IShellLinkW)link;
            Marshal.ThrowExceptionForHR(shellLink.SetPath(target));
            if (Path.GetDirectoryName(target) is { } dir) shellLink.SetWorkingDirectory(dir);
            ((IPersistFile)link).Save(lnkPath, true);
            return null;
        }
        catch (Exception ex)
        {
            return $"ショートカットを作成できませんでした ({ex.Message})";
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    const uint SLGP_RAWPATH = 0x4;

    public static bool IsShortcut(string path) => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// リンク先のパス (環境変数は展開済み)。ファイル システム上の場所でないもの (コントロール パネルなど) や、
    /// 読めないショートカットは null。リンク先の存在は確かめない。
    /// </summary>
    public static string? GetTarget(string lnkPath)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellLink, throwOnError: true)!)!;
            ((IPersistFile)link).Load(lnkPath, 0); // STGM_READ
            var buffer = new StringBuilder(32768);
            if (((IShellLinkW)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, SLGP_RAWPATH) != 0) return null;
            string target = Environment.ExpandEnvironmentVariables(buffer.ToString());
            return target.Length > 0 ? target : null;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }
}
