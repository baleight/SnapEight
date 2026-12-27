using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace SnapEight.Editor;

/// <summary>Ciò che serve a un oggetto per disegnarsi: l'immagine di sfondo (per evidenziatore e offuscamento) e il numero di passo.</summary>
internal sealed class DrawContext(Bitmap background, int backgroundVersion, int stepStart)
{
    public Bitmap Background { get; } = background;
    public int BackgroundVersion { get; } = backgroundVersion;
    /// <summary>Il numero del prossimo "numero di passo": ogni oggetto di quel tipo lo prende e lo incrementa.</summary>
    public int NextStep { get; set; } = stepStart;
}

/// <summary>Un oggetto disegnato sopra l'immagine. Le coordinate sono pixel dell'immagine.</summary>
internal abstract class Drawable
{
    public RectangleF Bounds;
    public Style Style = new();

    public abstract ToolKind Kind { get; }
    public abstract StyleProps Uses { get; }
    public abstract void Draw(Graphics g, DrawContext context);

    public virtual Drawable Clone()
    {
        var copy = (Drawable)MemberwiseClone();
        copy.Style = Style.Clone();
        return copy;
    }

    /// <summary>L'area che l'oggetto può sporcare (bordo e ombra compresi).</summary>
    public virtual RectangleF VisualBounds => RectangleF.Inflate(Bounds, Style.Thickness + 8, Style.Thickness + 8);

    /// <summary>
    /// L'area che deve restare dentro la tela: se esce, la tela si allarga. Più stretta di <see cref="VisualBounds"/>
    /// (che serve a ridisegnare): solo l'oggetto e metà del contorno, che così non resta tagliato.
    /// </summary>
    public virtual RectangleF ContentBounds
    {
        get
        {
            var r = RectangleF.FromLTRB(Math.Min(Bounds.Left, Bounds.Right), Math.Min(Bounds.Top, Bounds.Bottom),
                Math.Max(Bounds.Left, Bounds.Right), Math.Max(Bounds.Top, Bounds.Bottom));
            float half = Uses.HasFlag(StyleProps.Thickness) ? Style.Thickness / 2f : 0f;
            r.Inflate(half, half);
            return r;
        }
    }

    /// <summary>Unione di un'area con un punto (punta del fumetto, puntatore del numero di passo).</summary>
    protected static RectangleF Include(RectangleF area, PointF p) => RectangleF.FromLTRB(
        Math.Min(area.Left, p.X), Math.Min(area.Top, p.Y), Math.Max(area.Right, p.X), Math.Max(area.Bottom, p.Y));

    public virtual bool HitTest(PointF p, float tolerance) => RectangleF.Inflate(Bounds, tolerance, tolerance).Contains(p);

    public virtual void Offset(float dx, float dy) => Bounds.Offset(dx, dy);

    /// <summary>Applica una trasformazione dei punti (ritaglio, ridimensionamento, rotazione dell'immagine).</summary>
    public virtual void Map(Func<PointF, PointF> map) =>
        Bounds = Geometry.FromCorners(map(Bounds.Location), map(new PointF(Bounds.Right, Bounds.Bottom)));

    // Maniglie: 0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L
    public virtual int HandleCount => 8;

    public virtual PointF GetHandle(int index)
    {
        float cx = Bounds.X + Bounds.Width / 2, cy = Bounds.Y + Bounds.Height / 2;
        return index switch
        {
            0 => new PointF(Bounds.Left, Bounds.Top),
            1 => new PointF(cx, Bounds.Top),
            2 => new PointF(Bounds.Right, Bounds.Top),
            3 => new PointF(Bounds.Right, cy),
            4 => new PointF(Bounds.Right, Bounds.Bottom),
            5 => new PointF(cx, Bounds.Bottom),
            6 => new PointF(Bounds.Left, Bounds.Bottom),
            _ => new PointF(Bounds.Left, cy),
        };
    }

