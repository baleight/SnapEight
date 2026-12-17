using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace SnapEight.Editor;

/// <summary>Icone disegnate a runtime: nessun file immagine da distribuire e nitide a ogni DPI.</summary>
internal static class Icons
{
    private static readonly string GlyphFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>Salva ed esci (dischetto con la freccia verso il basso).</summary>
    public const string SaveExit = "\uE78C";

    /// <summary>Forbici: ritaglia inverso.</summary>
    public const string Cut = "\uE8C6";

    public const string Accept = "", Cancel = "", Save = "", SaveAs = "", Copy = "",
        Undo = "", Redo = "", Crop = "", Rotate = "", Resize = "";

    private static bool FontExists(string name)
    {
        using var font = new Font(name, 10f);
        return font.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Un simbolo del font di icone di Windows.</summary>
    public static Bitmap Glyph(string glyph, int size, Color color, bool mirror = false)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(GlyphFont, size * 0.72f, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), format);
        if (mirror) bitmap.RotateFlip(RotateFlipType.RotateNoneFlipX);
        return bitmap;
    }

    /// <summary>Icona disegnata con una funzione, su una griglia 0..1.</summary>
    public static Bitmap Draw(int size, Action<Graphics, float> paint)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        paint(g, size);
        return bitmap;
    }

    public static Bitmap Border(int size, Color color) => Draw(size, (g, s) =>
    {
        using var pen = new Pen(color, s * 0.14f);
        g.DrawRectangle(pen, s * 0.18f, s * 0.18f, s * 0.64f, s * 0.64f);
    });

    public static Bitmap Ocr(int size, Color color) => Draw(size, (g, s) =>
    {
        using var pen = new Pen(color, Math.Max(1f, s * 0.06f)) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, s * 0.1f, s * 0.14f, s * 0.8f, s * 0.72f);
        using var font = new Font("Segoe UI", s * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("T", font, brush, new RectangleF(0, 0, s, s), format);
    });

    public static Bitmap ColorSwatch(int size, Color color, bool outlineOnly) => Draw(size, (g, s) =>
    {
        var rect = new RectangleF(s * 0.12f, s * 0.12f, s * 0.76f, s * 0.76f);
        if (color.A == 0)
        {
            g.FillRectangle(Brushes.White, rect);
            using var red = new Pen(Color.Red, Math.Max(1f, s * 0.08f));
            g.DrawLine(red, rect.Left, rect.Bottom, rect.Right, rect.Top);
        }
        else if (outlineOnly)
        {
            using var pen = new Pen(color, s * 0.2f);
            g.DrawRectangle(pen, rect.X + s * 0.1f, rect.Y + s * 0.1f, rect.Width - s * 0.2f, rect.Height - s * 0.2f);
        }
        else
        {
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, rect);
        }
        g.SmoothingMode = SmoothingMode.None;
        g.DrawRectangle(Pens.Gray, rect.X, rect.Y, rect.Width, rect.Height);
    });

    public const string Picture = "";

    /// <summary>Un triangolino nell'angolo in basso a destra: lo strumento ha un pannello di stili rapidi.</summary>
    public static Bitmap MarkCorner(Bitmap icon, Color color)
    {
        using var g = Graphics.FromImage(icon);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = icon.Width, m = Math.Max(3f, s * 0.2f);
        using var brush = new SolidBrush(Color.FromArgb(150, color));
        g.FillPolygon(brush, new[] { new PointF(s, s - m), new PointF(s, s), new PointF(s - m, s) });
        return icon;
    }

    /// <summary>L'icona di uno strumento di disegno; per il numero di passo mostra il prossimo numero (o lettera).</summary>
    public static Bitmap Tool(ToolKind tool, int size, Color color, string stepLabel = "1") => Draw(size, (g, s) =>
    {
        using var pen = new Pen(color, Math.Max(1.5f, s * 0.08f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        var box = new RectangleF(s * 0.15f, s * 0.22f, s * 0.7f, s * 0.56f);
        switch (tool)
        {
            case ToolKind.Select:
                g.FillPolygon(brush, new[]
                {
                    new PointF(s * 0.28f, s * 0.12f), new PointF(s * 0.28f, s * 0.78f), new PointF(s * 0.44f, s * 0.62f),
                    new PointF(s * 0.56f, s * 0.88f), new PointF(s * 0.66f, s * 0.83f), new PointF(s * 0.54f, s * 0.58f), new PointF(s * 0.76f, s * 0.58f),
                });
                break;
            case ToolKind.Rect: g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height); break;
            case ToolKind.Ellipse: g.DrawEllipse(pen, box); break;
            case ToolKind.Line: g.DrawLine(pen, s * 0.18f, s * 0.82f, s * 0.82f, s * 0.18f); break;
            case ToolKind.Arrow:
                g.DrawLine(pen, s * 0.18f, s * 0.82f, s * 0.8f, s * 0.2f);
                g.DrawLines(pen, [new PointF(s * 0.48f, s * 0.2f), new PointF(s * 0.8f, s * 0.2f), new PointF(s * 0.8f, s * 0.52f)]);
                break;
            case ToolKind.Freehand:
                g.DrawBezier(pen, s * 0.12f, s * 0.7f, s * 0.35f, s * 0.05f, s * 0.6f, s * 1.0f, s * 0.88f, s * 0.3f);
                break;
            case ToolKind.Text:
                using (var font = new Font("Segoe UI", s * 0.72f, FontStyle.Bold, GraphicsUnit.Pixel))
                    g.DrawString("T", font, brush, new RectangleF(0, 0, s, s), format);
                break;
            case ToolKind.Bubble:
                using (var path = new GraphicsPath())
                {
                    var b = new RectangleF(s * 0.12f, s * 0.16f, s * 0.76f, s * 0.48f);
                    path.AddLines(new[]
                    {
                        new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(s * 0.5f, b.Bottom),
                        new PointF(s * 0.3f, s * 0.88f), new PointF(s * 0.34f, b.Bottom), new PointF(b.Left, b.Bottom),
                    });
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                break;
            case ToolKind.Step:
                using (var red = new SolidBrush(Color.FromArgb(170, 0, 0))) g.FillEllipse(red, s * 0.1f, s * 0.1f, s * 0.8f, s * 0.8f);
                using (var font = new Font("Segoe UI", s * (stepLabel.Length > 1 ? 0.4f : 0.5f), FontStyle.Bold, GraphicsUnit.Pixel))
                    g.DrawString(stepLabel, font, Brushes.White, new RectangleF(0, 0, s, s), format);
                break;
            case ToolKind.Polyline:
                g.DrawLines(pen, [new PointF(s * 0.12f, s * 0.8f), new PointF(s * 0.36f, s * 0.3f), new PointF(s * 0.6f, s * 0.72f), new PointF(s * 0.86f, s * 0.22f)]);
                g.FillEllipse(brush, s * 0.06f, s * 0.74f, s * 0.14f, s * 0.14f);
                break;
            case ToolKind.Magnifier:
                g.DrawEllipse(pen, s * 0.14f, s * 0.12f, s * 0.52f, s * 0.52f);
                using (var handle = new Pen(color, Math.Max(2.5f, s * 0.16f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(handle, s * 0.62f, s * 0.6f, s * 0.86f, s * 0.84f);
                g.DrawLine(pen, s * 0.3f, s * 0.38f, s * 0.5f, s * 0.38f);
                g.DrawLine(pen, s * 0.4f, s * 0.28f, s * 0.4f, s * 0.48f);
                break;
            case ToolKind.Brace:
                using (var path = new GraphicsPath())
                {
                    float l = s * 0.34f, r = s * 0.66f, m = s * 0.5f, t = s * 0.1f, b = s * 0.9f, c = s * 0.5f, q = s * 0.12f;
                    path.AddBezier(l, t, m, t, m, t, m, t + q);
                    path.AddLine(m, t + q, m, c - q);
                    path.AddBezier(m, c - q, m, c, m, c, r, c);
                    path.AddBezier(r, c, m, c, m, c, m, c + q);
                    path.AddLine(m, c + q, m, b - q);
                    path.AddBezier(m, b - q, m, b, m, b, l, b);
                    g.DrawPath(pen, path);
                }
                break;
            case ToolKind.Stamp:
                g.DrawEllipse(pen, s * 0.12f, s * 0.12f, s * 0.76f, s * 0.76f);
                g.FillEllipse(brush, s * 0.33f, s * 0.34f, s * 0.1f, s * 0.12f);
                g.FillEllipse(brush, s * 0.57f, s * 0.34f, s * 0.1f, s * 0.12f);
                g.DrawArc(pen, s * 0.3f, s * 0.36f, s * 0.4f, s * 0.32f, 20, 140);
                break;
            case ToolKind.Highlight:
                using (var yellow = new SolidBrush(Color.FromArgb(255, 235, 60))) g.FillRectangle(yellow, s * 0.1f, s * 0.3f, s * 0.8f, s * 0.4f);
                using (var font = new Font("Segoe UI", s * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel))
                    g.DrawString("ab", font, Brushes.Black, new RectangleF(0, 0, s, s), format);
                break;
            case ToolKind.Obfuscate:
                g.SmoothingMode = SmoothingMode.None;
                float cell = s * 0.2f;
                for (int y = 0; y < 3; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        using var shade = new SolidBrush(Color.FromArgb((x + y) % 2 == 0 ? 220 : 90, color));
                        g.FillRectangle(shade, s * 0.1f + x * cell, s * 0.2f + y * cell, cell, cell);
                    }
                }
                break;
        }
    });
}
