using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SkiaSharp;

namespace System.Drawing;

/// <summary>
/// <c>Graphics</c> di GDI+ sopra un <see cref="SKCanvas"/>. La differenza che conta è il mezzo pixel: di base GDI+ mette
/// il centro dei pixel sulle coordinate intere, Skia sul mezzo. Figure e linee si spostano quindi di 0,5 px (dello schermo),
/// salvo con <see cref="PixelOffsetMode.Half"/>. Immagini e testo no: a scala 1:1 devono cadere esattamente sui pixel.
/// </summary>
internal sealed class Graphics : IDisposable
{
    private readonly SKCanvas _canvas;
    private readonly bool _owned;
    private readonly SKMatrix _base;

    public Graphics(SKCanvas canvas) : this(canvas, false) { }

    private Graphics(SKCanvas canvas, bool owned)
    {
        _canvas = canvas;
        _owned = owned;
        _base = canvas.TotalMatrix;
    }

    public static Graphics FromImage(Image image) => new(new SKCanvas(((Bitmap)image).Writable()), true);

    public SmoothingMode SmoothingMode { get; set; }
    public PixelOffsetMode PixelOffsetMode { get; set; }
    public InterpolationMode InterpolationMode { get; set; }
    public CompositingMode CompositingMode { get; set; }
    public TextRenderingHint TextRenderingHint { get; set; }

    private bool Smooth => SmoothingMode is SmoothingMode.AntiAlias or SmoothingMode.HighQuality;
    private SKBlendMode Blend => CompositingMode == CompositingMode.SourceCopy ? SKBlendMode.Src : SKBlendMode.SrcOver;

    // ---- stato e trasformazioni ------------------------------------------------------------

    public GraphicsState Save()
    {
        var (smoothing, offset, interpolation, compositing, hint) = (SmoothingMode, PixelOffsetMode, InterpolationMode, CompositingMode, TextRenderingHint);
        return new GraphicsState(_canvas.Save(), () =>
            (SmoothingMode, PixelOffsetMode, InterpolationMode, CompositingMode, TextRenderingHint) = (smoothing, offset, interpolation, compositing, hint));
    }

    public void Restore(GraphicsState state)
    {
        _canvas.RestoreToCount(state.Count);
        state.RestoreModes();
    }

    public void TranslateTransform(float dx, float dy) => _canvas.Translate(dx, dy);
    public void ScaleTransform(float sx, float sy) => _canvas.Scale(sx, sy);
    public void RotateTransform(float degrees) => _canvas.RotateDegrees(degrees);
    public void ResetTransform() => _canvas.SetMatrix(_base);

    public Matrix Transform
    {
        get
        {
            var m = _canvas.TotalMatrix;
            return new Matrix(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY);
        }
    }

    public void SetClip(GraphicsPath path, CombineMode mode = CombineMode.Intersect) => _canvas.ClipPath(path.Path, SKClipOperation.Intersect, true);
    public void SetClip(RectangleF r) => _canvas.ClipRect(Rect(r));

    // ---- figure ----------------------------------------------------------------------------

