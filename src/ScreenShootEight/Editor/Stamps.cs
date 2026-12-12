using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ScreenShootEight.Localization;
using ScreenShootEight.Output;

namespace ScreenShootEight.Editor;

internal enum StampKind { Vector, Emoji, File }

/// <summary>Quale timbro: un disegno vettoriale incluso, un'emoji o un file immagine dell'utente.</summary>
internal readonly record struct StampRef(StampKind Kind, string Id)
{
    /// <summary>Forma testuale per le impostazioni: "v:ok", "e:😀", "f:C:\…\logo.png".</summary>
    public string Encode() => (Kind switch { StampKind.Emoji => "e:", StampKind.File => "f:", _ => "v:" }) + Id;

    public static StampRef? Decode(string text)
    {
        if (text.Length < 3 || text[1] != ':') return null;
        var kind = text[0] switch { 'e' => StampKind.Emoji, 'f' => StampKind.File, 'v' => StampKind.Vector, _ => (StampKind?)null };
        return kind is { } k ? new StampRef(k, text[2..]) : null;
    }
}

/// <summary>Un timbro sull'immagine. Le proporzioni restano bloccate quando si ridimensiona.</summary>
internal sealed class StampDrawable(StampRef stamp) : Drawable
{
    public StampRef Stamp { get; } = stamp;

    public override ToolKind Kind => ToolKind.Stamp;
    public override StyleProps Uses => Stamps.IsTintable(Stamp) ? StyleProps.Line : StyleProps.None;
    public override RectangleF VisualBounds => RectangleF.Inflate(Bounds, 4, 4);

    public override void Draw(Graphics g, DrawContext context) => Stamps.Draw(g, Stamp, Bounds, Style.Line);

    public override void MoveHandle(int index, Drawable start, PointF p, bool keepRatio, bool fromCenter) =>
        base.MoveHandle(index, start, p, true, fromCenter);
}

/// <summary>La raccolta dei timbri: disegni vettoriali fatti in codice, emoji a colori e immagini della cartella dell'utente.</summary>
internal static class Stamps
{
    public static readonly string[] Classic =
        ["ok-circle", "ok", "no-circle", "no", "question", "exclaim", "warning", "info", "forbidden", "star", "bug", "new"];

    public static readonly string[] Arrows =
        ["arrow-l-g", "arrow-r-g", "arrow-u-g", "arrow-d-g", "arrow-l-r", "arrow-r-r", "arrow-u-r", "arrow-d-r"];

    public static readonly string[] Mouse =
        ["cursor", "cursor-click", "cursor-ripple", "hand", "hand-click", "mouse", "mouse-left", "mouse-right", "mouse-wheel",
         "label-click", "label-double", "label-left", "label-right", "label-drag"];

    public static readonly string[] Texts =
        ["text-approved", "text-rejected", "text-draft", "text-confidential", "text-urgent", "text-done", "text-true", "text-false"];

    public static readonly string[] Positive = ["👍", "❤️", "😆", "😊", "😍", "😂", "😅", "✌️", "😎", "🙂", "😀", "🎉"];
    public static readonly string[] Negative = ["👎", "💔", "🤢", "😲", "🥺", "😡", "💩", "😭", "☹️", "😟"];
    public static readonly string[] Symbols = ["✅", "❌", "⚠️", "⭐", "🔥", "💡", "📌", "🎯", "👉", "👈", "👆", "👇", "⏱️", "🔒"];

    private static readonly Color Green = Color.FromArgb(40, 170, 80), RedColor = Color.FromArgb(215, 40, 40),
        Orange = Color.FromArgb(245, 120, 20), BlueColor = Color.FromArgb(0, 115, 210);

    private static readonly Dictionary<(string, int), Bitmap?> EmojiCache = [];
    private static readonly Dictionary<string, Bitmap?> FileCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>I timbri di testo e le etichette si colorano con il colore della linea.</summary>
    public static bool IsTintable(StampRef stamp) => stamp.Kind == StampKind.Vector && stamp.Id.StartsWith("text-", StringComparison.Ordinal);

    public static bool IsWide(StampRef stamp) => stamp.Kind == StampKind.Vector && (stamp.Id.StartsWith("text-", StringComparison.Ordinal) || stamp.Id.StartsWith("label-", StringComparison.Ordinal));

