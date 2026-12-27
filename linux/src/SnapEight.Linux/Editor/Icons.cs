using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using SnapEight.App;

namespace SnapEight.Editor;

/// <summary>
/// Icone disegnate a runtime dai tracciati di <see cref="Symbols"/> (Material Symbols Outlined):
/// nessun file immagine né font da distribuire, e nitide a ogni DPI.
/// </summary>
internal static class Icons
{
    /// <summary>Lato della griglia dei tracciati.</summary>
    private const float Grid = 960f;

    /// <summary>Un'icona di <see cref="Symbols"/> in un quadrato di <paramref name="size"/> pixel.</summary>
    public static Bitmap Symbol(string data, int size, Color color, bool mirror = false)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        PaintSymbol(g, data, new RectangleF(0, 0, size, size), color);
        if (mirror) bitmap.RotateFlip(RotateFlipType.RotateNoneFlipX);
        return bitmap;
    }

    /// <summary>Disegna un'icona dentro <paramref name="box"/> (quadrato), senza passare da una bitmap.</summary>
    public static void PaintSymbol(Graphics g, string data, RectangleF box, Color color)
    {
        using var path = SymbolPath.Parse(data);
        float scale = Math.Min(box.Width, box.Height) / Grid;
        // La griglia va da y = -960 (in alto) a y = 0 (in basso)
        using var matrix = new Matrix(scale, 0, 0, scale, box.X, box.Y + Grid * scale);
        path.Transform(matrix);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        g.Restore(state);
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

    /// <summary>Il campione di un colore: quadrato con gli angoli arrotondati e un bordo sottile.</summary>
    public static Bitmap ColorSwatch(int size, Color color, bool outlineOnly) => Draw(size, (g, s) =>
    {
        var rect = new RectangleF(0.5f, 0.5f, s - 1f, s - 1f);
        float radius = s * 0.2f;
        using var shape = Theme.RoundRect(rect, radius);
        if (color.A == 0)
        {
            g.FillPath(Brushes.White, shape);
            var clip = g.Save();
            g.SetClip(shape);
            using var red = new Pen(Color.FromArgb(229, 72, 77), Math.Max(1.5f, s * 0.09f));
            g.DrawLine(red, rect.Left, rect.Bottom, rect.Right, rect.Top);
            g.Restore(clip);
        }
        else if (outlineOnly)
        {
            float w = s * 0.2f;
            using var inner = Theme.RoundRect(RectangleF.Inflate(rect, -w / 2, -w / 2), Math.Max(1f, radius - w / 2));
            using var pen = new Pen(color, w);
            g.DrawPath(pen, inner);
        }
        else
        {
            using var brush = new SolidBrush(color);
            g.FillPath(brush, shape);
        }
        using var border = new Pen(Color.FromArgb(120, 128, 128, 128));
        g.DrawPath(border, shape);
    });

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

    /// <summary>Il tracciato dell'icona di uno strumento.</summary>
    public static string ToolSymbol(ToolKind tool) => tool switch
    {
        ToolKind.Select => Symbols.Select,
        ToolKind.Rect => Symbols.Rectangle,
        ToolKind.Ellipse => Symbols.Circle,
        ToolKind.Line => Symbols.Line,
        ToolKind.Arrow => Symbols.Arrow,
        ToolKind.Polyline => Symbols.Polyline,
        ToolKind.Freehand => Symbols.Gesture,
        ToolKind.Text => Symbols.Title,
        ToolKind.Bubble => Symbols.Bubble,
        ToolKind.Step => Symbols.Circle,
        ToolKind.Highlight => Symbols.Highlighter,
        ToolKind.Obfuscate => Symbols.Blur,
        ToolKind.Magnifier => Symbols.ZoomIn,
        ToolKind.Brace => Symbols.Braces,
        ToolKind.Stamp => Symbols.Mood,
        ToolKind.Crop => Symbols.Crop,
        ToolKind.CutOut => Symbols.Cut,
        _ => Symbols.Select,
    };

    /// <summary>L'icona di uno strumento; per il numero di passo mostra il prossimo numero (o lettera) dentro il cerchio.</summary>
    public static Bitmap Tool(ToolKind tool, int size, Color color, string stepLabel = "1")
    {
        var bitmap = Symbol(ToolSymbol(tool), size, color);
        if (tool != ToolKind.Step) return bitmap;
        using var g = Graphics.FromImage(bitmap);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", size * (stepLabel.Length > 1 ? 0.36f : 0.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(stepLabel, font, brush, new RectangleF(0, 0, size, size), format);
        return bitmap;
    }
}