    /// <summary>Sposta una maniglia. <paramref name="start"/> è l'oggetto com'era all'inizio del trascinamento.</summary>
    public virtual void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter) =>
        SetBounds(Geometry.ResizeBox(start.Bounds, index, p, keepRatio, fromCenter), start);

    /// <summary>Cambia il rettangolo; gli oggetti fatti di punti si riscalano rispetto a <paramref name="start"/>.</summary>
    public virtual void SetBounds(RectangleF bounds, Drawable start) => Bounds = bounds;

    /// <summary>true per le maniglie speciali (coda del fumetto, puntatore, centro della lente), disegnate in giallo.</summary>
    public virtual bool AccentHandle(int index) => false;

    /// <summary>Ombra sotto una figura piena: 5 passi spostati di 1 px.</summary>
    protected static void DropShadow(Graphics g, GraphicsPath path)
    {
        var state = g.Save();
        for (int i = 1; i <= 5; i++)
        {
            g.TranslateTransform(1, 1);
            using var shadow = new SolidBrush(Color.FromArgb(40 - i * 6, 0, 0, 0));
            g.FillPath(shadow, path);
        }
        g.Restore(state);
    }

    protected static void Stroke(Graphics g, GraphicsPath path, Style style, bool fill, Action<Pen>? setup = null)
    {
        if (style.Shadow && style.Thickness > 0)
        {
            // Ombra: 5 passi spostati di 1 px, con alpha da 100 a 20
            var state = g.Save();
            for (int i = 1; i <= 5; i++)
            {
                g.TranslateTransform(1, 1);
                using var shadow = new Pen(Color.FromArgb(120 - i * 20, 0, 0, 0), style.Thickness) { LineJoin = LineJoin.Round };
                setup?.Invoke(shadow);
                g.DrawPath(shadow, path);
            }
            g.Restore(state);
        }
        if (fill && style.Fill.A > 0)
        {
            using var brush = new SolidBrush(style.Fill);
            g.FillPath(brush, path);
        }
        if (style.Thickness > 0 && style.Line.A > 0)
        {
            using var pen = new Pen(style.Line, style.Thickness) { LineJoin = LineJoin.Round };
            setup?.Invoke(pen);
            g.DrawPath(pen, path);
        }
    }

    protected static bool HitPath(GraphicsPath path, PointF p, Style style, bool fill, float tolerance)
    {
        if (fill && style.Fill.A > 0 && path.IsVisible(p)) return true;
        using var pen = new Pen(Color.Black, Math.Max(1, style.Thickness) + tolerance * 2);
        return path.IsOutlineVisible(p, pen);
    }

    protected static void DrawText(Graphics g, string text, Style style, RectangleF area, Color color)
    {
        if (text.Length == 0) return;
        using var font = style.CreateFont();
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = style.HAlign, LineAlignment = style.VAlign };
        if (style.Effect == TextEffect.None)
        {
            var hint = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString(text, font, brush, area, format);
            g.TextRenderingHint = hint;
            return;
        }

        // Con un effetto il testo diventa un percorso: si può contornare e ombreggiare
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, area, format);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float size = font.Size;
        switch (style.Effect)
        {
            case TextEffect.Outline:
                using (var pen = new Pen(style.Accent, Math.Max(2f, size * 0.16f)) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                break;
            case TextEffect.Shadow:
            {
                var state = g.Save();
                float step = Math.Max(1f, size / 24f);
                for (int i = 1; i <= 3; i++)
                {
                    g.TranslateTransform(step, step);
                    using var shadow = new SolidBrush(Color.FromArgb(100 - i * 25, 0, 0, 0));
                    g.FillPath(shadow, path);
                }
                g.Restore(state);
                break;
            }
            case TextEffect.Glow:
                for (int i = 4; i >= 1; i--)
                {
                    using var pen = new Pen(Color.FromArgb(60, style.Accent), Math.Max(1f, size * 0.07f * i)) { LineJoin = LineJoin.Round };
                    g.DrawPath(pen, path);
                }
                break;
        }
        g.FillPath(brush, path);
        g.SmoothingMode = smoothing;
    }
}

internal sealed class RectDrawable : Drawable
{
    public override ToolKind Kind => ToolKind.Rect;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Corner;

    public override void Draw(Graphics g, DrawContext context)
    {
        using var path = Geometry.RoundRect(Bounds, Style.CornerRadius);
        Stroke(g, path, Style, true);
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        using var path = Geometry.RoundRect(Bounds, Style.CornerRadius);
        return HitPath(path, p, Style, true, tolerance);
    }
}

internal sealed class EllipseDrawable : Drawable
{
    public override ToolKind Kind => ToolKind.Ellipse;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow;

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Bounds.Width < 0.5f || Bounds.Height < 0.5f) return;
        using var path = new GraphicsPath();
        path.AddEllipse(Bounds);
        Stroke(g, path, Style, true);
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Bounds.Width < 0.5f || Bounds.Height < 0.5f) return false;
        using var path = new GraphicsPath();
        path.AddEllipse(Bounds);
        return HitPath(path, p, Style, true, tolerance);
    }
}

/// <summary>Linea o freccia: due estremi, due maniglie.</summary>
internal sealed class LineDrawable(bool arrow) : Drawable
{
    public PointF Start, End;

    public bool IsArrow { get; } = arrow;
    public override ToolKind Kind => IsArrow ? ToolKind.Arrow : ToolKind.Line;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow | (IsArrow ? StyleProps.Arrow | StyleProps.ArrowShape : 0);
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, Style.Thickness * 5 + 10, Style.Thickness * 5 + 10);

    public void SetPoints(PointF start, PointF end)
    {
        Start = start;
        End = end;
        Bounds = Geometry.FromCorners(start, end);
    }

    /// <summary>Il contorno della freccia affusolata o a blocco; null per la freccia classica, disegnata con la penna.</summary>
    private PointF[]? ShapePolygon()
    {
        if (!IsArrow || Style.ArrowShape == ArrowShape.Classic) return null;
        float t = Math.Max(1, Style.Thickness);
        bool headEnd = Style.Arrows is ArrowHeads.End or ArrowHeads.Both, headStart = Style.Arrows is ArrowHeads.Start or ArrowHeads.Both;
        if (Style.ArrowShape == ArrowShape.Block)
        {
            float body = Math.Max(2f, t * 1.4f), half = body * 2.3f;
            return Geometry.ArrowPolygon(Start, End, body, body, half, half * 1.5f, headStart, headEnd);
        }
        // Affusolata: sottile in partenza, larga verso la punta
        float thin = Math.Max(0.5f, t * 0.15f), wide = Math.Max(1.5f, t * 0.7f), head = Math.Max(5f, t * 2.4f), length = Math.Max(9f, t * 4.5f);
        if (headStart && !headEnd) return Geometry.ArrowPolygon(End, Start, thin, wide, head, length, false, true);
        return Geometry.ArrowPolygon(Start, End, headStart ? wide : thin, wide, head, length, headStart, headEnd);
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Start == End) return;
        if (ShapePolygon() is { Length: > 2 } polygon)
        {
            using var shape = new GraphicsPath();
            shape.AddPolygon(polygon);
            if (Style.Shadow) DropShadow(g, shape);
            using var brush = new SolidBrush(Style.Line);
            g.FillPath(brush, shape);
            return;
        }
        using var path = new GraphicsPath();
        path.AddLine(Start, End);
        Stroke(g, path, Style, false, pen =>
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            if (!IsArrow) return;
            if (Style.Arrows is ArrowHeads.End or ArrowHeads.Both) pen.CustomEndCap = new AdjustableArrowCap(4, 5, true);
            if (Style.Arrows is ArrowHeads.Start or ArrowHeads.Both) pen.CustomStartCap = new AdjustableArrowCap(4, 5, true);
        });
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Start == End) return false;
        if (ShapePolygon() is { Length: > 2 } polygon)
        {
            using var shape = new GraphicsPath();
            shape.AddPolygon(polygon);
            if (shape.IsVisible(p)) return true;
        }
        using var path = new GraphicsPath();
        path.AddLine(Start, End);
        return HitPath(path, p, Style, false, tolerance + 2);
    }

    public override void Offset(float dx, float dy) => SetPoints(new PointF(Start.X + dx, Start.Y + dy), new PointF(End.X + dx, End.Y + dy));
    public override void Map(Func<PointF, PointF> map) => SetPoints(map(Start), map(End));

    public override int HandleCount => 2;
    public override PointF GetHandle(int index) => index == 0 ? Start : End;

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter)
    {
        var origin = (LineDrawable)start;
        if (index == 0) SetPoints(keepRatio ? Geometry.SnapAngle(origin.End, p) : p, origin.End);
        else SetPoints(origin.Start, keepRatio ? Geometry.SnapAngle(origin.Start, p) : p);
    }

    public override void SetBounds(RectangleF bounds, Drawable start)
    {
        var origin = (LineDrawable)start;
        SetPoints(Geometry.Rescale(origin.Start, origin.Bounds, bounds), Geometry.Rescale(origin.End, origin.Bounds, bounds));
    }
}

