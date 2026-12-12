using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenShootEight.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct BITMAPINFOHEADER
{
    public int biSize, biWidth, biHeight;
    public short biPlanes, biBitCount;
    public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BLENDFUNCTION
{
    public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
}

internal static partial class Gdi32
{
    public const int SRCCOPY = 0x00CC0020;

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("gdi32.dll")]
    public static partial IntPtr CreateCompatibleDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    public static partial IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [LibraryImport("gdi32.dll")]
    public static partial IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteObject(IntPtr ho);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, int rop);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GdiAlphaBlend(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, BLENDFUNCTION blend);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GdiFlush();
}

/// <summary>
/// Una bitmap GDI a 32 bit con il suo DC di memoria. BitBlt da e verso lo schermo è molto più veloce del disegno GDI+;
/// la stessa memoria è visibile anche come <see cref="Bitmap"/> per ritagli e ingrandimenti.
/// </summary>
internal sealed class DibSurface : IDisposable
{
    private readonly IntPtr _bitmap, _previous;
    private Bitmap? _wrapper;

    public IntPtr Dc { get; }
    public IntPtr Bits { get; }
    public int Width { get; }
    public int Height { get; }

    public DibSurface(int width, int height)
    {
        Width = width;
        Height = height;
        // Altezza negativa: righe dall'alto verso il basso, come System.Drawing
        var header = new BITMAPINFOHEADER { biSize = 40, biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        Dc = Gdi32.CreateCompatibleDC(IntPtr.Zero);
        _bitmap = Gdi32.CreateDIBSection(Dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (Dc == IntPtr.Zero || _bitmap == IntPtr.Zero)
        {
            if (Dc != IntPtr.Zero) Gdi32.DeleteDC(Dc);
            throw new OutOfMemoryException($"Bitmap {width}x{height} non creata");
        }
        Bits = bits;
        _previous = Gdi32.SelectObject(Dc, _bitmap);
    }

    /// <summary>La stessa memoria vista da System.Drawing (senza copia). Vale finché la superficie non è rilasciata.</summary>
    public Bitmap Bitmap
    {
        get
        {
            Gdi32.GdiFlush();
            return _wrapper ??= new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppRgb, Bits);
        }
    }

    public void Dispose()
    {
        _wrapper?.Dispose();
        Gdi32.SelectObject(Dc, _previous);
        Gdi32.DeleteObject(_bitmap);
        Gdi32.DeleteDC(Dc);
    }
}
