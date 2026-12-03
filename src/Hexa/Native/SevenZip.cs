using System.Runtime.InteropServices;

namespace Hexa.Native;

// 同梱した 7-Zip の 7z.dll を、Hexa のプロセスの中から直接呼ぶための宣言。
// インターフェースの GUID とメソッドの並び順は 7-Zip のソース (CPP/7zip/IStream.h, Archive/IArchive.h,
// IPassword.h, IProgress.h) と同じ。COM から呼べるよう public にしている。

/// <summary>PROPVARIANT。64 ビットでは 24 バイト (値の部分が 16 バイト)。</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct PropVariant
{
    public const ushort VT_EMPTY = 0;
    public const ushort VT_BSTR = 8;
    public const ushort VT_BOOL = 11;
    public const ushort VT_UI4 = 19;
    public const ushort VT_UI8 = 21;
    public const ushort VT_FILETIME = 64;

    [FieldOffset(0)] public ushort VarType;
    [FieldOffset(8)] public IntPtr Pointer;
    [FieldOffset(8)] public long Int64;
    [FieldOffset(8)] public uint UInt32;
    [FieldOffset(8)] public short Bool;

    public readonly string? AsString() => VarType == VT_BSTR && Pointer != IntPtr.Zero ? Marshal.PtrToStringBSTR(Pointer) : null;
    public readonly bool AsBool() => VarType == VT_BOOL && Bool != 0;
    public readonly ulong? AsUInt64() => VarType switch
    {
        VT_UI8 => (ulong)Int64,
        VT_UI4 => UInt32,
        _ => null,
    };
    public readonly DateTime? AsFileTime()
    {
        if (VarType != VT_FILETIME || Int64 <= 0) return null;
        try { return DateTime.FromFileTime(Int64); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant value);

    public void Clear() => PropVariantClear(ref this);
}

public static class SevenZipPropId
{
    public const uint Path = 3;
    public const uint Name = 4;
    public const uint IsDir = 6;
    public const uint Size = 7;
    public const uint Attrib = 9;
    public const uint MTime = 12;
    public const uint Encrypted = 15;
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300010000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISequentialInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300020000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISequentialOutStream
{
    [PreserveSig] int Write(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
    [PreserveSig] int Seek(long offset, uint seekOrigin, IntPtr newPosition);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IArchiveOpenCallback
{
    [PreserveSig] int SetTotal(IntPtr files, IntPtr bytes);
    [PreserveSig] int SetCompleted(IntPtr files, IntPtr bytes);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600300000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IArchiveOpenVolumeCallback
{
    [PreserveSig] int GetProperty(uint propId, IntPtr value);
    [PreserveSig] int GetStream([MarshalAs(UnmanagedType.LPWStr)] string name, out IInStream? stream);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600200000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IArchiveExtractCallback
{
    // IProgress
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
    // IArchiveExtractCallback
    [PreserveSig] int GetStream(uint index, out ISequentialOutStream? stream, int askExtractMode);
    [PreserveSig] int PrepareOperation(int askExtractMode);
    [PreserveSig] int SetOperationResult(int opResult);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000500100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICryptoGetTextPassword
{
    [PreserveSig] int CryptoGetTextPassword([MarshalAs(UnmanagedType.BStr)] out string? password);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInArchive
{
    [PreserveSig] int Open(IInStream stream, ref ulong maxCheckStartPosition, IArchiveOpenCallback? openCallback);
    [PreserveSig] int Close();
    [PreserveSig] int GetNumberOfItems(out uint count);
    [PreserveSig] int GetProperty(uint index, uint propId, ref PropVariant value);
    [PreserveSig] int Extract(IntPtr indices, uint count, int testMode, IArchiveExtractCallback callback);
    [PreserveSig] int GetArchiveProperty(uint propId, ref PropVariant value);
    [PreserveSig] int GetNumberOfProperties(out uint count);
    [PreserveSig] int GetPropertyInfo(uint index, [MarshalAs(UnmanagedType.BStr)] out string? name, out uint propId, out ushort varType);
    [PreserveSig] int GetNumberOfArchiveProperties(out uint count);
    [PreserveSig] int GetArchivePropertyInfo(uint index, [MarshalAs(UnmanagedType.BStr)] out string? name, out uint propId, out ushort varType);
}

public static class HResult
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_ABORT = unchecked((int)0x80004004);
    public const int E_FAIL = unchecked((int)0x80004005);
}

/// <summary>ファイルを 7z.dll に読ませるストリーム。</summary>
public sealed unsafe class SevenZipInStream(FileStream stream) : IInStream, ISequentialInStream, IDisposable
{
    public int Read(IntPtr data, uint size, IntPtr processedSize)
    {
        try
        {
            int total = 0;
            var span = new Span<byte>((void*)data, (int)size);
            while (total < span.Length)
            {
                int read = stream.Read(span[total..]);
                if (read == 0) break;
                total += read;
            }
            if (processedSize != IntPtr.Zero) Marshal.WriteInt32(processedSize, total);
            return HResult.S_OK;
        }
        catch (Exception)
        {
            return HResult.E_FAIL;
        }
    }

    public int Seek(long offset, uint seekOrigin, IntPtr newPosition)
    {
        try
        {
            long position = stream.Seek(offset, (SeekOrigin)seekOrigin);
            if (newPosition != IntPtr.Zero) Marshal.WriteInt64(newPosition, position);
            return HResult.S_OK;
        }
        catch (Exception)
        {
            return HResult.E_FAIL;
        }
    }

    public void Dispose() => stream.Dispose();
}

/// <summary>7z.dll が書き出すデータを受け取るストリーム。</summary>
public sealed unsafe class SevenZipOutStream(Stream stream) : ISequentialOutStream, IDisposable
{
    public Stream Stream => stream;

    public int Write(IntPtr data, uint size, IntPtr processedSize)
    {
        try
        {
            stream.Write(new ReadOnlySpan<byte>((void*)data, (int)size));
            if (processedSize != IntPtr.Zero) Marshal.WriteInt32(processedSize, (int)size);
            return HResult.S_OK;
        }
        catch (Exception)
        {
            return HResult.E_FAIL;
        }
    }

    public void Dispose() => stream.Dispose();
}

/// <summary>7z.dll の読み込みと、対応形式の一覧。</summary>
public static unsafe class SevenZipLibrary
{
    public sealed record Format(string Name, Guid ClassId, string[] Extensions);

    static readonly object Gate = new();
    static bool _loaded;
    static delegate* unmanaged[Stdcall]<Guid*, Guid*, IntPtr*, int> _createObject;
    static List<Format> _formats = [];

    static readonly Guid IID_IInArchive = new("23170F69-40C1-278A-0000-000600600000");

    public static string DllPath => Path.Combine(AppContext.BaseDirectory, "ThirdParty", "7-Zip", "7z.dll");

    public static IReadOnlyList<Format> Formats
    {
        get
        {
            EnsureLoaded();
            return _formats;
        }
    }

    static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            if (!File.Exists(DllPath)) throw new FileNotFoundException("7z.dll が見つかりません。Hexa を入れ直してください。", DllPath);

            IntPtr lib = NativeLibrary.Load(DllPath);
            _createObject = (delegate* unmanaged[Stdcall]<Guid*, Guid*, IntPtr*, int>)NativeLibrary.GetExport(lib, "CreateObject");
            var getNumberOfFormats = (delegate* unmanaged[Stdcall]<uint*, int>)NativeLibrary.GetExport(lib, "GetNumberOfFormats");
            var getHandlerProperty2 = (delegate* unmanaged[Stdcall]<uint, uint, PropVariant*, int>)NativeLibrary.GetExport(lib, "GetHandlerProperty2");

            uint count;
            if (getNumberOfFormats(&count) != 0) count = 0;
            var formats = new List<Format>();
            for (uint i = 0; i < count; i++)
            {
                PropVariant name = default, id = default, ext = default;
                try
                {
                    // NArchive::NHandlerPropID: kName = 0, kClassID = 1, kExtension = 2
                    getHandlerProperty2(i, 0, &name);
                    getHandlerProperty2(i, 1, &id);
                    getHandlerProperty2(i, 2, &ext);
                    if (id.VarType != PropVariant.VT_BSTR || id.Pointer == IntPtr.Zero) continue;
                    var classId = new Guid(new ReadOnlySpan<byte>((void*)id.Pointer, 16));
                    var extensions = (ext.AsString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    formats.Add(new Format(name.AsString() ?? "", classId, extensions));
                }
                finally
                {
                    name.Clear();
                    id.Clear();
                    ext.Clear();
                }
            }
            _formats = formats;
            _loaded = true;
        }
    }

    public static IInArchive CreateArchive(Guid classId)
    {
        EnsureLoaded();
        Guid iid = IID_IInArchive;
        IntPtr ptr;
        int hr = _createObject(&classId, &iid, &ptr);
        if (hr != 0 || ptr == IntPtr.Zero) Marshal.ThrowExceptionForHR(hr == 0 ? HResult.E_FAIL : hr);
        try
        {
            return (IInArchive)Marshal.GetObjectForIUnknown(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }
}
