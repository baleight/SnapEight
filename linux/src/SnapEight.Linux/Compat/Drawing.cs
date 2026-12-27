// Le classi di GDI+ usate dai file condivisi con la versione Windows (Drawables, Stamps, ImageOps…), sopra Skia.
// Solo ciò che serve davvero: stessi nomi e stesso comportamento, così quei file restano uguali sui due sistemi.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace System.Drawing.Drawing2D
{
    internal enum SmoothingMode { Default, HighSpeed, HighQuality, None, AntiAlias }
    internal enum PixelOffsetMode { Default, HighSpeed, HighQuality, None, Half }
    internal enum InterpolationMode { Default, Low, High, Bilinear, Bicubic, NearestNeighbor, HighQualityBilinear, HighQualityBicubic }
    internal enum CompositingMode { SourceOver, SourceCopy }
    internal enum CombineMode { Replace, Intersect }
    internal enum WrapMode { Tile, TileFlipX, TileFlipY, TileFlipXY, Clamp }
    internal enum LineJoin { Miter, Bevel, Round }
    internal enum LineCap { Flat, Square, Round }
    internal enum DashStyle { Solid, Dash, Dot }
    internal enum FillMode { Alternate, Winding }

    internal sealed class GraphicsState(int count, Action restore)
    {
        public int Count { get; } = count;
        public Action RestoreModes { get; } = restore;
    }

    /// <summary>Punta di freccia: larghezza e altezza in multipli dello spessore della penna.</summary>
    internal sealed class AdjustableArrowCap(float width, float height, bool isFilled)
    {
        public float Width { get; } = width;
        public float Height { get; } = height;
        public bool Filled { get; } = isFilled;
    }

    internal sealed class Matrix(float m11, float m12, float m21, float m22, float dx, float dy) : IDisposable
    {
        public Matrix() : this(1, 0, 0, 1, 0, 0) { }
        public float[] Elements { get; } = [m11, m12, m21, m22, dx, dy];
        internal SKMatrix ToSkia() => new(Elements[0], Elements[2], Elements[4], Elements[1], Elements[3], Elements[5], 0, 0, 1);
        public void Dispose() { }
    }

    internal sealed class GraphicsPath : IDisposable
    {
        internal SKPath Path { get; private set; } = new();
        private bool _open;

        public GraphicsPath(FillMode mode = FillMode.Alternate) => FillMode = mode;

        public FillMode FillMode
        {
            get => Path.FillType == SKPathFillType.EvenOdd ? FillMode.Alternate : FillMode.Winding;
            set => Path.FillType = value == FillMode.Alternate ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
        }

        public int PointCount => Path.PointCount;

        public PointF[] PathPoints => [.. Path.Points.Select(p => new PointF(p.X, p.Y))];

        /// <summary>I tratti aperti consecutivi si collegano, come in GDI+.</summary>
        private void Connect(float x, float y)
        {
            if (!_open) Path.MoveTo(x, y);
            else if (Path.LastPoint != new SKPoint(x, y)) Path.LineTo(x, y);
            _open = true;
        }

        public void StartFigure() => _open = false;

        public void AddLine(PointF a, PointF b)
        {
            Connect(a.X, a.Y);
            Path.LineTo(b.X, b.Y);
        }

        public void AddLine(float x1, float y1, float x2, float y2) => AddLine(new PointF(x1, y1), new PointF(x2, y2));

        public void AddLines(PointF[] points)
        {
            Connect(points[0].X, points[0].Y);
            foreach (var p in points.AsSpan(1)) Path.LineTo(p.X, p.Y);
        }

        public void AddBezier(PointF a, PointF b, PointF c, PointF d)
        {
            Connect(a.X, a.Y);
            Path.CubicTo(b.X, b.Y, c.X, c.Y, d.X, d.Y);
        }

        /// <summary>Curva cardinale per i punti dati.</summary>
        public void AddCurve(PointF[] p, float tension)
        {
            Connect(p[0].X, p[0].Y);
            float k = tension / 3f;
            for (int i = 0; i < p.Length - 1; i++)
            {
                PointF before = p[Math.Max(0, i - 1)], a = p[i], b = p[i + 1], after = p[Math.Min(p.Length - 1, i + 2)];
                Path.CubicTo(a.X + k * (b.X - before.X), a.Y + k * (b.Y - before.Y), b.X - k * (after.X - a.X), b.Y - k * (after.Y - a.Y), b.X, b.Y);
            }
        }

        public void AddArc(float x, float y, float w, float h, float start, float sweep)
        {
            Path.ArcTo(new SKRect(x, y, x + w, y + h), start, sweep, !_open);
            _open = true;
        }

        public void AddArc(RectangleF r, float start, float sweep) => AddArc(r.X, r.Y, r.Width, r.Height, start, sweep);

        public void AddRectangle(RectangleF r)
        {
            Path.AddRect(new SKRect(r.Left, r.Top, r.Right, r.Bottom));
            _open = false;
        }

        public void AddEllipse(RectangleF r)
        {
            // Il verso di GDI+: con la regola "Winding" una forma unita al cerchio (il segnaposto) non deve bucarlo
            Path.AddOval(new SKRect(r.Left, r.Top, r.Right, r.Bottom), SKPathDirection.CounterClockwise);
            _open = false;
        }

        public void AddEllipse(float x, float y, float w, float h) => AddEllipse(new RectangleF(x, y, w, h));

        public void AddPolygon(PointF[] points)
        {
            Path.AddPoly([.. points.Select(p => new SKPoint(p.X, p.Y))], true);
            _open = false;
        }

        public void AddPath(GraphicsPath other, bool connect)
        {
            Path.AddPath(other.Path);
            _open = false;
        }

        public void AddString(string text, FontFamily family, int style, float size, RectangleF area, StringFormat? format)
        {
            using var font = new Font(family.Name, size, (FontStyle)style, GraphicsUnit.Pixel);
            TextLayout.Create(text, font, area.Width, format).AddTo(Path, area, format);
            _open = false;
        }

        public void CloseFigure()
        {
            Path.Close();
            _open = false;
        }

        public void Transform(Matrix matrix) => Path.Transform(matrix.ToSkia());

        public RectangleF GetBounds()
        {
            var b = Path.TightBounds;
            return RectangleF.FromLTRB(b.Left, b.Top, b.Right, b.Bottom);
        }

        public bool IsVisible(PointF p) => Path.Contains(p.X, p.Y);
        public bool IsVisible(float x, float y) => Path.Contains(x, y);

        public bool IsOutlineVisible(PointF p, Pen pen)
        {
            using var paint = pen.CreatePaint(true);
            using var outline = new SKPath();
            return paint.GetFillPath(Path, outline) && outline.Contains(p.X, p.Y);
        }

        public object Clone()
        {
            var copy = new GraphicsPath();
            copy.Path.Dispose();
            copy.Path = new SKPath(Path);
            return copy;
        }

        public void Dispose() => Path.Dispose();
    }
}