internal sealed class FreehandDrawable : Drawable
{
    public List<PointF> Points = [];

    public override ToolKind Kind => ToolKind.Freehand;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow;

    public void Add(PointF p)
    {
        if (Points.Count > 0 && Geometry.Distance(Points[^1], p) < 2f) return;
        Points.Add(p);
        UpdateBounds();
    }

    private void UpdateBounds()
    {
        if (Points.Count == 0) return;
        float l = Points.Min(p => p.X), t = Points.Min(p => p.Y), r = Points.Max(p => p.X), b = Points.Max(p => p.Y);
        Bounds = RectangleF.FromLTRB(l, t, r, b);
    }

    private GraphicsPath CreatePath()
    {
        var path = new GraphicsPath();
        if (Points.Count == 1) path.AddLine(Points[0], new PointF(Points[0].X + 0.1f, Points[0].Y));
        else if (Points.Count == 2) path.AddLine(Points[0], Points[1]);
        else if (Points.Count > 2) path.AddCurve([.. Points], 0.5f);
        return path;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Points.Count == 0) return;
        using var path = CreatePath();
        Stroke(g, path, Style, false, pen => { pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; });
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Points.Count == 0) return false;
        using var path = CreatePath();
        return HitPath(path, p, Style, false, tolerance + 2);
    }

    public override Drawable Clone()
    {
        var copy = (FreehandDrawable)base.Clone();
        copy.Points = [.. Points];
        return copy;
    }

    public override void Offset(float dx, float dy) => Map(p => new PointF(p.X + dx, p.Y + dy));

    public override void Map(Func<PointF, PointF> map)
    {
        for (int i = 0; i < Points.Count; i++) Points[i] = map(Points[i]);
        UpdateBounds();
    }

    public override void SetBounds(RectangleF bounds, Drawable start)
    {
        var origin = (FreehandDrawable)start;
        Points = origin.Points.ConvertAll(p => Geometry.Rescale(p, origin.Bounds, bounds));
        Bounds = bounds;
    }
}

internal class TextDrawable : Drawable
{
    public string Text = "";

    public override ToolKind Kind => ToolKind.Text;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Font | StyleProps.Corner | StyleProps.TextEffect;

    /// <summary>L'area del testo, dentro il bordo.</summary>
    public virtual RectangleF TextArea => RectangleF.Inflate(Bounds, -(Style.Thickness + 3), -(Style.Thickness + 2));

    /// <summary>false mentre il testo è in modifica nella casella sovrapposta.</summary>
    public bool ShowText = true;

    public override void Draw(Graphics g, DrawContext context)
    {
        using var path = Geometry.RoundRect(Bounds, Style.CornerRadius);
        Stroke(g, path, Style, true);
        if (ShowText) DrawText(g, Text, Style, TextArea, Style.Line);
    }

    /// <summary>Allarga il rettangolo quanto serve per contenere tutto il testo.</summary>
    public void GrowToFit(Graphics g)
    {
        using var font = Style.CreateFont();
        float padX = Bounds.Width - TextArea.Width, padY = Bounds.Height - TextArea.Height;
        var needed = g.MeasureString(Text.Length == 0 ? "X" : Text, font, new SizeF(Math.Max(Bounds.Width - padX, 20), 100000));
        Bounds.Width = Math.Max(Bounds.Width, (float)Math.Ceiling(needed.Width) + padX + 2);
        Bounds.Height = Math.Max(Bounds.Height, (float)Math.Ceiling(needed.Height) + padY + 2);
    }
}

/// <summary>Fumetto: rettangolo arrotondato con il testo e una coda trascinabile.</summary>
internal sealed class BubbleDrawable : TextDrawable
{
    public PointF Tail;

    public override ToolKind Kind => ToolKind.Bubble;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Font | StyleProps.Shadow | StyleProps.BubbleShape;
    public override RectangleF VisualBounds => RectangleF.Inflate(RectangleF.Union(Bounds, new RectangleF(Tail, SizeF.Empty)), Style.Thickness + 10, Style.Thickness + 10);
    public override RectangleF ContentBounds => Include(base.ContentBounds, Tail);

    private bool HasTail => Style.Bubble != BubbleShape.Label;

    /// <summary>Nell'ellisse il testo sta nel rettangolo inscritto.</summary>
    public override RectangleF TextArea => Style.Bubble == BubbleShape.Ellipse
        ? RectangleF.Inflate(Bounds, -(Bounds.Width * 0.146f + Style.Thickness), -(Bounds.Height * 0.146f + Style.Thickness))
        : base.TextArea;

