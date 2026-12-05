using System.Runtime.InteropServices;
using Hexa.Native;

namespace Hexa.Services;

/// <summary>「送る」の送り先 1 つ。Path は SendTo フォルダーの中の項目か、ドライブのルート。</summary>
public sealed record SendToTarget(string Name, string Path, bool IsDrive);

/// <summary>
/// Explorer の「送る」。送り先は SendTo フォルダー (shell:sendto) の項目と、リムーバブル ドライブ。
/// 送る処理は Explorer と同じく、送り先のドロップ処理 (IDropTarget) に選んだ項目を落として任せる
/// (ZIP への圧縮、デスクトップへのショートカット、メールなども、それぞれ Windows の処理が動く)。
/// </summary>
public static class SendToService
{
    public static List<SendToTarget> GetTargets()
    {
        var list = new List<SendToTarget>();
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                list.Add(new SendToTarget(DisplayName(info.FullName), info.FullName, false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        list.Sort((a, b) => Win32.StrCmpLogicalW(a.Name, b.Name));

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Removable || !drive.IsReady) continue;
                string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "リムーバブル ディスク" : drive.VolumeLabel;
                list.Add(new SendToTarget($"{label} ({drive.Name.TrimEnd('\\')})", drive.Name, true));
            }
            catch (IOException)
            {
            }
        }
        return list;
    }

    /// <summary>Explorer に出る名前 (「圧縮 (zip 形式) フォルダー」など。ショートカットは拡張子なし)。</summary>
    static string DisplayName(string path)
    {
        var info = new Win32.SHFILEINFO();
        if (Win32.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(), SHGFI_DISPLAYNAME) != IntPtr.Zero
            && !string.IsNullOrEmpty(info.szDisplayName))
        {
            return info.szDisplayName;
        }
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    const uint SHGFI_DISPLAYNAME = 0x200;

    /// <summary>送る。UI スレッド (STA) から呼ぶ。失敗はエラーメッセージで返す。</summary>
    public static string? Send(IntPtr owner, SendToTarget target, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        IntPtr dataObject = IntPtr.Zero;
        IDropTarget? dropTarget = null;
        var pidls = new IntPtr[paths.Count];
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                Check(Win32.SHParseDisplayName(paths[i], IntPtr.Zero, out pidls[i], 0, out _));
            }
            Check(Win32.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var items));
            Guid bhidData = Win32.BHID_DataObject, iidData = Win32.IID_IDataObject;
            int hr = items.BindToHandler(IntPtr.Zero, ref bhidData, ref iidData, out dataObject);
            Marshal.ReleaseComObject(items);
            Check(hr);

            Guid iidItem = ShellNative.IID_IShellItem;
            Check(ShellNative.SHCreateItemFromParsingName(target.Path, IntPtr.Zero, ref iidItem, out var targetItem));
            Guid bhidUi = BHID_SFUIObject, iidDrop = IID_IDropTarget;
            hr = targetItem.BindToHandler(IntPtr.Zero, ref bhidUi, ref iidDrop, out var dropPtr);
            Marshal.ReleaseComObject(targetItem);
            Check(hr);
            dropTarget = (IDropTarget)Marshal.GetObjectForIUnknown(dropPtr);
            Marshal.Release(dropPtr);

            // 移動にはしない (送るはコピー。ショートカットを作る送り先のためにリンクも許す)
            uint effect = DROPEFFECT_COPY | DROPEFFECT_LINK;
            var point = new POINTL();
            Check(dropTarget.DragEnter(dataObject, MK_LBUTTON, point, ref effect));
            if (effect == 0)
            {
                dropTarget.DragLeave();
                return $"「{target.Name}」には送れません";
            }
            Check(dropTarget.Drop(dataObject, MK_LBUTTON, point, ref effect));
            return null;
        }
        catch (Exception ex)
        {
            return $"「{target.Name}」に送れませんでした ({ex.Message})";
        }
        finally
        {
            if (dropTarget is not null) Marshal.ReleaseComObject(dropTarget);
            if (dataObject != IntPtr.Zero) Marshal.Release(dataObject);
            foreach (var pidl in pidls) if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    const uint MK_LBUTTON = 0x1;
    const uint DROPEFFECT_COPY = 1;
    const uint DROPEFFECT_LINK = 4;
    static readonly Guid BHID_SFUIObject = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    static readonly Guid IID_IDropTarget = new("00000122-0000-0000-C000-000000000046");

    [StructLayout(LayoutKind.Sequential)]
    struct POINTL
    {
        public int X;
        public int Y;
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropTarget
    {
        [PreserveSig] int DragEnter(IntPtr dataObject, uint keyState, POINTL point, ref uint effect);
        [PreserveSig] int DragOver(uint keyState, POINTL point, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IntPtr dataObject, uint keyState, POINTL point, ref uint effect);
    }
}