/// <summary>
/// Legge il tracciato di un SVG (attributo <c>d</c>) e ne fa un <see cref="GraphicsPath"/>. Comandi M L H V Q T C S Z,
/// assoluti e relativi: sono quelli che usano i Material Symbols. Gli archi (A) non servono e non sono gestiti.
/// </summary>
internal static class SymbolPath
{
    /// <exception cref="FormatException">Il tracciato usa un comando non gestito o è scritto male.</exception>
    public static GraphicsPath Parse(string data)
    {
        // Riempimento "non zero", il predefinito degli SVG: i contorni interni girano al contrario e restano vuoti
        var path = new GraphicsPath(FillMode.Winding);
        try
        {
            Read(data, path);
            return path;
        }
        catch
        {
            path.Dispose();
            throw;
        }
    }

    private static void Read(string d, GraphicsPath path)
    {
        int i = 0;
        char command = ' ', previous = ' ';
        PointF current = default, start = default, control = default;

        float Number()
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            int from = i;
            if (i < d.Length && d[i] is '-' or '+') i++;
            while (i < d.Length && char.IsAsciiDigit(d[i])) i++;
            if (i < d.Length && d[i] == '.')
            {
                i++;
                while (i < d.Length && char.IsAsciiDigit(d[i])) i++;
            }
            if (!float.TryParse(d.AsSpan(from, i - from), NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                throw new FormatException($"Numero non valido alla posizione {from} del tracciato");
            return value;
        }
        PointF Point(bool relative)
        {
            float x = Number(), y = Number();
            return relative ? new PointF(current.X + x, current.Y + y) : new PointF(x, y);
        }
        // Curva quadratica come cubica: i due punti di controllo stanno a due terzi verso quello della quadratica
        void Quadratic(PointF c, PointF end)
        {
            path.AddBezier(current,
                new PointF(current.X + (c.X - current.X) * 2 / 3, current.Y + (c.Y - current.Y) * 2 / 3),
                new PointF(end.X + (c.X - end.X) * 2 / 3, end.Y + (c.Y - end.Y) * 2 / 3), end);
            control = c;
            current = end;
        }
        PointF Reflected() => new(2 * current.X - control.X, 2 * current.Y - control.Y);

        while (true)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            if (i >= d.Length) break;
            if (char.IsAsciiLetter(d[i]))
            {
                command = d[i++];
                if (command is 'Z' or 'z')
                {
                    path.CloseFigure();
                    current = start;
                    previous = 'Z';
                    continue;
                }
            }
            else if (command == ' ') throw new FormatException("Il tracciato non comincia con un comando");

            bool relative = char.IsAsciiLetterLower(command);
            char op = char.ToUpperInvariant(command);
            switch (op)
            {
                case 'M':
                    current = start = Point(relative);
                    path.StartFigure();
                    // Le coppie che seguono un "sposta" sono linee
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                {
                    var end = Point(relative);
                    path.AddLine(current, end);
                    current = end;
                    break;
                }
                case 'H':
                {
                    float x = Number();
                    var end = new PointF(relative ? current.X + x : x, current.Y);
                    path.AddLine(current, end);
                    current = end;
                    break;
                }
                case 'V':
                {
                    float y = Number();
                    var end = new PointF(current.X, relative ? current.Y + y : y);
                    path.AddLine(current, end);
                    current = end;
                    break;
                }
                case 'Q':
                {
                    var c = Point(relative);
                    Quadratic(c, Point(relative));
                    break;
                }
                case 'T':
                {
                    var c = previous is 'Q' or 'T' ? Reflected() : current;
                    Quadratic(c, Point(relative));
                    break;
                }
                case 'C':
                {
                    PointF c1 = Point(relative), c2 = Point(relative), end = Point(relative);
                    path.AddBezier(current, c1, c2, end);
                    control = c2;
                    current = end;
                    break;
                }
                case 'S':
                {
                    var c1 = previous is 'C' or 'S' ? Reflected() : current;
                    PointF c2 = Point(relative), end = Point(relative);
                    path.AddBezier(current, c1, c2, end);
                    control = c2;
                    current = end;
                    break;
                }
                default:
                    throw new FormatException($"Comando «{command}» non gestito nel tracciato");
            }
            previous = op;
        }
    }
}