    private GraphicsPath CreateBody()
    {
        switch (Style.Bubble)
        {
            case BubbleShape.Ellipse:
            {
                var path = new GraphicsPath();
                if (Bounds.Width >= 1 && Bounds.Height >= 1) path.AddEllipse(Bounds);
                return path;
            }
            case BubbleShape.Rect: return Geometry.RoundRect(Bounds, 0);
            case BubbleShape.Label: return Geometry.RoundRect(Bounds, 4);
            default: return Geometry.RoundRect(Bounds, 12);
        }
    }

    private GraphicsPath? CreateTail()
    {
        if (!HasTail || Bounds.Contains(Tail)) return null;
        var center = new PointF(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);
        float dx = Tail.X - center.X, dy = Tail.Y - center.Y;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 1f) return null;
        float half = Math.Min(Bounds.Width, Bounds.Height) / 5f;
        float nx = -dy / length * half, ny = dx / length * half;
        var path = new GraphicsPath();
        path.AddPolygon([new PointF(center.X + nx, center.Y + ny), Tail, new PointF(center.X - nx, center.Y - ny)]);
        return path;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        using var body = CreateBody();
        using var tail = CreateTail();
        // Coda e corpo si disegnano come una sola figura: prima i bordi, poi i riempimenti che coprono il tratto in comune
        var outline = Style.Clone();
        outline.Fill = Color.Transparent;
        if (Style.Shadow && Style.Fill.A > 0)
        {
            // Fumetto pieno: ombra sotto la figura intera, non solo sotto il bordo
            outline.Shadow = false;
            using var whole = (GraphicsPath)body.Clone();
            if (tail is not null) whole.AddPath(tail, false);
            whole.FillMode = FillMode.Winding;
            DropShadow(g, whole);
        }
        if (tail is not null) Stroke(g, tail, outline, false);
        Stroke(g, body, outline, false);
        if (Style.Fill.A > 0)
        {
            using var brush = new SolidBrush(Style.Fill);
            g.FillPath(brush, body);
            if (tail is not null) g.FillPath(brush, tail);
        }
        if (ShowText) DrawText(g, Text, Style, TextArea, Style.Line);
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (base.HitTest(p, tolerance)) return true;
        using var tail = CreateTail();
        return tail is not null && tail.IsVisible(p);
    }

    public override void Offset(float dx, float dy)
    {
        base.Offset(dx, dy);
        Tail = new PointF(Tail.X + dx, Tail.Y + dy);
    }

    public override void Map(Func<PointF, PointF> map)
    {
        base.Map(map);
        Tail = map(Tail);
    }

    public override int HandleCount => HasTail ? 9 : 8;
    public override PointF GetHandle(int index) => index == 8 ? Tail : base.GetHandle(index);
    public override bool AccentHandle(int index) => index == 8;

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter)
    {
        if (index == 8) Tail = p;
        else base.MoveHandle(index, start, p, keepRatio, fromCenter);
    }
}

/// <summary>
/// Numero di passo: un numero (o una lettera) che dipende dalla posizione dell'oggetto nell'elenco, dentro una forma.
/// Il puntatore facoltativo (maniglia gialla) collega il numero al punto indicato.
/// </summary>
internal sealed class StepDrawable : Drawable
{
    public const float DefaultSize = 30f;

    /// <summary>La punta del puntatore; null se non c'è (la maniglia gialla sta al centro).</summary>
    public PointF? Pointer;

    public override ToolKind Kind => ToolKind.Step;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.StepShape;

    public override RectangleF VisualBounds => Pointer is { } tip
        ? RectangleF.Inflate(RectangleF.Union(Bounds, new RectangleF(tip, SizeF.Empty)), 10, 10)
        : RectangleF.Inflate(Bounds, 8, 8);
    public override RectangleF ContentBounds => Pointer is { } tip ? Include(base.ContentBounds, tip) : base.ContentBounds;