    private static SKRect Rect(RectangleF r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private void Shape(Action draw)
    {
        if (PixelOffsetMode is PixelOffsetMode.Half or PixelOffsetMode.HighQuality)
        {
            draw();
            return;
        }
        // Senza antialias un centro esattamente sul bordo sinistro è dentro per GDI+ e fuori per Skia: un soffio in meno di mezzo pixel
        float shift = Smooth ? 0.5f : 0.49f;
        int count = _canvas.Save();
        _canvas.SetMatrix(_canvas.TotalMatrix.PostConcat(SKMatrix.CreateTranslation(shift, shift)));
        draw();
        _canvas.RestoreToCount(count);
    }

    private void Fill(Brush brush, Action<SKPaint> draw)
    {
        using var paint = brush.CreatePaint(Smooth);
        paint.BlendMode = Blend;
        Shape(() => draw(paint));
    }

    private void Stroke(Pen pen, Action<SKPaint> draw)
    {
        using var paint = pen.CreatePaint(Smooth);
        paint.BlendMode = Blend;
        Shape(() => draw(paint));
    }

    public void Clear(Color color) => _canvas.Clear(color.ToSkia());

    public void FillPath(Brush brush, GraphicsPath path) => Fill(brush, paint => _canvas.DrawPath(path.Path, paint));

    public void FillRectangle(Brush brush, RectangleF r) => Fill(brush, paint => _canvas.DrawRect(Rect(r), paint));
    public void FillRectangle(Brush brush, float x, float y, float w, float h) => FillRectangle(brush, new RectangleF(x, y, w, h));

    public void FillEllipse(Brush brush, RectangleF r) => Fill(brush, paint => _canvas.DrawOval(Rect(r), paint));
    public void FillEllipse(Brush brush, float x, float y, float w, float h) => FillEllipse(brush, new RectangleF(x, y, w, h));

    public void FillPolygon(Brush brush, PointF[] points)
    {
        using var path = new GraphicsPath();
        path.AddPolygon(points);
        FillPath(brush, path);
    }

    public void FillRegion(Brush brush, Region region)
    {
        using var path = new GraphicsPath();
        path.AddRectangle(region.Area);
        path.AddRectangle(Rectangle.Intersect(region.Area, region.Hole));
        FillPath(brush, path);
    }

    public void DrawPath(Pen pen, GraphicsPath path)
    {
        if (pen.CustomStartCap is null && pen.CustomEndCap is null) Stroke(pen, paint => _canvas.DrawPath(path.Path, paint));
        else DrawArrow(pen, path);
    }

    /// <summary>
    /// Linea con le punte: la punta è un triangolo col vertice sull'estremo e la linea si accorcia fin dentro la sua base,
    /// così non spunta. Sotto i 2 px di spessore la punta resta quella di una linea da 2, come in GDI+.
    /// </summary>
    private void DrawArrow(Pen pen, GraphicsPath path)
    {
        using var measure = new SKPathMeasure(path.Path);
        float length = measure.Length, unit = Math.Max(2f, pen.Width);
        if (length <= 0) return;
        using var figure = new SKPath();
        float Head(AdjustableArrowCap? cap, float at, int direction)
        {
            if (cap is null || !measure.GetPositionAndTangent(at, out var tip, out var tangent)) return 0;
            float h = cap.Height * unit, half = cap.Width * unit / 2, ux = tangent.X * direction, uy = tangent.Y * direction;
            var back = new SKPoint(tip.X - ux * h, tip.Y - uy * h);
            figure.AddPoly([tip, new SKPoint(back.X - uy * half, back.Y + ux * half), new SKPoint(back.X + uy * half, back.Y - ux * half)], true);
            return h * 0.9f;
        }
        float from = Head(pen.CustomStartCap, 0, -1), to = length - Head(pen.CustomEndCap, length, 1);

        using var paint = pen.CreatePaint(Smooth);
        paint.BlendMode = Blend;
        // Linea e punte in una figura sola: con un colore trasparente le sovrapposizioni non si vedono
        using var whole = new SKPath { FillType = SKPathFillType.Winding };
        if (to > from)
        {
            using var body = new SKPath();
            using var outline = new SKPath();
            measure.GetSegment(from, to, body, true);
            if (paint.GetFillPath(body, outline)) whole.AddPath(outline);
        }
        using var union = whole.Op(figure, SKPathOp.Union);
        paint.Style = SKPaintStyle.Fill;
        paint.PathEffect = null;
        Shape(() => _canvas.DrawPath(union ?? figure, paint));
    }

    public void DrawLine(Pen pen, float x1, float y1, float x2, float y2) => Stroke(pen, paint => _canvas.DrawLine(x1, y1, x2, y2, paint));
    public void DrawLine(Pen pen, PointF a, PointF b) => DrawLine(pen, a.X, a.Y, b.X, b.Y);

    public void DrawLines(Pen pen, PointF[] points)
    {
        using var path = new GraphicsPath();
        path.AddLines(points);
        DrawPath(pen, path);
    }

    public void DrawRectangle(Pen pen, float x, float y, float w, float h) => Stroke(pen, paint => _canvas.DrawRect(new SKRect(x, y, x + w, y + h), paint));
    public void DrawRectangle(Pen pen, RectangleF r) => DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    public void DrawEllipse(Pen pen, RectangleF r) => Stroke(pen, paint => _canvas.DrawOval(Rect(r), paint));
    public void DrawEllipse(Pen pen, float x, float y, float w, float h) => DrawEllipse(pen, new RectangleF(x, y, w, h));

    // ---- immagini --------------------------------------------------------------------------

    public void DrawImageUnscaled(Image image, int x, int y) => DrawImage(image, x, y);
    public void DrawImage(Image image, float x, float y) => DrawImage(image, new RectangleF(x, y, image.Width, image.Height));

    public void DrawImage(Image image, RectangleF target) => DrawImage(image, target, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);

    public void DrawImage(Image image, RectangleF target, float x, float y, float w, float h, GraphicsUnit unit, ImageAttributes? attributes = null) =>
        DrawImage(image, target, new RectangleF(x, y, w, h), unit, attributes);

    public void DrawImage(Image image, RectangleF target, RectangleF source, GraphicsUnit unit, ImageAttributes? attributes = null)
    {
        if (target.Width <= 0 || target.Height <= 0 || source.Width <= 0 || source.Height <= 0) return;
        using var paint = new SKPaint { BlendMode = Blend };
        if (attributes?.Matrix is { } m)
        {
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
                [m.Matrix00, 0, 0, 0, 0, 0, m.Matrix11, 0, 0, 0, 0, 0, m.Matrix22, 0, 0, 0, 0, 0, m.Matrix33, 0]);
        }
        var matrix = _canvas.TotalMatrix;
        float zoom = Math.Max(Math.Abs(matrix.ScaleX), Math.Abs(matrix.SkewX));
        float ratio = Math.Min(target.Width * zoom / source.Width, target.Height * zoom / source.Height);
        var drawable = ((Bitmap)image).Drawable;

        if (InterpolationMode == InterpolationMode.NearestNeighbor || Math.Abs(ratio - 1) < 0.0001f && target.X == MathF.Floor(target.X) && target.Y == MathF.Floor(target.Y))
        {
            _canvas.DrawImage(drawable, Rect(source), Rect(target), new SKSamplingOptions(SKFilterMode.Nearest), paint);
            return;
        }
        if (ratio >= 1)
        {
            bool cubic = InterpolationMode is InterpolationMode.HighQualityBicubic or InterpolationMode.Bicubic;
            _canvas.DrawImage(drawable, Rect(source), Rect(target), cubic ? new SKSamplingOptions(SKCubicResampler.CatmullRom) : new SKSamplingOptions(SKFilterMode.Linear), paint);
            return;
        }
        // Rimpicciolimento: media dei pixel (mipmap). Di un'area si usa solo quella, così i vicini non entrano nella media
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        var part = SKRectI.Ceiling(Rect(source));
        if (_owned && (part.Width < drawable.Width || part.Height < drawable.Height) && Rect(source) == part && drawable.Subset(part) is { } subset)
        {
            using (subset) _canvas.DrawImage(subset, new SKRect(0, 0, part.Width, part.Height), Rect(target), sampling, paint);
            return;
        }
        _canvas.DrawImage(drawable, Rect(source), Rect(target), sampling, paint);
    }

    // ---- testo -----------------------------------------------------------------------------

    public void DrawString(string text, Font font, Brush brush, RectangleF area, StringFormat? format = null)
    {
        using var paint = brush.CreatePaint(true);
        TextLayout.Create(text, font, area.Width, format).Draw(_canvas, paint, area, format);
    }

    public void DrawString(string text, Font font, Brush brush, float x, float y) => DrawString(text, font, brush, new RectangleF(x, y, 100000, 100000));

    public SizeF MeasureString(string text, Font font) => MeasureString(text, font, new SizeF(float.MaxValue, float.MaxValue));

    public SizeF MeasureString(string text, Font font, SizeF area) => TextLayout.Create(text, font, area.Width, null).Size;

    public void Dispose()
    {
        if (_owned) _canvas.Dispose();
    }
}