    /// <summary>Il testo di un timbro di testo o di un'etichetta del mouse.</summary>
    public static string Caption(string id) => id.StartsWith("text-", StringComparison.Ordinal) || id.StartsWith("label-", StringComparison.Ordinal)
        ? L.T("stamp." + id)
        : "";

    /// <summary>Larghezza diviso altezza del timbro.</summary>
    public static float AspectRatio(StampRef stamp)
    {
        if (stamp.Kind == StampKind.File)
        {
            var image = FileBitmap(stamp.Id);
            return image is null ? 1f : image.Width / (float)Math.Max(1, image.Height);
        }
        if (!IsWide(stamp)) return 1f;
        using var bitmap = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bitmap);
        using var font = new Font("Segoe UI", 40f, FontStyle.Bold, GraphicsUnit.Pixel);
        float text = g.MeasureString(Caption(stamp.Id), font).Width / 40f;
        // Stesse proporzioni di TextStamp (font = 0,434 × altezza) e di MouseLabel (font = 0,33 × altezza), più i margini
        return stamp.Id.StartsWith("label-", StringComparison.Ordinal) ? text * 0.33f + 1.0f : text * 0.434f + 0.5f;
    }

    /// <summary>La dimensione iniziale di un timbro, con il fattore scelto nel selettore.</summary>
    public static SizeF DefaultSize(StampRef stamp, float scale)
    {
        if (stamp.Kind == StampKind.File && FileBitmap(stamp.Id) is { } image)
        {
            float fit = Math.Min(1f, 160f * scale / Math.Max(image.Width, image.Height));
            return new SizeF(image.Width * fit, image.Height * fit);
        }
        float height = (IsWide(stamp) ? 44f : 56f) * scale;
        return new SizeF(height * AspectRatio(stamp), height);
    }

    public static Bitmap? FileBitmap(string path)
    {
        if (FileCache.TryGetValue(path, out var cached)) return cached;
        Bitmap? image = null;
        try
        {
            if (File.Exists(path)) image = ImageWriter.Load(path);
        }
        catch (Exception ex)
        {
            App.Log.Error("Timbro non leggibile: " + path, ex);
        }
        FileCache[path] = image;
        return image;
    }

    /// <summary>L'emoji già disegnata a colori, alla dimensione arrotondata per eccesso a 32, 64, 128, 256 o 512 px.</summary>
    public static Bitmap? EmojiBitmap(string emoji, float pixels)
    {
        int size = 32;
        while (size < pixels && size < 512) size *= 2;
        if (EmojiCache.TryGetValue((emoji, size), out var cached)) return cached;
        var bitmap = Native.Direct2D.RenderColorText(emoji, size);
        EmojiCache[(emoji, size)] = bitmap;
        return bitmap;
    }

    public static void Draw(Graphics g, StampRef stamp, RectangleF bounds, Color tint)
    {
        if (bounds.Width < 1 || bounds.Height < 1) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        try
        {
            switch (stamp.Kind)
            {
                case StampKind.Emoji:
                    float zoom;
                    using (var transform = g.Transform) zoom = Math.Max(1f, transform.Elements[0]);
                    float side = Math.Max(bounds.Width, bounds.Height) * zoom;
                    if (EmojiBitmap(stamp.Id, side) is { } emoji) g.DrawImage(emoji, bounds);
                    else DrawCentered(g, stamp.Id, "Segoe UI Emoji", FontStyle.Regular, bounds, Color.Black, 0.74f);
                    break;
                case StampKind.File:
                    if (FileBitmap(stamp.Id) is { } image) g.DrawImage(image, bounds);
                    else Missing(g, bounds);
                    break;
                default:
                    DrawVector(g, stamp.Id, bounds, tint);
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void Missing(Graphics g, RectangleF r)
    {
        using var pen = new Pen(Color.Gray, 2) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        g.DrawLine(pen, r.Left, r.Top, r.Right, r.Bottom);
        g.DrawLine(pen, r.Right, r.Top, r.Left, r.Bottom);
    }

    private static void DrawCentered(Graphics g, string text, string fontName, FontStyle style, RectangleF area, Color color, float scale)
    {
        using var font = new Font(fontName, Math.Max(2f, area.Height * scale), style, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, brush, area, format);
    }

    // ---- disegni vettoriali ----------------------------------------------------------------

    private static void DrawVector(Graphics g, string id, RectangleF r, Color tint)
    {
        if (id.StartsWith("text-", StringComparison.Ordinal))
        {
            TextStamp(g, Caption(id), r, tint);
            return;
        }
        if (id.StartsWith("label-", StringComparison.Ordinal))
        {
            MouseLabel(g, Caption(id), r, id == "label-drag");
            return;
        }

        // I disegni quadrati sono descritti su una griglia 100×100
        float side = Math.Min(r.Width, r.Height);
        g.TranslateTransform(r.X + (r.Width - side) / 2, r.Y + (r.Height - side) / 2);
        g.ScaleTransform(side / 100f, side / 100f);

        if (id.StartsWith("arrow-", StringComparison.Ordinal))
        {
            BlockArrow(g, id[6], id[^1] == 'g' ? Green : RedColor);
            return;
        }
        switch (id)
        {
            case "ok-circle":
                Disc(g, Green);
                Line(g, Color.White, 12, (28, 52), (44, 68), (73, 35));
                break;
            case "ok":
                Line(g, Color.FromArgb(30, 110, 50), 22, (14, 54), (40, 80), (88, 24));
                Line(g, Green, 15, (14, 54), (40, 80), (88, 24));
                break;
            case "no-circle":
                Disc(g, RedColor);
                Line(g, Color.White, 12, (33, 33), (67, 67));
                Line(g, Color.White, 12, (67, 33), (33, 67));
                break;
            case "no":
                Line(g, Color.FromArgb(150, 20, 20), 24, (20, 20), (80, 80));
                Line(g, Color.FromArgb(150, 20, 20), 24, (80, 20), (20, 80));
                Line(g, RedColor, 17, (20, 20), (80, 80));
                Line(g, RedColor, 17, (80, 20), (20, 80));
                break;
            case "question":
                using (var path = Geometry.RoundRect(new RectangleF(8, 8, 84, 68), 14))
                {
                    path.AddPolygon(new PointF[] { new(26, 70), new(22, 94), new(46, 70) });
                    path.FillMode = FillMode.Winding;
                    g.FillPath(Brushes.White, path);
                    using var pen = new Pen(Color.FromArgb(90, 90, 90), 4);
                    g.DrawPath(pen, path);
                }
                DrawCentered(g, "?", "Segoe UI", FontStyle.Bold, new RectangleF(8, 6, 84, 70), Color.FromArgb(60, 60, 60), 0.75f);
                break;
            case "exclaim":
                Disc(g, RedColor);
                Exclamation(g, Color.White);
                break;
            case "warning":
                using (var path = new GraphicsPath())
                {
                    path.AddPolygon(new PointF[] { new(50, 8), new(95, 88), new(5, 88) });
                    using var pen = new Pen(Color.FromArgb(250, 195, 20), 10) { LineJoin = LineJoin.Round };
                    using var brush = new SolidBrush(Color.FromArgb(250, 195, 20));
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                Line(g, Color.FromArgb(40, 40, 40), 10, (50, 36), (50, 62));
                g.FillEllipse(Brushes.Black, 44.5f, 70, 11, 11);
                break;
            case "info":
                Disc(g, BlueColor);
                Line(g, Color.White, 11, (50, 45), (50, 76));
                g.FillEllipse(Brushes.White, 43, 20, 14, 14);
                break;
            case "forbidden":
                using (var pen = new Pen(RedColor, 13))
                {
                    g.FillEllipse(Brushes.White, 8, 8, 84, 84);
                    g.DrawEllipse(pen, 10, 10, 80, 80);
                    g.DrawLine(pen, 22, 22, 78, 78);
                }
                break;
            case "star":
                using (var path = new GraphicsPath())
                {
                    var points = new PointF[10];
                    for (int i = 0; i < 10; i++)
                    {
                        float radius = i % 2 == 0 ? 46 : 19, angle = -MathF.PI / 2 + i * MathF.PI / 5;
                        points[i] = new PointF(50 + radius * MathF.Cos(angle), 53 + radius * MathF.Sin(angle));
                    }
                    path.AddPolygon(points);
                    using var brush = new SolidBrush(Color.FromArgb(255, 205, 30));
                    using var pen = new Pen(Color.FromArgb(230, 140, 0), 4) { LineJoin = LineJoin.Round };
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                break;
            case "bug":
                Bug(g);
                break;
            case "new":
                using (var path = new GraphicsPath())
                {
                    var points = new PointF[32];
                    for (int i = 0; i < 32; i++)
                    {
                        float radius = i % 2 == 0 ? 48 : 40, angle = i * MathF.PI / 16;
                        points[i] = new PointF(50 + radius * MathF.Cos(angle), 50 + radius * MathF.Sin(angle));
                    }
                    path.AddPolygon(points);
                    using var brush = new SolidBrush(Orange);
                    g.FillPath(brush, path);
                }
                DrawCentered(g, "NEW", "Segoe UI", FontStyle.Bold, new RectangleF(0, 0, 100, 100), Color.White, 0.27f);
                break;
            case "cursor":
                Cursor(g, 0, 0, 1f);
                break;
            case "cursor-click":
                Rays(g, 30, 22);
                Cursor(g, 12, 12, 0.88f);
                break;
            case "cursor-ripple":
                using (var pen = new Pen(Color.FromArgb(200, BlueColor), 5))
                {
                    g.DrawEllipse(pen, 8, 4, 44, 44);
                    pen.Color = Color.FromArgb(110, BlueColor);
                    g.DrawEllipse(pen, -4, -8, 68, 68);
                }
                Cursor(g, 12, 10, 0.88f);
                break;
            case "hand":
                Hand(g, 0);
                break;
            case "hand-click":
                Rays(g, 47, 12);
                Hand(g, 8);
                break;
            case "mouse":
            case "mouse-left":
            case "mouse-right":
            case "mouse-wheel":
                MouseShape(g, id);
                break;
            default:
                Missing(g, new RectangleF(0, 0, 100, 100));
                break;
        }
    }

    private static void Disc(Graphics g, Color color)
    {
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 4, 4, 92, 92);
    }

    private static void Line(Graphics g, Color color, float width, params (float X, float Y)[] points)
    {
        using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, [.. points.Select(p => new PointF(p.X, p.Y))]);
    }

    private static void Exclamation(Graphics g, Color color)
    {
        Line(g, color, 12, (50, 22), (50, 56));
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 43, 66, 14, 14);
    }

    private static void BlockArrow(Graphics g, char direction, Color color)
    {
        PointF[] right = [new(6, 36), new(54, 36), new(54, 12), new(94, 50), new(54, 88), new(54, 64), new(6, 64)];
        float angle = direction switch { 'l' => 180, 'u' => -90, 'd' => 90, _ => 0 };
        var state = g.Save();
        g.TranslateTransform(50, 50);
        g.RotateTransform(angle);
        g.TranslateTransform(-50, -50);
        using var path = new GraphicsPath();
        path.AddPolygon(right);
        using var brush = new SolidBrush(color);
        using var pen = new Pen(ControlPaint.Dark(color, 0.1f), 3) { LineJoin = LineJoin.Round };
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
        g.Restore(state);
    }

    private static void Bug(Graphics g)
    {
        using var legs = new Pen(Color.FromArgb(40, 40, 40), 5) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (float y in new[] { 44f, 60f, 76f })
        {
            g.DrawLine(legs, 30, y, 12, y - 8);
            g.DrawLine(legs, 70, y, 88, y - 8);
        }
        g.DrawLine(legs, 42, 22, 34, 8);
        g.DrawLine(legs, 58, 22, 66, 8);
        using var body = new SolidBrush(RedColor);
        g.FillEllipse(body, 24, 30, 52, 62);
        g.FillEllipse(Brushes.Black, 36, 14, 28, 24);
        using var split = new Pen(Color.FromArgb(40, 40, 40), 4);
        g.DrawLine(split, 50, 38, 50, 90);
        foreach (var (x, y) in new[] { (34f, 50f), (56f, 52f), (36f, 70f), (56f, 72f) }) g.FillEllipse(Brushes.Black, x, y, 9, 9);
    }

    /// <summary>Il puntatore a freccia classico, con la punta in (x, y).</summary>
    private static void Cursor(Graphics g, float x, float y, float scale)
    {
        PointF[] shape = [new(30, 8), new(30, 82), new(47, 66), new(59, 93), new(72, 87), new(60, 61), new(82, 61)];
        using var path = new GraphicsPath();
        path.AddPolygon([.. shape.Select(p => new PointF(x + (p.X - 30) * scale + 30, y + (p.Y - 8) * scale + 8))]);
        using var pen = new Pen(Color.Black, 5) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
        g.FillPath(Brushes.White, path);
    }

    private static void Rays(Graphics g, float x, float y)
    {
        using var pen = new Pen(Orange, 6) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, x - 4, y - 8, x - 10, y - 20);
        g.DrawLine(pen, x - 10, y + 2, x - 24, y - 2);
        g.DrawLine(pen, x + 6, y - 8, x + 12, y - 20);
    }

    /// <summary>La mano che indica: prima tutti i contorni, poi i riempimenti, così restano solo i bordi esterni.</summary>
    private static void Hand(Graphics g, float dy)
    {
        var parts = new[]
        {
            new RectangleF(40, 8 + dy, 15, 52), new RectangleF(54, 38 + dy, 14, 30), new RectangleF(66, 42 + dy, 13, 28),
            new RectangleF(77, 47 + dy, 12, 26), new RectangleF(28, 50 + dy, 14, 24), new RectangleF(32, 52 + dy, 56, 42),
        };
        using var pen = new Pen(Color.Black, 9);
        foreach (var part in parts)
        {
            using var path = Geometry.RoundRect(part, 7);
            g.DrawPath(pen, path);
        }
        foreach (var part in parts)
        {
            using var path = Geometry.RoundRect(part, 7);
            g.FillPath(Brushes.White, path);
        }
    }

    private static void MouseShape(Graphics g, string id)
    {
        var body = new RectangleF(26, 8, 48, 84);
        using var path = Geometry.RoundRect(body, 24);
        g.FillPath(Brushes.White, path);
        var state = g.Save();
        g.SetClip(path);
        using var blue = new SolidBrush(BlueColor);
        if (id == "mouse-left") g.FillRectangle(blue, 26, 8, 24, 34);
        if (id == "mouse-right") g.FillRectangle(blue, 50, 8, 24, 34);
        g.Restore(state);
        using var pen = new Pen(Color.FromArgb(70, 70, 70), 4);
        g.DrawPath(pen, path);
        g.DrawLine(pen, 26, 42, 74, 42);
        g.DrawLine(pen, 50, 8, 50, 42);
        using var wheel = Geometry.RoundRect(new RectangleF(45, 16, 10, 18), 5);
        if (id == "mouse-wheel") g.FillPath(blue, wheel);
        else g.FillPath(Brushes.White, wheel);
        g.DrawPath(pen, wheel);
    }

    /// <summary>Timbro di testo: cornice doppia e lettere maiuscole nel colore scelto.</summary>
    private static void TextStamp(Graphics g, string text, RectangleF r, Color color)
    {
        float h = r.Height;
        var ink = Color.FromArgb(Math.Min(230, (int)color.A), color);
        using var outer = new Pen(ink, Math.Max(1f, h * 0.07f));
        using var inner = new Pen(ink, Math.Max(1f, h * 0.03f));
        var o = RectangleF.Inflate(r, -h * 0.05f, -h * 0.05f);
        var i = RectangleF.Inflate(r, -h * 0.15f, -h * 0.15f);
        using (var path = Geometry.RoundRect(o, h * 0.12f)) g.DrawPath(outer, path);
        using (var path = Geometry.RoundRect(i, h * 0.07f)) g.DrawPath(inner, path);
        DrawCentered(g, text, "Segoe UI", FontStyle.Bold, i, ink, 0.62f);
    }

    /// <summary>Etichetta blu con il testo e un puntatore in alto a sinistra.</summary>
    private static void MouseLabel(Graphics g, string text, RectangleF r, bool drag)
    {
        float h = r.Height;
        var pill = new RectangleF(r.X + h * 0.32f, r.Y + h * 0.3f, r.Width - h * 0.34f, h * 0.66f);
        using (var path = Geometry.RoundRect(pill, pill.Height / 2))
        {
            using var brush = new SolidBrush(BlueColor);
            g.FillPath(brush, path);
            using var pen = new Pen(Color.White, Math.Max(1f, h * 0.04f));
            g.DrawPath(pen, path);
        }
        var textArea = new RectangleF(pill.X + pill.Height * 0.5f, pill.Y, pill.Width - pill.Height * 0.7f, pill.Height);
        DrawCentered(g, text, "Segoe UI", FontStyle.Bold, textArea, Color.White, 0.5f);
        var state = g.Save();
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(h / 100f * 0.62f, h / 100f * 0.62f);
        if (drag)
        {
            using var pen = new Pen(Color.FromArgb(160, BlueColor), 4) { DashStyle = DashStyle.Dot };
            g.DrawLine(pen, 0, 0, 26, 6);
        }
        Cursor(g, 0, 0, 0.9f);
        g.Restore(state);
    }
}
