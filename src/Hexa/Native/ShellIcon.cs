using System.Runtime.InteropServices;

namespace Hexa.Native;

/// <summary>
/// Windows が出すファイルのアイコン (ショートカットならリンク先のアプリの絵) を、BGRA の画素で取り出す。
/// StorageFile の縮小表示は .lnk / .url のアイコンを返さないことがあるので、IShellItemImageFactory を使う。
/// </summary>
public static class ShellIcon
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bitmap);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    /// <summary>アイコンの画素 (上から下、BGRA・乗算済みアルファ)。取れなければ null。</summary>
    public static (byte[] Pixels, int Width, int Height)? GetPixels(string path, int size)
    {
        // インターネット ショートカット (.url) は、シェルに頼むと白い紙の絵になることがある。
        // 中に書かれたアイコン (IconFile、Steam のゲームなど) を読む。書かれていなければ Hexa の記号のまま。
        if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
        {
            string? iconFile = UrlIconFile(path);
            return iconFile is null ? null : GetPixelsCore(iconFile, size);
        }
        return GetPixelsCore(path, size);
    }

    /// <summary>.url の IconFile (あるファイルだけ)。</summary>
    static string? UrlIconFile(string path)
    {
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (!line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase)) continue;
                string file = Environment.ExpandEnvironmentVariables(line["IconFile=".Length..].Trim().Trim('"'));
                return File.Exists(file) ? file : null;
            }
        }
        catch (Exception)
        {
            // 読めなければ記号のまま
        }
        return null;
    }

    static (byte[] Pixels, int Width, int Height)? GetPixelsCore(string path, int size)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbitmap) < 0 || hbitmap == IntPtr.Zero)
                return null;
            if (GetObject(hbitmap, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight == 0) return null;
            int width = bm.bmWidth, height = Math.Abs(bm.bmHeight);
            var info = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // 上から下
                biPlanes = 1,
                biBitCount = 32,
            };
            var pixels = new byte[width * height * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                if (GetDIBits(dc, hbitmap, 0, (uint)height, pixels, ref info, 0) == 0) return null;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
            // アルファのない (すべて 0 の) 絵は、不透明として扱う
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return (pixels, width, height);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }
}