    private PointF Center => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);

    /// <summary>L'etichetta del passo n: 1, 2, 3… oppure A, B, … Z, AA, AB…</summary>
    public static string Label(int n, StepFormat format)
    {
        if (format == StepFormat.Number || n <= 0) return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string text = "";
        for (; n > 0; n = (n - 1) / 26) text = (char)('A' + (n - 1) % 26) + text;
        return text;
    }

    /// <summary>La testa del segnaposto: un cerchio in alto, con la punta in basso al centro.</summary>
    private RectangleF PinHead()
    {
        float d = Math.Min(Bounds.Width, Bounds.Height * 0.78f);
        return new RectangleF(Bounds.X + (Bounds.Width - d) / 2, Bounds.Y, d, d);
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        int number = context.NextStep++;
        if (Bounds.Width < 1f || Bounds.Height < 1f) return;
        float size = Math.Min(Bounds.Width, Bounds.Height);

        using var fill = new SolidBrush(Style.Fill);
        if (Pointer is { } tip && !Bounds.Contains(tip))
        {
            using var pen = new Pen(Style.Fill, Math.Max(2f, size * 0.1f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, Center, tip);
            float dot = Math.Max(2.5f, size * 0.13f);
            g.FillEllipse(fill, tip.X - dot, tip.Y - dot, dot * 2, dot * 2);
        }

        var textArea = Bounds;
        switch (Style.StepShape)
        {
            case StepShape.Circle:
                g.FillEllipse(fill, Bounds);
                break;
            case StepShape.Square:
                using (var square = Geometry.RoundRect(Bounds, size * 0.22f)) g.FillPath(fill, square);
                break;
            case StepShape.Pin:
                textArea = PinHead();
                using (var pin = Geometry.Pin(textArea, new PointF(Bounds.X + Bounds.Width / 2, Bounds.Bottom))) g.FillPath(fill, pin);
                break;
        }

        string label = Label(number, Style.StepFormat);
        float scale = Style.StepShape == StepShape.Plain ? 0.8f : 0.52f;
        if (label.Length == 2) scale *= 0.85f;
        else if (label.Length > 2) scale *= 0.68f;
        float side = Math.Min(textArea.Width, textArea.Height);
        using var font = new Font("Segoe UI", Math.Max(4f, side * scale), FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        if (Style.StepShape == StepShape.Plain)
        {
            // Solo il numero, nel colore di riempimento, con un contorno nel colore del testo
            using var path = new GraphicsPath();
            path.AddString(label, font.FontFamily, (int)font.Style, font.Size, textArea, format);
            using (var outline = new Pen(Style.Line, Math.Max(1.5f, font.Size * 0.14f)) { LineJoin = LineJoin.Round }) g.DrawPath(outline, path);
            g.FillPath(fill, path);
            return;
        }
        using var text = new SolidBrush(Style.Line);
        var hint = g.TextRenderingHint;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(label, font, text, textArea, format);
        g.TextRenderingHint = hint;
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (base.HitTest(p, tolerance)) return true;
        if (Pointer is not { } tip || Bounds.Contains(tip)) return false;
        using var path = new GraphicsPath();
        path.AddLine(Center, tip);
        using var pen = new Pen(Color.Black, Math.Max(4f, Math.Min(Bounds.Width, Bounds.Height) * 0.26f) + tolerance * 2);
        return path.IsOutlineVisible(p, pen);
    }

    public override void Offset(float dx, float dy)
    {
        base.Offset(dx, dy);
        if (Pointer is { } tip) Pointer = new PointF(tip.X + dx, tip.Y + dy);
    }

    public override void Map(Func<PointF, PointF> map)
    {
        base.Map(map);
        if (Pointer is { } tip) Pointer = map(tip);
    }

    public override int HandleCount => 9;
    public override PointF GetHandle(int index) => index == 8 ? Pointer ?? Center : base.GetHandle(index);
    public override bool AccentHandle(int index) => index == 8;

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter)
    {
        // Riportare il puntatore dentro la forma lo toglie
        if (index == 8) Pointer = Bounds.Contains(p) ? null : p;
        else base.MoveHandle(index, start, p, keepRatio, fromCenter);
    }
}

/// <summary>Evidenziatore: moltiplica i colori dello sfondo per il colore scelto (il nero del testo resta nero).</summary>
internal sealed class HighlightDrawable : Drawable
{
    public override ToolKind Kind => ToolKind.Highlight;
    public override StyleProps Uses => StyleProps.Fill;
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, 2, 2);
    /// <summary>Lavora solo sull'immagine di sfondo: fuori dalla tela non ha nulla da modificare, quindi non la allarga.</summary>
    public override RectangleF ContentBounds => RectangleF.Empty;

    public override void Draw(Graphics g, DrawContext context)
    {
        var area = Rectangle.Intersect(Rectangle.Round(Bounds), new Rectangle(Point.Empty, context.Background.Size));
        if (area.Width < 1 || area.Height < 1) return;
        var c = Style.Fill;
        var matrix = new ColorMatrix { Matrix00 = c.R / 255f, Matrix11 = c.G / 255f, Matrix22 = c.B / 255f };
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(matrix);
        var mode = g.PixelOffsetMode;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(context.Background, area, area.X, area.Y, area.Width, area.Height, GraphicsUnit.Pixel, attributes);
        g.PixelOffsetMode = mode;
    }
}

/// <summary>Offuscamento a mosaico o sfocato dello sfondo, per nascondere dati.</summary>
internal sealed class ObfuscateDrawable : Drawable
{
    private Bitmap? _cache;
    private (Rectangle Area, ObfuscateMode Mode, int Size, int Version) _cacheKey;

    public override ToolKind Kind => ToolKind.Obfuscate;
    public override StyleProps Uses => StyleProps.Obfuscate;
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, 2, 2);
    /// <summary>Lavora solo sull'immagine di sfondo: fuori dalla tela non ha nulla da modificare, quindi non la allarga.</summary>
    public override RectangleF ContentBounds => RectangleF.Empty;

    public override Drawable Clone()
    {
        var copy = (ObfuscateDrawable)base.Clone();
        copy._cache = null;
        return copy;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        var area = Rectangle.Intersect(Rectangle.Round(Bounds), new Rectangle(Point.Empty, context.Background.Size));
        if (area.Width < 1 || area.Height < 1) return;
        int size = Style.Mode == ObfuscateMode.Pixelate ? Math.Max(2, Style.PixelSize) : Math.Max(1, Style.BlurRadius);
        var key = (area, Style.Mode, size, context.BackgroundVersion);
        if (_cache is null || _cacheKey != key)
        {
            _cache?.Dispose();
            _cache = Style.Mode == ObfuscateMode.Pixelate
                ? ImageOps.Pixelate(context.Background, area, size)
                : ImageOps.Blur(context.Background, area, size);
            _cacheKey = key;
        }
        var mode = g.PixelOffsetMode;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_cache, area, 0, 0, area.Width, area.Height, GraphicsUnit.Pixel);
        g.PixelOffsetMode = mode;
    }
}

/// <summary>
/// Un'immagine incollata o trascinata nell'editor. La bitmap è condivisa tra le copie dell'oggetto: non si modifica,
/// si sostituisce (ruota e ritaglia).
/// </summary>
internal sealed class ImageDrawable(Bitmap image) : Drawable
{
    public Bitmap Image { get; set; } = image;

    public override ToolKind Kind => ToolKind.Image;
    public override StyleProps Uses => StyleProps.None;
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, 2, 2);
    public override RectangleF ContentBounds => Bounds;

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Bounds.Width < 1f || Bounds.Height < 1f) return;
        var interpolation = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(Image, Bounds);
        g.InterpolationMode = interpolation;
    }
}