namespace System.Drawing.Text
{
    internal enum TextRenderingHint { SystemDefault, SingleBitPerPixelGridFit, AntiAlias, AntiAliasGridFit, ClearTypeGridFit }
}

namespace System.Drawing.Imaging
{
    internal enum PixelFormat { Format32bppArgb, Format24bppRgb }
    internal enum ImageLockMode { ReadOnly = 1, WriteOnly = 2, ReadWrite = 3 }
    internal enum ImageFormat { Png, Jpeg, Bmp, Webp }

    /// <summary>I pixel come li vedono i file condivisi: B, G, R, A non premoltiplicati (o B, G, R a 24 bit).</summary>
    internal sealed class BitmapData
    {
        public IntPtr Scan0 { get; init; }
        public int Stride { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        internal Rectangle Area { get; init; }
        internal ImageLockMode Mode { get; init; }
        internal PixelFormat Format { get; init; }
    }

    internal sealed class ColorMatrix
    {
        public float Matrix00 { get; set; } = 1;
        public float Matrix11 { get; set; } = 1;
        public float Matrix22 { get; set; } = 1;
        public float Matrix33 { get; set; } = 1;
    }

    internal sealed class ImageAttributes : IDisposable
    {
        internal ColorMatrix? Matrix { get; private set; }
        public void SetColorMatrix(ColorMatrix matrix) => Matrix = matrix;
        /// <summary>I bordi non si mescolano mai con l'esterno: è già il comportamento di Skia con l'area di origine.</summary>
        public void SetWrapMode(WrapMode mode) { }
        public void Dispose() { }
    }
}

namespace System.Drawing
{
    internal enum GraphicsUnit { World, Display, Pixel, Point }
    internal enum StringAlignment { Near, Center, Far }
    [Flags] internal enum StringFormatFlags { None = 0, NoWrap = 0x1000 }
    [Flags] internal enum FontStyle { Regular = 0, Bold = 1, Italic = 2 }
    internal enum RotateFlipType { Rotate90FlipNone, Rotate180FlipNone, Rotate270FlipNone, RotateNoneFlipX }

