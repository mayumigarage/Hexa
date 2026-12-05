using System.Runtime.InteropServices;

namespace Hexa.Services;

/// <summary>
/// ドライブの操作: 取り出し、フォーマット (Windows の画面)、ネットワーク ドライブの割り当て・切断 (Windows の画面)。
/// どれも Windows に任せ、Hexa は呼び出すだけ。待ちの長い画面は別の STA スレッドで開く (Hexa の他のウィンドウを止めない)。
/// </summary>
public static class DriveService
{
    public static DriveType TypeOf(string root)
    {
        try { return new DriveInfo(root).DriveType; }
        catch (ArgumentException) { return DriveType.Unknown; }
    }

    /// <summary>取り出せるドライブ (USB メモリ・SD カード・DVD など)。</summary>
    public static bool CanEject(string root) => TypeOf(root) is DriveType.Removable or DriveType.CDRom;

    /// <summary>フォーマットできるドライブ。Windows が入っているドライブとネットワーク ドライブ・DVD は出さない。</summary>
    public static bool CanFormat(string root)
    {
        if (TypeOf(root) is not (DriveType.Fixed or DriveType.Removable)) return false;
        string system = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
        return !string.Equals(root, system, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNetwork(string root) => TypeOf(root) == DriveType.Network;

    /// <summary>取り出す。使用中などで取り出せないときは、Windows がそのことを知らせる。</summary>
    public static Task Eject(string root) => StaWorker.Run(() =>
    {
        dynamic shell = StaWorker.CreateShell();
        dynamic computer = shell.NameSpace(17); // ssfDRIVES (PC)
        dynamic? item = computer.ParseName(root);
        if (item is null) return 0;
        item.InvokeVerb("Eject");
        // 取り出しは非同期で進むので、ドライブが消えるか空になるまで少し待つ
        var deadline = Environment.TickCount64 + 8000;
        while (Environment.TickCount64 < deadline && IsReady(root)) StaWorker.PumpMessages(100);
        return 0;
    });

    static bool IsReady(string root)
    {
        try { return new DriveInfo(root).IsReady; }
        catch (Exception) { return false; }
    }

    /// <summary>Windows の「フォーマット」の画面を開き、閉じるまで待つ。</summary>
    public static Task Format(IntPtr owner, string root) => StaWorker.Run(() =>
    {
        uint index = (uint)(char.ToUpperInvariant(root[0]) - 'A');
        return SHFormatDrive(owner, index, SHFMT_ID_DEFAULT, 0);
    });

    /// <summary>Windows の「ネットワーク ドライブの割り当て」の画面。</summary>
    public static Task<string?> MapNetworkDrive(IntPtr owner) => StaWorker.Run(() =>
        Result(WNetConnectionDialog(owner, RESOURCETYPE_DISK), "ネットワーク ドライブを割り当てられませんでした"));

    /// <summary>Windows の「ネットワーク ドライブの切断」の画面 (切断するドライブを選ぶ)。</summary>
    public static Task<string?> DisconnectDialog(IntPtr owner) => StaWorker.Run(() =>
        Result(WNetDisconnectDialog(owner, RESOURCETYPE_DISK), "ネットワーク ドライブを切断できませんでした"));

    /// <summary>ネットワーク ドライブ root を切断する (次のサインインでもつながらないようにする。Explorer の「切断」と同じ)。</summary>
    public static Task<string?> Disconnect(string root) => Task.Run(() =>
    {
        string name = root.TrimEnd(Path.DirectorySeparatorChar);
        int error = WNetCancelConnection2(name, CONNECT_UPDATE_PROFILE, false);
        return error switch
        {
            0 => null,
            ERROR_OPEN_FILES or ERROR_DEVICE_IN_USE => $"{name} は使用中のため、切断できませんでした。開いているファイルを閉じてから、もう一度お試しください",
            _ => $"{name} を切断できませんでした ({new System.ComponentModel.Win32Exception(error).Message})",
        };
    });

    static string? Result(int error, string message) =>
        error is 0 or -1 /* キャンセル */ ? null : $"{message} ({new System.ComponentModel.Win32Exception(error).Message})";

    const uint SHFMT_ID_DEFAULT = 0xFFFF;
    const uint RESOURCETYPE_DISK = 1;
    const uint CONNECT_UPDATE_PROFILE = 1;
    const int ERROR_OPEN_FILES = 2401;
    const int ERROR_DEVICE_IN_USE = 2404;

    [DllImport("shell32.dll")]
    static extern uint SHFormatDrive(IntPtr hwnd, uint drive, uint fmtId, uint options);

    [DllImport("mpr.dll")]
    static extern int WNetConnectionDialog(IntPtr hwnd, uint type);

    [DllImport("mpr.dll")]
    static extern int WNetDisconnectDialog(IntPtr hwnd, uint type);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetCancelConnection2(string name, uint flags, bool force);
}