/// <summary>
/// Spezzata: una linea con più vertici, con le punte della freccia sul primo e sull'ultimo tratto.
/// Con un riempimento diventa un poligono chiuso.
/// </summary>
internal sealed class PolylineDrawable : Drawable
{
    public List<PointF> Points = [];

    public override ToolKind Kind => ToolKind.Polyline;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Arrow;
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, Style.Thickness * 5 + 10, Style.Thickness * 5 + 10);

    public bool Closed => Style.Fill.A > 0 && Points.Count >= 3;

    public void UpdateBounds()
    {
        if (Points.Count == 0) return;
        float l = Points.Min(p => p.X), t = Points.Min(p => p.Y), r = Points.Max(p => p.X), b = Points.Max(p => p.Y);
        Bounds = RectangleF.FromLTRB(l, t, r, b);
    }

    private GraphicsPath CreatePath()
    {
        var path = new GraphicsPath();
        if (Closed) path.AddPolygon([.. Points]);
        else if (Points.Count >= 2) path.AddLines([.. Points]);
        return path;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Points.Count < 2) return;
        using var path = CreatePath();
        bool closed = Closed;
        Stroke(g, path, Style, closed, pen =>
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            if (closed) return;
            if (Style.Arrows is ArrowHeads.End or ArrowHeads.Both) pen.CustomEndCap = new AdjustableArrowCap(4, 5, true);
            if (Style.Arrows is ArrowHeads.Start or ArrowHeads.Both) pen.CustomStartCap = new AdjustableArrowCap(4, 5, true);
        });
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Points.Count < 2) return false;
        using var path = CreatePath();
        return HitPath(path, p, Style, Closed, tolerance + 2);
    }

    public override Drawable Clone()
    {
        var copy = (PolylineDrawable)base.Clone();
        copy.Points = [.. Points];
        return copy;
    }

    public override void Offset(float dx, float dy) => Map(p => new PointF(p.X + dx, p.Y + dy));

    public override void Map(Func<PointF, PointF> map)
    {
        for (int i = 0; i < Points.Count; i++) Points[i] = map(Points[i]);
        UpdateBounds();
    }

    public override void SetBounds(RectangleF bounds, Drawable start)
    {
        var origin = (PolylineDrawable)start;
        Points = origin.Points.ConvertAll(p => Geometry.Rescale(p, origin.Bounds, bounds));
        Bounds = bounds;
    }

    public override int HandleCount => Points.Count;
    public override PointF GetHandle(int index) => Points[index];

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter)
    {
        var origin = (PolylineDrawable)start;
        // Con Shift il tratto verso il vertice precedente si allinea a multipli di 15°
        Points[index] = keepRatio && index > 0 ? Geometry.SnapAngle(origin.Points[index - 1], p) : p;
        UpdateBounds();
    }
}

/// <summary>
/// Lente: un cerchio che mostra ingrandita la zona intorno a <see cref="Target"/>, collegato a essa da un cono.
/// Come evidenziatore e offuscamento, ingrandisce solo l'immagine di sfondo.
/// </summary>
internal sealed class MagnifierDrawable : Drawable
{
    /// <summary>Il centro della zona ingrandita (maniglia gialla).</summary>
    public PointF Target;
    /// <summary>false mentre si trascina la zona da ingrandire: la lente non c'è ancora.</summary>
    public bool Placed = true;

    public override ToolKind Kind => ToolKind.Magnifier;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Magnify;

    private float LensRadius => Math.Min(Bounds.Width, Bounds.Height) / 2f;
    private float SourceRadius => LensRadius / Math.Max(1, Style.Magnify);
    private PointF Center => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);
    private RectangleF Lens => new(Center.X - LensRadius, Center.Y - LensRadius, LensRadius * 2, LensRadius * 2);
    private RectangleF Source => new(Target.X - SourceRadius, Target.Y - SourceRadius, SourceRadius * 2, SourceRadius * 2);

    public override RectangleF VisualBounds =>
        RectangleF.Inflate(Placed ? RectangleF.Union(Bounds, Source) : Bounds, Style.Thickness + 10, Style.Thickness + 10);

    /// <summary>Mette la lente accanto alla zona trascinata, dentro l'immagine se c'è spazio.</summary>
    public void Place(RectangleF source, Size image)
    {
        if (source.Width < 5 || source.Height < 5) source = new RectangleF(source.X - 20, source.Y - 20, 40, 40);
        Target = new PointF(source.X + source.Width / 2, source.Y + source.Height / 2);
        float diameter = Math.Clamp(Math.Max(source.Width, source.Height) * Math.Max(1, Style.Magnify), 60f, 360f);
        float distance = diameter / 2 + diameter / Math.Max(1, Style.Magnify) / 2 + 24;
        float dx = distance * 0.8f, dy = -distance * 0.8f;
        if (Target.X + dx + diameter / 2 > image.Width && Target.X - dx - diameter / 2 >= 0) dx = -dx;
        if (Target.Y + dy - diameter / 2 < 0 && Target.Y - dy + diameter / 2 <= image.Height) dy = -dy;
        Bounds = new RectangleF(Target.X + dx - diameter / 2, Target.Y + dy - diameter / 2, diameter, diameter);
        Placed = true;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        if (!Placed || Bounds.Width < 2 || Bounds.Height < 2) return;
        var lens = Lens;
        var source = Source;

        // Cono tra la zona e la lente
        if (Geometry.CircleTangents(Target, SourceRadius, Center, LensRadius) is { } t)
        {
            using var cone = new GraphicsPath();
            cone.AddPolygon([t.A1, t.B1, t.B2, t.A2]);
            using var coneFill = new SolidBrush(Color.FromArgb(Math.Min(50, (int)Style.Line.A), Style.Line));
            g.FillPath(coneFill, cone);
            using var coneLine = new Pen(Color.FromArgb(Math.Min(170, (int)Style.Line.A), Style.Line), 1f);
            g.DrawLine(coneLine, t.A1, t.B1);
            g.DrawLine(coneLine, t.A2, t.B2);
        }
        using (var sourcePen = new Pen(Style.Line, Math.Max(1f, Style.Thickness / 2f))) g.DrawEllipse(sourcePen, source);

        using var circle = new GraphicsPath();
        circle.AddEllipse(lens);
        if (Style.Shadow) DropShadow(g, circle);
        var state = g.Save();
        g.SetClip(circle, CombineMode.Intersect);
        g.FillEllipse(Brushes.White, lens);
        g.InterpolationMode = Style.Magnify >= 3 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(context.Background, lens, source, GraphicsUnit.Pixel);
        g.Restore(state);
        if (Style.Thickness > 0)
        {
            using var border = new Pen(Style.Line, Style.Thickness);
            g.DrawEllipse(border, lens);
        }
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (!Placed) return base.HitTest(p, tolerance);
        using var path = new GraphicsPath();
        path.AddEllipse(RectangleF.Inflate(Lens, tolerance, tolerance));
        if (path.IsVisible(p)) return true;
        return Geometry.Distance(p, Target) <= SourceRadius + tolerance;
    }

    public override void Offset(float dx, float dy)
    {
        base.Offset(dx, dy);
        Target = new PointF(Target.X + dx, Target.Y + dy);
    }

    public override void Map(Func<PointF, PointF> map)
    {
        base.Map(map);
        Target = map(Target);
    }

    public override int HandleCount => Placed ? 9 : 8;
    public override PointF GetHandle(int index) => index == 8 ? Target : base.GetHandle(index);
    public override bool AccentHandle(int index) => index == 8;

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter)
    {
        // La lente resta un cerchio
        if (index == 8) Target = p;
        else base.MoveHandle(index, start, p, true, fromCenter);
    }
}