    internal abstract class Image : IDisposable
    {
        public abstract int Width { get; }
        public abstract int Height { get; }
        public Size Size => new(Width, Height);

        /// <exception cref="ArgumentException">Il contenuto non è un'immagine leggibile (come in GDI+).</exception>
        public static Image FromStream(Stream stream)
        {
            using var data = SKData.Create(stream);
            using var codec = data is null ? null : SKCodec.Create(data);
            if (codec is null) throw new ArgumentException("Immagine non riconosciuta");
            // Le misure si controllano prima di riservare la memoria
            SnapEight.Output.ImageWriter.CheckSize(codec.Info.Width, codec.Info.Height);
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                bitmap.Dispose();
                throw new ArgumentException("Immagine non leggibile: " + result);
            }
            return new Bitmap(Upright(bitmap, codec.EncodedOrigin));
        }

        /// <summary>Le foto dei telefoni dicono nell'EXIF come vanno girate.</summary>
        private static SKBitmap Upright(SKBitmap source, SKEncodedOrigin origin)
        {
            int degrees = origin switch { SKEncodedOrigin.RightTop => 90, SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.LeftBottom => 270, _ => 0 };
            return degrees == 0 ? source : Bitmap.Turn(source, degrees, false);
        }

        public abstract void Dispose();
    }

    internal sealed class Bitmap : Image
    {
        private SKBitmap _pixels;
        private SKImage? _image;

        public Bitmap(int width, int height, PixelFormat format = PixelFormat.Format32bppArgb)
        {
            if (width <= 0 || height <= 0) throw new ArgumentException($"Misure non valide: {width}x{height}");
            _pixels = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _pixels.Erase(format == PixelFormat.Format24bppRgb ? SKColors.Black : SKColors.Transparent);
            PixelFormat = format;
        }

        public Bitmap(Image source) : this(((Bitmap)source)._pixels.Copy()) => PixelFormat = ((Bitmap)source).PixelFormat;

        internal Bitmap(SKBitmap pixels) => _pixels = pixels;

        public PixelFormat PixelFormat { get; }
        public override int Width => _pixels.Width;
        public override int Height => _pixels.Height;

        /// <summary>I pixel per scriverci: l'immagine pronta per il disegno si rifà.</summary>
        internal SKBitmap Writable()
        {
            _image?.Dispose();
            _image = null;
            return _pixels;
        }

        internal SKBitmap Pixels => _pixels;

        /// <summary>
        /// La copia immutabile da disegnare. Si tiene finché i pixel non cambiano, così la scheda video la carica una volta sola;
        /// chi l'ha già registrata in un disegno la conserva anche se la bitmap viene liberata.
        /// </summary>
        internal SKImage Drawable => _image ??= SKImage.FromBitmap(_pixels);

        public Color GetPixel(int x, int y)
        {
            var c = _pixels.GetPixel(x, y);
            return Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
        }

        /// <summary>Copia di una parte dell'immagine.</summary>
        public Bitmap Clone(Rectangle area, PixelFormat format)
        {
            var part = new Bitmap(area.Width, area.Height, format);
            using var target = part._pixels.PeekPixels();
            using var source = _pixels.PeekPixels();
            source.ReadPixels(target.Info, target.GetPixels(), target.RowBytes, area.X, area.Y);
            return part;
        }

        public void SetPixel(int x, int y, Color color) => Writable().SetPixel(x, y, color.ToSkia());

        public BitmapData LockBits(Rectangle area, ImageLockMode mode, PixelFormat format)
        {
            int stride = format == PixelFormat.Format32bppArgb ? area.Width * 4 : (area.Width * 3 + 3) & ~3;
            IntPtr memory = Marshal.AllocHGlobal(Math.Max(1, (nint)stride * area.Height));
            if ((mode & ImageLockMode.ReadOnly) != 0) Read(area, memory, stride, format);
            return new BitmapData { Scan0 = memory, Stride = stride, Width = area.Width, Height = area.Height, Area = area, Mode = mode, Format = format };
        }

        private unsafe void Read(Rectangle area, IntPtr memory, int stride, PixelFormat format)
        {
            if (format == PixelFormat.Format32bppArgb)
            {
                var info = new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using var map = _pixels.PeekPixels();
                if (!map.ReadPixels(info, memory, stride, area.X, area.Y)) throw new InvalidOperationException("Lettura dei pixel fallita");
                return;
            }
            for (int y = 0; y < area.Height; y++)
            {
                byte* from = (byte*)_pixels.GetAddress(area.X, area.Y + y), to = (byte*)memory + (nint)y * stride;
                for (int x = 0; x < area.Width; x++, from += 4, to += 3) (to[0], to[1], to[2]) = (from[0], from[1], from[2]);
            }
        }

