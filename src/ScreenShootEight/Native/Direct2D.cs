using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenShootEight.Native;

/// <summary>
/// Disegna le emoji a colori con Direct2D e DirectWrite: GDI e GDI+ le disegnano solo in bianco e nero.
/// Le interfacce COM si chiamano dalla vtable, senza wrapper: servono pochi metodi e niente dipendenze.
/// Le fabbriche nascono alla prima emoji, così l'avvio del programma non paga nulla.
/// </summary>
internal static unsafe partial class Direct2D
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RenderTargetProperties
    {
        public int Type, PixelFormat, AlphaMode;
        public float DpiX, DpiY;
        public int Usage, MinLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorF(float r, float g, float b, float a)
    {
        public float R = r, G = g, B = b, A = a;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF(float left, float top, float right, float bottom)
    {
        public float Left = left, Top = top, Right = right, Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect(int left, int top, int right, int bottom)
    {
        public int Left = left, Top = top, Right = right, Bottom = bottom;
    }

    [LibraryImport("d2d1.dll")]
    private static partial int D2D1CreateFactory(int factoryType, in Guid riid, IntPtr options, out IntPtr factory);

    [LibraryImport("dwrite.dll")]
    private static partial int DWriteCreateFactory(int factoryType, in Guid riid, out IntPtr factory);

    private static readonly Guid IidD2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");
    private static readonly Guid IidDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");

    // Indici nella vtable (IUnknown occupa 0..2)
    private const int FactoryCreateDCRenderTarget = 16;
    private const int TargetCreateSolidColorBrush = 8, TargetDrawText = 27, TargetSetTextAntialiasMode = 34,
        TargetClear = 47, TargetBeginDraw = 48, TargetEndDraw = 49, TargetBindDC = 57;
    private const int WriteCreateTextFormat = 15;
    private const int FormatSetTextAlignment = 3, FormatSetParagraphAlignment = 4, FormatSetWordWrapping = 5;

    private static readonly Lock Gate = new();
    private static IntPtr _d2d, _dwrite, _target;
    private static bool _failed;

    private static void** Vtable(IntPtr unknown) => *(void***)unknown;

    private static void Release(IntPtr unknown)
    {
        if (unknown != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtable(unknown)[2])(unknown);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException(what, hr);
    }

    private static void EnsureFactories()
    {
        if (_target != IntPtr.Zero) return;
        Check(D2D1CreateFactory(1 /* multi thread */, IidD2D1Factory, IntPtr.Zero, out _d2d), "D2D1CreateFactory");
        Check(DWriteCreateFactory(0 /* condivisa */, IidDWriteFactory, out _dwrite), "DWriteCreateFactory");
        // Rendering software su un DC: per poche emoji piccole è più rapido che avviare la GPU
        var props = new RenderTargetProperties { Type = 1, PixelFormat = 87 /* B8G8R8A8 */, AlphaMode = 1 /* premoltiplicato */ };
        IntPtr target;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, RenderTargetProperties*, IntPtr*, int>)Vtable(_d2d)[FactoryCreateDCRenderTarget])(_d2d, &props, &target), "CreateDCRenderTarget");
        _target = target;
    }

    /// <summary>
    /// L'emoji (o un testo qualsiasi) a colori in una bitmap quadrata di <paramref name="size"/> pixel con trasparenza.
    /// null se Direct2D non è disponibile: chi chiama ripiega sul disegno in bianco e nero.
    /// </summary>
    public static Bitmap? RenderColorText(string text, int size, string fontName = "Segoe UI Emoji")
    {
        if (text.Length == 0 || size < 4) return null;
        lock (Gate)
        {
            if (_failed) return null;
            try
            {
                EnsureFactories();
                return Render(text, size, fontName);
            }
            catch (Exception ex)
            {
                _failed = true;
                App.Log.Error("Emoji a colori non disponibili (Direct2D)", ex);
                return null;
            }
        }
    }

    private static Bitmap Render(string text, int size, string fontName)
    {
        IntPtr format = IntPtr.Zero, brush = IntPtr.Zero;
        using var dib = new DibSurface(size, size);
        try
        {
            fixed (char* family = fontName)
            fixed (char* locale = "")
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)Vtable(_dwrite)[WriteCreateTextFormat])(
                    _dwrite, family, IntPtr.Zero, 400, 0, 5, size * 0.74f, locale, &format), "CreateTextFormat");
            }
            ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtable(format)[FormatSetTextAlignment])(format, 2 /* centro */);
            ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtable(format)[FormatSetParagraphAlignment])(format, 2 /* centro */);
            ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtable(format)[FormatSetWordWrapping])(format, 1 /* niente a capo */);

            var area = new Rect(0, 0, size, size);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Rect*, int>)Vtable(_target)[TargetBindDC])(_target, dib.Dc, &area), "BindDC");
            ((delegate* unmanaged[Stdcall]<IntPtr, void>)Vtable(_target)[TargetBeginDraw])(_target);
            ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Vtable(_target)[TargetSetTextAntialiasMode])(_target, 2 /* scala di grigi */);
            var clear = new ColorF(0, 0, 0, 0);
            ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void>)Vtable(_target)[TargetClear])(_target, &clear);
            var black = new ColorF(0, 0, 0, 1);
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, IntPtr, IntPtr*, int>)Vtable(_target)[TargetCreateSolidColorBrush])(_target, &black, IntPtr.Zero, &brush);
            if (hr >= 0)
            {
                var layout = new RectF(0, 0, size, size);
                fixed (char* chars = text)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, RectF*, IntPtr, int, int, void>)Vtable(_target)[TargetDrawText])(
                        _target, chars, (uint)text.Length, format, &layout, brush, 4 /* font a colori */, 0);
                }
            }
            int end = ((delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)Vtable(_target)[TargetEndDraw])(_target, null, null);
            Check(hr, "CreateSolidColorBrush");
            Check(end, "EndDraw");

            Gdi32.GdiFlush();
            var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            var data = result.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < size; y++)
                {
                    Buffer.MemoryCopy((byte*)dib.Bits + y * size * 4, (byte*)data.Scan0 + y * data.Stride, data.Stride, size * 4);
                }
            }
            finally
            {
                result.UnlockBits(data);
            }
            return result;
        }
        finally
        {
            Release(brush);
            Release(format);
        }
    }
}