/// <summary>Parentesi graffa nel rettangolo: verticale se è più alto che largo. <see cref="Flip"/> la gira dall'altra parte.</summary>
internal sealed class BraceDrawable : Drawable
{
    public bool Flip;

    public override ToolKind Kind => ToolKind.Brace;
    public override StyleProps Uses => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow;

    private GraphicsPath CreatePath()
    {
        bool vertical = Bounds.Height >= Bounds.Width;
        float length = vertical ? Bounds.Height : Bounds.Width, depth = vertical ? Bounds.Width : Bounds.Height;
        // u corre lungo la graffa, v va dal lato aperto (0) alla punta (depth)
        PointF P(float u, float v)
        {
            if (Flip) v = depth - v;
            return vertical ? new PointF(Bounds.X + v, Bounds.Y + u) : new PointF(Bounds.X + u, Bounds.Y + v);
        }
        float m = depth / 2, r = Math.Min(m, length / 4), mid = length / 2;
        var path = new GraphicsPath();
        path.AddBezier(P(0, 0), P(0, m), P(0, m), P(r, m));
        path.AddLine(P(r, m), P(mid - r, m));
        path.AddBezier(P(mid - r, m), P(mid, m), P(mid, m), P(mid, depth));
        path.AddBezier(P(mid, depth), P(mid, m), P(mid, m), P(mid + r, m));
        path.AddLine(P(mid + r, m), P(length - r, m));
        path.AddBezier(P(length - r, m), P(length, m), P(length, m), P(length, 0));
        return path;
    }

    public override void Draw(Graphics g, DrawContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;
        using var path = CreatePath();
        Stroke(g, path, Style, false, pen => { pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; });
    }

    public override bool HitTest(PointF p, float tolerance)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return false;
        using var path = CreatePath();
        return HitPath(path, p, Style, false, tolerance + 2);
    }
}

