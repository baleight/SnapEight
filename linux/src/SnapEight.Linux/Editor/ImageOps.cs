using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SnapEight.Editor;

/// <summary>Operazioni che producono una nuova bitmap: ritaglio, ridimensionamento, rotazione, bordo, mosaico, sfocatura.</summary>
internal static class ImageOps
{
    public static Bitmap Crop(Bitmap source, Rectangle area)
    {
        area.Intersect(new Rectangle(Point.Empty, source.Size));
        if (area.Width < 1 || area.Height < 1) throw new ArgumentException("Area di ritaglio vuota", nameof(area));
        var result = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(source, new Rectangle(Point.Empty, area.Size), area, GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>
    /// Ritaglio inverso: toglie la striscia [start, start + length) (righe, o colonne se <paramref name="vertical"/>)
    /// e accosta le due parti rimaste. La striscia deve stare dentro l'immagine e lasciarne almeno un pixel.
    /// </summary>
    public static Bitmap CutOut(Bitmap source, int start, int length, bool vertical)
    {
        int size = vertical ? source.Width : source.Height;
        if (length < 1 || start < 0 || start + length > size || length >= size)
            throw new ArgumentException("Striscia da togliere non valida", nameof(length));
        var result = vertical
            ? new Bitmap(source.Width - length, source.Height, PixelFormat.Format32bppArgb)
            : new Bitmap(source.Width, source.Height - length, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        int end = start + length;
        if (vertical)
        {
            if (start > 0) g.DrawImage(source, new Rectangle(0, 0, start, source.Height), new Rectangle(0, 0, start, source.Height), GraphicsUnit.Pixel);
            if (end < size) g.DrawImage(source, new Rectangle(start, 0, size - end, source.Height), new Rectangle(end, 0, size - end, source.Height), GraphicsUnit.Pixel);
        }
        else
        {
            if (start > 0) g.DrawImage(source, new Rectangle(0, 0, source.Width, start), new Rectangle(0, 0, source.Width, start), GraphicsUnit.Pixel);
            if (end < size) g.DrawImage(source, new Rectangle(0, start, source.Width, size - end), new Rectangle(0, end, source.Width, size - end), GraphicsUnit.Pixel);
        }
        return result;
    }

    /// <summary>Dove finisce un punto dopo il ritaglio inverso: prima resta, dentro la striscia va sulla giunzione, dopo arretra.</summary>
    public static PointF CutOutPoint(PointF p, int start, int length, bool vertical)
    {
        float v = vertical ? p.X : p.Y;
        float moved = v <= start ? v : v < start + length ? start : v - length;
        return vertical ? new PointF(moved, p.Y) : new PointF(p.X, moved);
    }

    /// <summary>Vero se l'area sta tutta dentro la striscia tolta dal ritaglio inverso.</summary>
    public static bool InsideCut(RectangleF area, int start, int length, bool vertical) => vertical
        ? area.Left >= start && area.Right <= start + length
        : area.Top >= start && area.Bottom <= start + length;

    public static Bitmap Resize(Bitmap source, int width, int height)
    {
        var result = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }

    /// <summary>Rotazione di 90° in senso orario o antiorario.</summary>
    public static Bitmap Rotate(Bitmap source, bool clockwise)
    {
        var result = new Bitmap(source);
        result.RotateFlip(clockwise ? RotateFlipType.Rotate90FlipNone : RotateFlipType.Rotate270FlipNone);
        return result;
    }

    /// <summary>Dove finisce un punto dell'immagine dopo la rotazione di 90°.</summary>
    public static PointF RotatePoint(PointF p, Size sourceSize, bool clockwise) =>
        clockwise ? new PointF(sourceSize.Height - p.Y, p.X) : new PointF(p.Y, sourceSize.Width - p.X);

    /// <summary>Tela più grande e trasparente, con l'immagine di partenza disegnata in <paramref name="offset"/>.</summary>
    public static Bitmap ExpandCanvas(Bitmap source, Size size, Point offset)
    {
        var result = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(source, new Rectangle(offset, source.Size), new Rectangle(Point.Empty, source.Size), GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>Il rettangolo intero (in pixel) che contiene la tela e tutte le aree date.</summary>
    public static Rectangle CanvasToFit(Size canvas, IEnumerable<RectangleF> areas)
    {
        var union = new Rectangle(Point.Empty, canvas);
        foreach (var a in areas)
        {
            // RectangleF.IsEmpty vale anche per una linea orizzontale (altezza zero): qui si salta solo il "nessuna area"
            if (a == RectangleF.Empty || a.Width < 0 || a.Height < 0) continue;
            union = Rectangle.Union(union, Rectangle.FromLTRB(
                (int)MathF.Floor(a.Left), (int)MathF.Floor(a.Top), (int)MathF.Ceiling(a.Right), (int)MathF.Ceiling(a.Bottom)));
        }
        return union;
    }

    public static Bitmap AddBorder(Bitmap source, int thickness, Color color)
    {
        var result = new Bitmap(source.Width + thickness * 2, source.Height + thickness * 2, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.Clear(color);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(source, new Rectangle(thickness, thickness, source.Width, source.Height), new Rectangle(Point.Empty, source.Size), GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>Mosaico: l'area viene rimpicciolita (media dei colori) e ingrandita di nuovo a blocchi.</summary>
    public static Bitmap Pixelate(Bitmap source, Rectangle area, int blockSize)
    {
        int w = Math.Max(1, (int)Math.Ceiling(area.Width / (double)blockSize));
        int h = Math.Max(1, (int)Math.Ceiling(area.Height / (double)blockSize));
        using var small = Scale(source, area, w, h, InterpolationMode.HighQualityBilinear);
        var result = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(small, new Rectangle(0, 0, w * blockSize, h * blockSize), new Rectangle(0, 0, w, h), GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>Sfocatura: rimpicciolisce e ingrandisce due volte con interpolazione morbida. Veloce e non reversibile.</summary>
    public static Bitmap Blur(Bitmap source, Rectangle area, int radius)
    {
        int factor = Math.Max(2, radius);
        int w = Math.Max(1, area.Width / factor), h = Math.Max(1, area.Height / factor);
        using var small = Scale(source, area, w, h, InterpolationMode.HighQualityBicubic);
        using var medium = Scale(small, new Rectangle(0, 0, w, h), Math.Max(1, area.Width / 2), Math.Max(1, area.Height / 2), InterpolationMode.HighQualityBilinear);
        return Scale(medium, new Rectangle(Point.Empty, medium.Size), area.Width, area.Height, InterpolationMode.HighQualityBilinear);
    }

    private static Bitmap Scale(Bitmap source, Rectangle area, int width, int height, InterpolationMode interpolation)
    {
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = interpolation;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source, new Rectangle(0, 0, width, height), area.X, area.Y, area.Width, area.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }
}