        public void UnlockBits(BitmapData data)
        {
            if ((data.Mode & ImageLockMode.WriteOnly) != 0)
            {
                var info = new SKImageInfo(data.Width, data.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using var source = new SKPixmap(info, data.Scan0, data.Stride);
                using var target = Writable().PeekPixels();
                using var part = target.ExtractSubset(new SKRectI(data.Area.Left, data.Area.Top, data.Area.Right, data.Area.Bottom));
                if (part is null || !source.ReadPixels(part)) throw new InvalidOperationException("Scrittura dei pixel fallita");
            }
            Marshal.FreeHGlobal(data.Scan0);
        }

        public void RotateFlip(RotateFlipType type)
        {
            var turned = Turn(Writable(), type switch
            {
                RotateFlipType.Rotate90FlipNone => 90,
                RotateFlipType.Rotate180FlipNone => 180,
                RotateFlipType.Rotate270FlipNone => 270,
                _ => 0,
            }, type == RotateFlipType.RotateNoneFlipX);
            _pixels = turned;
        }

        /// <summary>Gira i pixel a quarti di giro o a specchio e libera la bitmap di partenza.</summary>
        internal static unsafe SKBitmap Turn(SKBitmap source, int degrees, bool mirror)
        {
            int w = source.Width, h = source.Height;
            bool swap = degrees is 90 or 270;
            var result = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, SKColorType.Bgra8888, SKAlphaType.Premul));
            uint* from = (uint*)source.GetPixels(), to = (uint*)result.GetPixels();
            int fromStride = source.RowBytes / 4, toStride = result.RowBytes / 4;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var (tx, ty) = degrees switch { 90 => (h - 1 - y, x), 180 => (w - 1 - x, h - 1 - y), 270 => (y, w - 1 - x), _ => (mirror ? w - 1 - x : x, y) };
                    to[(nint)ty * toStride + tx] = from[(nint)y * fromStride + x];
                }
            }
            source.Dispose();
            return result;
        }

        public void Save(Stream stream, ImageFormat format, int quality = 90)
        {
            if (format == ImageFormat.Bmp)
            {
                SaveBmp(stream);
                return;
            }
            using var map = _pixels.PeekPixels();
            using var data = format switch
            {
                // Compressione media: la massima raddoppia il tempo di salvataggio per pochi KB
                ImageFormat.Png => map.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, 5)),
                ImageFormat.Webp => map.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 60)),
                _ => map.Encode(new SKJpegEncoderOptions(quality)),
            };
            if (data is null) throw new IOException("Codifica dell'immagine fallita");
            data.SaveTo(stream);
        }

        public void Save(string path, ImageFormat format, int quality = 90)
        {
            using var file = File.Create(path);
            Save(file, format, quality);
        }

        /// <summary>BMP a 24 bit, dal basso verso l'alto: Skia non lo scrive.</summary>
        private void SaveBmp(Stream stream)
        {
            var data = LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, true);
                int size = data.Stride * Height;
                writer.Write("BM"u8);
                foreach (int v in (int[])[54 + size, 0, 54, 40, Width, Height, 1 | 24 << 16, 0, size, 3780, 3780, 0, 0]) writer.Write(v);
                var row = new byte[data.Stride];
                for (int y = Height - 1; y >= 0; y--)
                {
                    Marshal.Copy(data.Scan0 + (nint)y * data.Stride, row, 0, row.Length);
                    writer.Write(row);
                }
            }
            finally
            {
                UnlockBits(data);
            }
        }

        public override void Dispose()
        {
            _image?.Dispose();
            _image = null;
            _pixels.Dispose();
        }
    }

    internal abstract class Brush : IDisposable
    {
        internal abstract SKPaint CreatePaint(bool antialias);
        public virtual void Dispose() { }
    }

    internal sealed class SolidBrush(Color color) : Brush
    {
        public Color Color { get; set; } = color;
        internal override SKPaint CreatePaint(bool antialias) => new() { Color = Color.ToSkia(), IsAntialias = antialias, Style = SKPaintStyle.Fill };
    }

    internal sealed class TextureBrush(Bitmap tile) : Brush
    {
        private readonly SKImage _tile = SKImage.FromBitmap(tile.Pixels);
        internal override SKPaint CreatePaint(bool antialias) => new() { Shader = _tile.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat) };
        public override void Dispose() => _tile.Dispose();
    }

    internal static class Brushes
    {
        public static Brush White { get; } = new SolidBrush(Color.White);
        public static Brush Black { get; } = new SolidBrush(Color.Black);
        public static Brush Red { get; } = new SolidBrush(Color.Red);
        public static Brush Lime { get; } = new SolidBrush(Color.Lime);
        public static Brush Blue { get; } = new SolidBrush(Color.Blue);
        public static Brush Orange { get; } = new SolidBrush(Color.Orange);
        public static Brush LightGray { get; } = new SolidBrush(Color.LightGray);
        public static Brush LightYellow { get; } = new SolidBrush(Color.LightYellow);
        public static Brush DimGray { get; } = new SolidBrush(Color.DimGray);
        public static Brush Gold { get; } = new SolidBrush(Color.Gold);
    }

    internal static class Pens
    {
        public static Pen White { get; } = new(Color.White);
        public static Pen Black { get; } = new(Color.Black);
    }

    internal sealed class Pen(Color color, float width = 1f) : IDisposable
    {
        public Color Color { get; set; } = color;
        public float Width { get; set; } = width;
        public LineJoin LineJoin { get; set; }
        public LineCap StartCap { get; set; }
        public LineCap EndCap { get; set; }
        public DashStyle DashStyle { get; set; }
        public AdjustableArrowCap? CustomStartCap { get; set; }
        public AdjustableArrowCap? CustomEndCap { get; set; }

        internal SKPaint CreatePaint(bool antialias)
        {
            var paint = new SKPaint
            {
                Color = Color.ToSkia(),
                IsAntialias = antialias,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Width,
                StrokeMiter = 10,
                StrokeJoin = LineJoin switch { LineJoin.Round => SKStrokeJoin.Round, LineJoin.Bevel => SKStrokeJoin.Bevel, _ => SKStrokeJoin.Miter },
                StrokeCap = StartCap switch { LineCap.Round => SKStrokeCap.Round, LineCap.Square => SKStrokeCap.Square, _ => SKStrokeCap.Butt },
            };
            float w = Math.Max(1f, Width);
            if (DashStyle == DashStyle.Dash) paint.PathEffect = SKPathEffect.CreateDash([3 * w, w], 0);
            else if (DashStyle == DashStyle.Dot) paint.PathEffect = SKPathEffect.CreateDash([w, w], 0);
            return paint;
        }

        public void Dispose() { }
    }

    internal sealed class FontFamily(string name)
    {
        public string Name { get; } = name;
    }

    internal sealed class Font : IDisposable
    {
        public Font(string name, float size, GraphicsUnit unit) : this(name, size, FontStyle.Regular, unit) { }

        public Font(string name, float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Pixel)
        {
            Name = name;
            Size = size;
            Style = style;
            Skia = Fonts.Create(name, unit == GraphicsUnit.Point ? size * 96f / 72f : size, style);
        }

        public Font(Font other, FontStyle style) : this(other.Name, other.Skia.Size, style) { }

        public string Name { get; }
        public float Size { get; }
        public FontStyle Style { get; }
        public FontFamily FontFamily => new(Name);
        internal SKFont Skia { get; }
        public int Height => (int)MathF.Ceiling(LineHeight);
        internal float LineHeight => Skia.Metrics.Descent - Skia.Metrics.Ascent + Skia.Metrics.Leading;
        public void Dispose() => Skia.Dispose();
    }

    internal sealed class StringFormat : IDisposable
    {
        public StringAlignment Alignment { get; set; }
        public StringAlignment LineAlignment { get; set; }
        public StringFormatFlags FormatFlags { get; set; }
        public void Dispose() { }
    }

    internal sealed class Region(Rectangle area) : IDisposable
    {
        internal Rectangle Area { get; } = area;
        internal Rectangle Hole { get; private set; }
        public void Exclude(Rectangle hole) => Hole = hole;
        public void Dispose() { }
    }

    internal static class SkiaColors
    {
        public static SKColor ToSkia(this Color c) => new(c.R, c.G, c.B, c.A);
    }

    /// <summary>I colori derivati di Windows Forms che servono ai timbri.</summary>
    internal static class ControlPaint
    {
        public static Color Dark(Color c, float amount)
        {
            // Come Windows Forms: dal colore scurito di un terzo in giù
            float k = 0.667f * (1 - amount);
            return Color.FromArgb(c.A, (int)(c.R * k), (int)(c.G * k), (int)(c.B * k));
        }
    }
}
