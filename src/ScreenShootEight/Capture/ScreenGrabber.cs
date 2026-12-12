using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ScreenShootEight.Native;

namespace ScreenShootEight.Capture;

/// <summary>Il puntatore del mouse al momento della cattura: immagine e posizione sullo schermo dell'angolo in alto a sinistra.</summary>
internal sealed record CursorImage(Bitmap Image, Point Position) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

/// <summary>Il risultato di una cattura, pronto per le destinazioni. Chi lo riceve non deve tenere l'immagine: se serve, la copia.</summary>
internal sealed class CaptureResult(Bitmap image, string title, string process, DateTime time) : IDisposable
{
    public Bitmap Image { get; } = image;
    public string Title { get; } = title;
    public string Process { get; } = process;
    public DateTime Time { get; } = time;
    /// <summary>Il file da cui viene l'immagine o in cui è stata salvata.</summary>
    public string? FilePath { get; set; }

    public void Dispose() => Image.Dispose();
}

internal static class ScreenGrabber
{
    /// <summary>Tutti i monitor in una sola bitmap (BitBlt GDI); le coordinate sono pixel fisici.</summary>
    public static DibSurface CaptureVirtualScreen(Rectangle virtualScreen)
    {
        var surface = new DibSurface(virtualScreen.Width, virtualScreen.Height);
        IntPtr screen = Gdi32.GetDC(IntPtr.Zero);
        try
        {
            // Con il DWM sempre attivo (Windows 10/11) SRCCOPY cattura già lo schermo composto, finestre trasparenti comprese
            if (!Gdi32.BitBlt(surface.Dc, 0, 0, surface.Width, surface.Height, screen, virtualScreen.X, virtualScreen.Y, Gdi32.SRCCOPY))
            {
                throw new System.ComponentModel.Win32Exception();
            }
            return surface;
        }
        catch
        {
            surface.Dispose();
            throw;
        }
        finally
        {
            Gdi32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static CursorImage? CaptureCursor()
    {
        var info = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        if (!User32.GetCursorInfo(ref info) || (info.flags & User32.CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero) return null;

        IntPtr copy = User32.CopyIcon(info.hCursor);
        if (copy == IntPtr.Zero) return null;
        try
        {
            if (!User32.GetIconInfo(copy, out ICONINFO iconInfo)) return null;
            if (iconInfo.hbmMask != IntPtr.Zero) User32.DeleteObject(iconInfo.hbmMask);
            if (iconInfo.hbmColor != IntPtr.Zero) User32.DeleteObject(iconInfo.hbmColor);

            using var icon = Icon.FromHandle(copy);
            var image = icon.ToBitmap();
            return new CursorImage(image, new Point(info.ptScreenPos.X - iconInfo.xHotspot, info.ptScreenPos.Y - iconInfo.yHotspot));
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
        finally
        {
            User32.DestroyIcon(copy);
        }
    }

    /// <summary>
    /// Ritaglia una regione (coordinate dello schermo) dalla bitmap congelata. Le zone fuori da ogni monitor restano trasparenti.
    /// </summary>
    public static Bitmap Crop(Bitmap screen, Rectangle virtualScreen, Rectangle region, IEnumerable<Rectangle> monitors, CursorImage? cursor)
    {
        region.Intersect(virtualScreen);
        if (region.Width < 1 || region.Height < 1) throw new ArgumentException("Regione vuota", nameof(region));

        var result = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        foreach (var monitor in monitors)
        {
            var part = Rectangle.Intersect(monitor, region);
            if (part.IsEmpty) continue;
            var source = new Rectangle(part.X - virtualScreen.X, part.Y - virtualScreen.Y, part.Width, part.Height);
            var target = new Rectangle(part.X - region.X, part.Y - region.Y, part.Width, part.Height);
            g.DrawImage(screen, target, source, GraphicsUnit.Pixel);
        }

        if (cursor is not null)
        {
            g.CompositingMode = CompositingMode.SourceOver;
            g.DrawImageUnscaled(cursor.Image, cursor.Position.X - region.X, cursor.Position.Y - region.Y);
        }
        return result;
    }
}
