using System.Collections.Concurrent;
using SkiaSharp;

namespace System.Drawing;

/// <summary>Trova i caratteri: quelli di Windows salvati nei file hanno un sostituto tra quelli installati.</summary>
internal static class Fonts
{
    private static readonly Dictionary<string, string[]> Substitutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = ["Selawik", "Adwaita Sans", "Inter", "Noto Sans", "Open Sans", "Cantarell", "DejaVu Sans"],
        ["Segoe Print"] = ["Comic Neue", "Comic Relief", "Caveat", "Patrick Hand", "Comic Sans MS", "Noto Sans"],
        ["Segoe UI Emoji"] = ["Noto Color Emoji", "Twemoji"],
        ["Calibri"] = ["Carlito"],
        ["Cambria"] = ["Caladea"],
        ["Arial"] = ["Liberation Sans", "Arimo"],
        ["Times New Roman"] = ["Liberation Serif", "Tinos"],
        ["Courier New"] = ["Liberation Mono", "Cousine"],
        ["Consolas"] = ["Inconsolata", "Adwaita Mono", "Noto Sans Mono", "DejaVu Sans Mono"],
        ["Comic Sans MS"] = ["Comic Neue", "Comic Relief"],
    };

    private static readonly Lazy<HashSet<string>> Installed = new(() => new(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase));
    private static readonly ConcurrentDictionary<(string, FontStyle), SKTypeface> Typefaces = new();
    private static readonly ConcurrentDictionary<(int, FontStyle), SKTypeface?> ForCharacter = new();

    /// <summary>I caratteri da proporre: quello predefinito dei file, poi quelli installati.</summary>
    public static IReadOnlyList<string> Families { get; } =
        [.. Installed.Value.Append("Segoe UI").Where(n => !n.StartsWith('.')).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Il carattere installato che si usa per <paramref name="name"/>.</summary>
    public static string Resolve(string name)
    {
        if (Installed.Value.Contains(name)) return name;
        return Substitutes.TryGetValue(name, out var list) && list.FirstOrDefault(Installed.Value.Contains) is { } found ? found : "sans-serif";
    }

    private static SKFontStyle Style(FontStyle style) => new(
        style.HasFlag(FontStyle.Bold) ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
        style.HasFlag(FontStyle.Italic) ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

    public static SKFont Create(string name, float pixels, FontStyle style)
    {
        var face = Typefaces.GetOrAdd((name, style), key => SKTypeface.FromFamilyName(Resolve(key.Item1), Style(key.Item2)) ?? SKTypeface.Default);
        return Configure(face, pixels, style);
    }

    public static SKFont Configure(SKTypeface face, float pixels, FontStyle style) => new(face, pixels)
    {
        Edging = SKFontEdging.Antialias,
        Subpixel = true,
        Hinting = SKFontHinting.None,
        // Famiglie senza il corsivo o il grassetto: si simulano, come fa Windows
        SkewX = style.HasFlag(FontStyle.Italic) && !face.IsItalic ? -0.2f : 0f,
        Embolden = style.HasFlag(FontStyle.Bold) && !face.IsBold,
    };

    private static readonly Lazy<SKTypeface?> Emoji = new(() =>
        Resolve("Segoe UI Emoji") is var name && Installed.Value.Contains(name) ? SKTypeface.FromFamilyName(name) : null);

    /// <summary>Il carattere delle emoji a colori, se è installato e ha questo simbolo: il sistema può proporne prima uno in bianco e nero.</summary>
    public static SKTypeface? ColorEmoji(int codepoint) => Emoji.Value is { } face && face.ContainsGlyph(codepoint) ? face : null;

    /// <summary>Un carattere che ha questo simbolo (emoji, scritture non latine), o null.</summary>
    public static SKTypeface? Fallback(int codepoint, FontStyle style) =>
        codepoint >= 0x1F000 && ColorEmoji(codepoint) is { } color ? color : ForCharacter.GetOrAdd((codepoint, style), key =>
        SKFontManager.Default.MatchCharacter(null, Style(key.Item2), null, key.Item1));
}

/// <summary>
/// Impaginazione del testo come <c>DrawString</c> di GDI+: a capo sulle parole dentro la larghezza data, allineamento
/// orizzontale e verticale, un sesto di em di margine ai lati.
/// </summary>
internal sealed class TextLayout
{
    private readonly record struct Run(string Text, SKTypeface? Face, float Width);

    private sealed record Line(List<Run> Runs, float Width);

    private readonly List<Line> _lines = [];
    private readonly Font _font;
    private readonly float _padding;

    private TextLayout(Font font)
    {
        _font = font;
        _padding = font.Skia.Size / 6f;
    }

    public SizeF Size => new(_lines.Max(l => l.Width) + _padding * 2, _lines.Count * _font.LineHeight);

    public static TextLayout Create(string text, Font font, float width, StringFormat? format)
    {
        var layout = new TextLayout(font);
        bool wrap = format is null || !format.FormatFlags.HasFlag(StringFormatFlags.NoWrap);
        float room = Math.Max(1f, width - layout._padding * 2);
        foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (!wrap || layout.Measure(paragraph) <= room) layout.Add(paragraph);
            else layout.Wrap(paragraph, room);
        }
        return layout;
    }

    private void Wrap(string text, float room)
    {
        int start = 0;
        while (start < text.Length)
        {
            // L'ultimo spazio che ci sta, altrimenti si spezza la parola
            int end = start, lastBreak = -1;
            while (end < text.Length)
            {
                int next = end + (char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1);
                if (text[end] == ' ') lastBreak = end;
                else if (Measure(text[start..next]) > room) break;
                end = next;
            }
            if (end >= text.Length)
            {
                Add(text[start..]);
                return;
            }
            if (lastBreak > start) end = lastBreak;
            else if (end == start) end = start + (char.IsHighSurrogate(text[start]) && start + 1 < text.Length ? 2 : 1);
            Add(text[start..end].TrimEnd(' '));
            start = end;
            while (start < text.Length && text[start] == ' ') start++;
        }
    }

    private void Add(string text)
    {
        var runs = Split(text);
        _lines.Add(new Line(runs, runs.Sum(r => r.Width)));
    }

    private float Measure(string text) => Split(text).Sum(r => r.Width);

    /// <summary>Divide il testo in tratti dello stesso carattere: i simboli che mancano in quello scelto ne usano un altro.</summary>
    private List<Run> Split(string text)
    {
        var runs = new List<Run>();
        text = text.Replace("\t", "    ");
        int start = 0;
        SKTypeface? current = null;
        void Flush(int end)
        {
            if (end <= start) return;
            string part = text[start..end];
            runs.Add(new Run(part, current, WithFont(current, f => f.MeasureText(part))));
            start = end;
        }
        for (int i = 0; i < text.Length;)
        {
            int codepoint = char.ConvertToUtf32(text, i) is var c && char.IsSurrogatePair(text, i) ? c : text[i];
            // I selettori di variante e le giunzioni seguono il simbolo che li precede
            bool joined = codepoint is 0xFE0F or 0xFE0E or 0x200D or (>= 0x1F3FB and <= 0x1F3FF);
            var face = joined ? current : _font.Skia.ContainsGlyph(codepoint) ? null : Fonts.Fallback(codepoint, _font.Style);
            if (!ReferenceEquals(face, current))
            {
                Flush(i);
                current = face;
            }
            i += codepoint > 0xFFFF ? 2 : 1;
        }
        Flush(text.Length);
        return runs;
    }

    private T WithFont<T>(SKTypeface? face, Func<SKFont, T> use)
    {
        if (face is null) return use(_font.Skia);
        using var font = Fonts.Configure(face, _font.Skia.Size, _font.Style);
        return use(font);
    }

    private void Place(RectangleF area, StringFormat? format, Action<Run, SKFont, float, float> place)
    {
        float height = _lines.Count * _font.LineHeight;
        float y = format?.LineAlignment switch
        {
            StringAlignment.Center => area.Y + (area.Height - height) / 2,
            StringAlignment.Far => area.Bottom - height,
            _ => area.Y,
        } - _font.Skia.Metrics.Ascent;
        foreach (var line in _lines)
        {
            float x = format?.Alignment switch
            {
                StringAlignment.Center => area.X + (area.Width - line.Width) / 2,
                StringAlignment.Far => area.Right - _padding - line.Width,
                _ => area.X + _padding,
            };
            foreach (var run in line.Runs)
            {
                float at = x, baseline = y;
                WithFont(run.Face, font =>
                {
                    place(run, font, at, baseline);
                    return 0;
                });
                x += run.Width;
            }
            y += _font.LineHeight;
        }
    }

    public void Draw(SKCanvas canvas, SKPaint paint, RectangleF area, StringFormat? format) =>
        Place(area, format, (run, font, x, y) => canvas.DrawText(run.Text, x, y, font, paint));

    public void AddTo(SKPath path, RectangleF area, StringFormat? format) => Place(area, format, (run, font, x, y) =>
    {
        using var glyphs = font.GetTextPath(run.Text, new SKPoint(x, y));
        if (glyphs is null) return;
        // Nei caratteri variabili i pezzi di una lettera si sovrappongono: senza unirli la regola pari-dispari li bucherebbe
        using var merged = glyphs.Simplify();
        path.AddPath(merged ?? glyphs);
    });
}
