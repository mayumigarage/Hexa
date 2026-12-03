using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Hexa.Native;

/// <summary>
/// Windows 標準の疑似コンソール (ConPTY) でシェルを動かす。
/// 出力は VT のエスケープ シーケンスを含む文字列で、xterm.js がそのまま描く。
/// Output と Exited は裏のスレッドで発生する。
/// </summary>
public sealed class PseudoConsole : IDisposable
{
    const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    static readonly IntPtr PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;

    [StructLayout(LayoutKind.Sequential)]
    struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll")]
    static extern int CreatePseudoConsole(COORD size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr pseudoConsole);

    [DllImport("kernel32.dll")]
    static extern int ResizePseudoConsole(IntPtr pseudoConsole, COORD size);

    [DllImport("kernel32.dll")]
    static extern void ClosePseudoConsole(IntPtr pseudoConsole);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
        IntPtr previousValue, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string? applicationName, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint creationFlags, IntPtr environment, string? currentDirectory,
        ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(IntPtr process, uint exitCode);

    readonly IntPtr _pseudoConsole;
    readonly IntPtr _process;
    readonly FileStream _input;
    readonly FileStream _output;
    readonly object _gate = new();
    bool _disposed;

    public event Action<string>? Output;
    public event Action? Exited;

    PseudoConsole(IntPtr pseudoConsole, IntPtr process, FileStream input, FileStream output)
    {
        _pseudoConsole = pseudoConsole;
        _process = process;
        _input = input;
        _output = output;
    }

    public static PseudoConsole Start(string commandLine, string? workingDirectory, int columns, int rows)
    {
        if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0)
            || !CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0))
        {
            throw new Win32Exception();
        }

        var size = new COORD { X = (short)Math.Clamp(columns, 2, short.MaxValue), Y = (short)Math.Clamp(rows, 1, short.MaxValue) };
        int hr = CreatePseudoConsole(size, inputRead, outputWrite, 0, out var hpc);
        // 疑似コンソール側に渡した端は、こちらでは閉じる
        inputRead.Dispose();
        outputWrite.Dispose();
        if (hr != 0)
        {
            inputWrite.Dispose();
            outputRead.Dispose();
            Marshal.ThrowExceptionForHR(hr);
        }

        IntPtr listSize = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
        IntPtr list = Marshal.AllocHGlobal(listSize);
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref listSize)
                || !UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hpc, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception();
            }

            var startup = new STARTUPINFOEX { lpAttributeList = list };
            startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            string? dir = workingDirectory is { Length: > 0 } && Directory.Exists(workingDirectory) ? workingDirectory : null;
            if (!CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, dir, ref startup, out var pi))
            {
                var error = new Win32Exception();
                ClosePseudoConsole(hpc);
                inputWrite.Dispose();
                outputRead.Dispose();
                throw error;
            }
            CloseHandle(pi.hThread);

            var console = new PseudoConsole(hpc, pi.hProcess,
                new FileStream(inputWrite, FileAccess.Write, 1, false),
                new FileStream(outputRead, FileAccess.Read, 1, false));
            console.StartThreads();
            return console;
        }
        finally
        {
            DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
        }
    }

    void StartThreads()
    {
        new Thread(ReadLoop) { IsBackground = true, Name = "Hexa terminal output" }.Start();
        new Thread(() =>
        {
            WaitForSingleObject(_process, 0xFFFFFFFF);
            Exited?.Invoke();
        }) { IsBackground = true, Name = "Hexa terminal wait" }.Start();
    }

    void ReadLoop()
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[16 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        try
        {
            int read;
            while ((read = _output.Read(bytes, 0, bytes.Length)) > 0)
            {
                // 文字の途中で切れた UTF-8 は、次の読み込みとつなげてから文字にする
                int count = decoder.GetChars(bytes, 0, read, chars, 0, flush: false);
                if (count > 0) Output?.Invoke(new string(chars, 0, count));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    public void Write(string text)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(text);
                _input.Write(data, 0, data.Length);
                _input.Flush();
            }
            catch (IOException)
            {
            }
        }
    }

    public void Resize(int columns, int rows)
    {
        lock (_gate)
        {
            if (_disposed || columns < 2 || rows < 1) return;
            ResizePseudoConsole(_pseudoConsole, new COORD { X = (short)columns, Y = (short)rows });
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        // ClosePseudoConsole は出力を読み切るまで待つことがあるので、裏のスレッドで閉じる
        new Thread(() =>
        {
            try
            {
                ClosePseudoConsole(_pseudoConsole);
                if (WaitForSingleObject(_process, 2000) != 0) TerminateProcess(_process, 1);
                CloseHandle(_process);
                _input.Dispose();
                _output.Dispose();
            }
            catch (Exception ex)
            {
                App.Log(ex);
            }
        }) { IsBackground = true }.Start();
    }
}