/// <summary>Calcoli geometrici dell'editor, senza interfaccia.</summary>
internal static class Geometry
{
    /// <summary>Un rettangolo con gli angoli arrotondati; con raggio sotto 1 px è un rettangolo normale.</summary>
    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2f);
        if (radius < 1f)
        {
            path.AddRectangle(r);
            return path;
        }
        float d = radius * 2;
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Segnaposto: il cerchio <paramref name="head"/> unito al triangolo che scende fino a <paramref name="tip"/>.</summary>
    public static GraphicsPath Pin(RectangleF head, PointF tip)
    {
        var path = new GraphicsPath { FillMode = FillMode.Winding };
        path.AddEllipse(head);
        float r = head.Width / 2;
        var c = new PointF(head.X + r, head.Y + r);
        float distance = Distance(c, tip);
        if (distance > r + 0.5f)
        {
            float toTip = MathF.Atan2(tip.Y - c.Y, tip.X - c.X), spread = MathF.Acos(r / distance);
            path.AddPolygon(
            [
                new PointF(c.X + r * MathF.Cos(toTip + spread), c.Y + r * MathF.Sin(toTip + spread)),
                tip,
                new PointF(c.X + r * MathF.Cos(toTip - spread), c.Y + r * MathF.Sin(toTip - spread)),
            ]);
        }
        return path;
    }

    /// <summary>
    /// Il contorno di una freccia piena da <paramref name="a"/> a <paramref name="b"/>: semilarghezza del corpo in partenza e in arrivo,
    /// semilarghezza e lunghezza delle punte, punte presenti sui due lati.
    /// </summary>
    public static PointF[] ArrowPolygon(PointF a, PointF b, float halfA, float halfB, float headHalf, float headLength, bool headA, bool headB)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 0.01f) return [];
        float ux = dx / length, uy = dy / length, nx = -uy, ny = ux;
        // Le punte non possono essere più lunghe della freccia
        float room = (headA && headB ? length / 2 : length) * 0.9f;
        if (headLength > room)
        {
            headHalf *= room / headLength;
            headLength = room;
        }
        PointF P(PointF o, float along, float across) => new(o.X + ux * along + nx * across, o.Y + uy * along + ny * across);

        var points = new List<PointF>(10);
        if (headA)
        {
            points.Add(a);
            points.Add(P(a, headLength, headHalf));
            points.Add(P(a, headLength, Math.Min(halfA, headHalf)));
        }
        else points.Add(P(a, 0, halfA));
        if (headB)
        {
            points.Add(P(b, -headLength, Math.Min(halfB, headHalf)));
            points.Add(P(b, -headLength, headHalf));
            points.Add(b);
            points.Add(P(b, -headLength, -headHalf));
            points.Add(P(b, -headLength, -Math.Min(halfB, headHalf)));
        }
        else
        {
            points.Add(P(b, 0, halfB));
            points.Add(P(b, 0, -halfB));
        }
        if (headA)
        {
            points.Add(P(a, headLength, -Math.Min(halfA, headHalf)));
            points.Add(P(a, headLength, -headHalf));
        }
        else points.Add(P(a, 0, -halfA));
        return [.. points];
    }

    /// <summary>
    /// Le due tangenti esterne a due cerchi: punti A sul primo, B sul secondo. null se un cerchio contiene l'altro.
    /// </summary>
    public static (PointF A1, PointF B1, PointF A2, PointF B2)? CircleTangents(PointF c1, float r1, PointF c2, float r2)
    {
        float dx = c2.X - c1.X, dy = c2.Y - c1.Y, d = MathF.Sqrt(dx * dx + dy * dy);
        if (d <= Math.Abs(r1 - r2) + 0.5f) return null;
        float direction = MathF.Atan2(dy, dx), spread = MathF.Acos((r1 - r2) / d);
        PointF On(PointF c, float r, float angle) => new(c.X + r * MathF.Cos(angle), c.Y + r * MathF.Sin(angle));
        return (On(c1, r1, direction + spread), On(c2, r2, direction + spread), On(c1, r1, direction - spread), On(c2, r2, direction - spread));
    }

    public static RectangleF FromCorners(PointF a, PointF b) =>
        RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    public static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Il punto più vicino a <paramref name="p"/> su una retta che parte da <paramref name="origin"/> con angolo multiplo di 15°.</summary>
    public static PointF SnapAngle(PointF origin, PointF p)
    {
        float dx = p.X - origin.X, dy = p.Y - origin.Y;
        float length = MathF.Sqrt(dx * dx + dy * dy);
        if (length < 0.001f) return p;
        const float step = MathF.PI / 12f;
        float angle = MathF.Round(MathF.Atan2(dy, dx) / step) * step;
        return new PointF(origin.X + MathF.Cos(angle) * length, origin.Y + MathF.Sin(angle) * length);
    }

    /// <summary>Porta un punto dal rettangolo <paramref name="from"/> alla stessa posizione relativa in <paramref name="to"/>.</summary>
    public static PointF Rescale(PointF p, RectangleF from, RectangleF to)
    {
        float fx = from.Width < 0.001f ? 0.5f : (p.X - from.X) / from.Width;
        float fy = from.Height < 0.001f ? 0.5f : (p.Y - from.Y) / from.Height;
        return new PointF(to.X + fx * to.Width, to.Y + fy * to.Height);
    }

    /// <summary>
    /// Il rettangolo dopo aver trascinato una maniglia (0 TL, 1 T, 2 TR, 3 R, 4 BR, 5 B, 6 BL, 7 L) nel punto <paramref name="p"/>.
    /// </summary>
    public static RectangleF ResizeBox(RectangleF start, int handle, PointF p, bool keepRatio, bool fromCenter)
    {
        float l = start.Left, t = start.Top, r = start.Right, b = start.Bottom;
        bool left = handle is 0 or 6 or 7, right = handle is 2 or 3 or 4, top = handle is 0 or 1 or 2, bottom = handle is 4 or 5 or 6;
        if (left) l = p.X;
        if (right) r = p.X;
        if (top) t = p.Y;
        if (bottom) b = p.Y;

        if (keepRatio && start.Width > 0.001f && start.Height > 0.001f)
        {
            float ratio = start.Width / start.Height;
            float w = Math.Abs(r - l), h = Math.Abs(b - t);
            bool corner = (left || right) && (top || bottom);
            if (corner ? w / ratio > h : left || right) h = w / ratio;
            else w = h * ratio;
            if (left) l = r - Math.Sign(r - l == 0 ? 1 : r - l) * w; else if (right) r = l + Math.Sign(r - l == 0 ? 1 : r - l) * w;
            else { float cx = (start.Left + start.Right) / 2; l = cx - w / 2; r = cx + w / 2; }
            if (top) t = b - Math.Sign(b - t == 0 ? 1 : b - t) * h; else if (bottom) b = t + Math.Sign(b - t == 0 ? 1 : b - t) * h;
            else { float cy = (start.Top + start.Bottom) / 2; t = cy - h / 2; b = cy + h / 2; }
        }

        if (fromCenter)
        {
            float cx = (start.Left + start.Right) / 2, cy = (start.Top + start.Bottom) / 2;
            float halfW = Math.Max(Math.Abs(l - cx), Math.Abs(r - cx)), halfH = Math.Max(Math.Abs(t - cy), Math.Abs(b - cy));
            if (!left && !right) halfW = keepRatio ? halfW : start.Width / 2;
            if (!top && !bottom) halfH = keepRatio ? halfH : start.Height / 2;
            l = cx - halfW; r = cx + halfW; t = cy - halfH; b = cy + halfH;
        }

        return FromCorners(new PointF(l, t), new PointF(r, b));
    }
}
