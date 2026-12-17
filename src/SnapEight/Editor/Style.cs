using System.Globalization;

namespace SnapEight.Editor;

internal enum ToolKind { Select, Rect, Ellipse, Line, Arrow, Freehand, Text, Bubble, Step, Highlight, Obfuscate, Crop, Image, Polyline, Magnifier, Brace, Stamp, CutOut }

internal enum ArrowHeads { None, End, Start, Both }

/// <summary>Forma della freccia: punta classica, corpo che si allarga verso la punta, freccia piena larga.</summary>
internal enum ArrowShape { Classic, Tapered, Block }

internal enum ObfuscateMode { Pixelate, Blur }

internal enum TextEffect { None, Outline, Shadow, Glow }

/// <summary>Forma del fumetto; l'etichetta è un rettangolo senza coda.</summary>
internal enum BubbleShape { Rounded, Rect, Ellipse, Label }

internal enum StepShape { Circle, Square, Pin, Plain }

internal enum StepFormat { Number, Letter }

/// <summary>Le proprietà che un tipo di oggetto usa: la barra delle proprietà mostra solo queste.</summary>
[Flags]
internal enum StyleProps
{
    None = 0,
    Line = 1,
    Fill = 2,
    Thickness = 4,
    Shadow = 8,
    Font = 16,
    Arrow = 32,
    Obfuscate = 64,
    ArrowShape = 128,
    Corner = 256,
    TextEffect = 512,
    BubbleShape = 1024,
    StepShape = 2048,
    Magnify = 4096,
}

/// <summary>Le proprietà di disegno di un oggetto. Ogni oggetto ha la sua copia.</summary>
internal sealed class Style
{
    public Color Line = Color.Red;
    public Color Fill = Color.Transparent;
    public int Thickness = 2;
    public bool Shadow = true;
    public string FontName = "Segoe UI";
    public float FontSize = 11f;
    public bool Bold;
    public bool Italic;
    public StringAlignment HAlign = StringAlignment.Center;
    public StringAlignment VAlign = StringAlignment.Center;
    public ArrowHeads Arrows = ArrowHeads.End;
    public ArrowShape ArrowShape = ArrowShape.Classic;
    public ObfuscateMode Mode = ObfuscateMode.Pixelate;
    public int PixelSize = 5;
    public int BlurRadius = 6;
    public int CornerRadius;
    public TextEffect Effect = TextEffect.None;
    /// <summary>Colore del contorno o dell'alone del testo.</summary>
    public Color Accent = Color.White;
    public BubbleShape Bubble = BubbleShape.Rounded;
    public StepShape StepShape = StepShape.Circle;
    public StepFormat StepFormat = StepFormat.Number;
    /// <summary>Fattore di ingrandimento della lente.</summary>
    public int Magnify = 2;

    public Style Clone() => (Style)MemberwiseClone();

    /// <summary>Dimensione del font in pixel dell'immagine (non dipende dai DPI della bitmap).</summary>
    public float FontPixels => FontSize * 96f / 72f;

    public Font CreateFont(float scale = 1f)
    {
        var style = (Bold ? FontStyle.Bold : 0) | (Italic ? FontStyle.Italic : 0);
        return new Font(FontName, Math.Max(1f, FontPixels * scale), style, GraphicsUnit.Pixel);
    }

    /// <summary>I valori predefiniti di ogni strumento, come nella specifica.</summary>
    public static Style DefaultFor(ToolKind tool) => tool switch
    {
        ToolKind.Freehand => new Style { Thickness = 3, Shadow = false },
        ToolKind.Text => new Style { Line = Color.Red, Thickness = 0, Shadow = false, HAlign = StringAlignment.Near, VAlign = StringAlignment.Near },
        ToolKind.Bubble => new Style { Line = Color.FromArgb(0, 90, 200), Fill = Color.White, Shadow = false, Bold = true, FontSize = 20f },
        ToolKind.Step => new Style { Line = Color.White, Fill = Color.FromArgb(170, 0, 0), Shadow = false, Bold = true },
        ToolKind.Highlight => new Style { Fill = Color.Yellow, Shadow = false },
        ToolKind.Obfuscate => new Style { Shadow = false },
        ToolKind.Polyline => new Style { Thickness = 3 },
        ToolKind.Magnifier => new Style { Line = Color.FromArgb(40, 40, 40), Thickness = 3 },
        ToolKind.Brace => new Style { Thickness = 3, Shadow = false },
        _ => new Style(),
    };

    // ---- stili rapidi di fabbrica -----------------------------------------------------------

    public static readonly Color Red = Color.FromArgb(220, 20, 30), Pink = Color.FromArgb(240, 40, 110),
        Green = Color.FromArgb(120, 190, 50), Blue = Color.FromArgb(0, 160, 225), Dark = Color.FromArgb(190, 30, 30, 30);

    /// <summary>Gli strumenti che hanno un pannello di stili rapidi.</summary>
    public static bool HasPresets(ToolKind tool) => tool is not (ToolKind.Select or ToolKind.Crop or ToolKind.CutOut or ToolKind.Image or ToolKind.Stamp);

    /// <summary>Gli stili rapidi proposti la prima volta (e da "Ripristina predefiniti").</summary>
    public static List<Style> DefaultPresets(ToolKind tool)
    {
        var colors = new[] { Red, Pink, Green, Blue };
        Style Make(Action<Style> set)
        {
            var s = DefaultFor(tool);
            set(s);
            return s;
        }
        List<Style> ByColor(Action<Style, Color> set) => [.. colors.Select(c => Make(s => set(s, c)))];

        switch (tool)
        {
            case ToolKind.Rect:
            case ToolKind.Ellipse:
            {
                var list = ByColor((s, c) => { s.Line = c; s.Thickness = 3; });
                list.Add(Make(s => { s.Line = Color.Transparent; s.Fill = Dark; s.Thickness = 0; s.Shadow = false; }));
                if (tool == ToolKind.Rect) list.Add(Make(s => { s.Line = Red; s.Thickness = 3; s.CornerRadius = 10; }));
                return list;
            }
            case ToolKind.Arrow:
                return
                [
                    Make(s => { s.Line = Red; s.Thickness = 3; }),
                    Make(s => { s.Line = Pink; s.Thickness = 4; s.ArrowShape = ArrowShape.Tapered; }),
                    Make(s => { s.Line = Green; s.Thickness = 4; s.ArrowShape = ArrowShape.Tapered; }),
                    Make(s => { s.Line = Blue; s.Thickness = 3; }),
                    Make(s => { s.Line = Red; s.Thickness = 2; s.Shadow = false; }),
                    Make(s => { s.Line = Red; s.Thickness = 2; s.Arrows = ArrowHeads.Both; }),
                    Make(s => { s.Line = Color.Gray; s.Thickness = 2; s.Arrows = ArrowHeads.None; s.Shadow = false; }),
                    Make(s => { s.Line = Red; s.Thickness = 4; s.ArrowShape = ArrowShape.Block; }),
                ];
            case ToolKind.Line:
            case ToolKind.Freehand:
            case ToolKind.Brace:
                return ByColor((s, c) => { s.Line = c; s.Thickness = 3; });
            case ToolKind.Polyline:
            {
                var list = ByColor((s, c) => { s.Line = c; s.Thickness = 3; s.Arrows = c == Blue ? ArrowHeads.None : ArrowHeads.End; });
                list.Add(Make(s => { s.Line = Color.Transparent; s.Fill = Dark; s.Thickness = 0; s.Arrows = ArrowHeads.None; s.Shadow = false; }));
                return list;
            }
            case ToolKind.Text:
                return
                [
                    Make(s => { s.Line = Red; s.FontSize = 14; s.Bold = true; }),
                    Make(s => { s.Line = Pink; s.FontSize = 16; s.Bold = true; s.Effect = TextEffect.Outline; s.Accent = Color.White; }),
                    Make(s => { s.Line = Green; s.FontSize = 16; s.Bold = true; s.Effect = TextEffect.Glow; s.Accent = Color.FromArgb(40, 60, 20); }),
                    Make(s => { s.Line = Blue; s.FontSize = 16; s.Bold = true; s.Effect = TextEffect.Shadow; }),
                    Make(s => { s.Line = Color.DimGray; s.FontSize = 16; s.Italic = true; s.FontName = "Segoe Print"; }),
                    Make(s => { s.Line = Color.White; s.FontSize = 20; s.Bold = true; s.Effect = TextEffect.Outline; s.Accent = Color.Black; }),
                ];
            case ToolKind.Bubble:
                return
                [
                    Make(s => { s.Line = Color.White; s.Fill = Red; s.Thickness = 0; s.FontSize = 14; }),
                    Make(s => { s.Line = Color.FromArgb(60, 60, 60); s.Fill = Color.White; s.Thickness = 1; s.FontSize = 14; s.Bold = false; s.Shadow = true; }),
                    Make(s => { s.Line = Blue; s.Fill = Color.White; s.Thickness = 3; s.FontSize = 14; }),
                    Make(s => { s.Line = Color.White; s.Fill = Green; s.Thickness = 0; s.FontSize = 14; s.Italic = true; s.Bubble = BubbleShape.Ellipse; }),
                    Make(s => { s.Line = Color.White; s.Fill = Pink; s.Thickness = 0; s.FontSize = 14; s.Bubble = BubbleShape.Label; }),
                    Make(s => { s.Line = Color.White; s.Fill = Color.FromArgb(0, 100, 180); s.Thickness = 0; s.FontSize = 14; s.Bubble = BubbleShape.Label; s.Shadow = true; }),
                ];
            case ToolKind.Step:
                return
                [
                    Make(s => s.Fill = Red),
                    Make(s => s.Fill = Pink),
                    Make(s => { s.Fill = Green; s.StepShape = StepShape.Square; }),
                    Make(s => { s.Fill = Color.FromArgb(0, 120, 190); s.StepShape = StepShape.Pin; s.StepFormat = StepFormat.Letter; }),
                    Make(s => { s.Fill = Color.FromArgb(45, 45, 45); s.Line = Color.FromArgb(255, 140, 30); }),
                    Make(s => { s.Fill = Red; s.Line = Color.White; s.StepShape = StepShape.Plain; }),
                ];
            case ToolKind.Highlight:
                return [.. new[] { Color.Yellow, Color.FromArgb(255, 120, 170), Color.FromArgb(150, 230, 90), Color.FromArgb(120, 220, 255) }.Select(c => Make(s => s.Fill = c))];
            case ToolKind.Obfuscate:
                return
                [
                    Make(s => { s.Mode = ObfuscateMode.Pixelate; s.PixelSize = 5; }),
                    Make(s => { s.Mode = ObfuscateMode.Pixelate; s.PixelSize = 12; }),
                    Make(s => { s.Mode = ObfuscateMode.Blur; s.BlurRadius = 4; }),
                    Make(s => { s.Mode = ObfuscateMode.Blur; s.BlurRadius = 12; }),
                ];
            case ToolKind.Magnifier:
                return
                [
                    Make(s => { s.Line = Color.FromArgb(40, 40, 40); s.Magnify = 2; }),
                    Make(s => { s.Line = Pink; s.Magnify = 2; }),
                    Make(s => { s.Line = Green; s.Magnify = 3; }),
                    Make(s => { s.Line = Blue; s.Magnify = 4; }),
                ];
            default:
                return [];
        }
    }

    // ---- salvataggio nelle impostazioni (ultimi valori usati per strumento) ----------------

    public Dictionary<string, string> ToDictionary() => new()
    {
        ["Line"] = ColorToText(Line),
        ["Fill"] = ColorToText(Fill),
        ["Thickness"] = Thickness.ToString(CultureInfo.InvariantCulture),
        ["Shadow"] = Shadow.ToString(),
        ["FontName"] = FontName,
        ["FontSize"] = FontSize.ToString(CultureInfo.InvariantCulture),
        ["Bold"] = Bold.ToString(),
        ["Italic"] = Italic.ToString(),
        ["HAlign"] = HAlign.ToString(),
        ["VAlign"] = VAlign.ToString(),
        ["Arrows"] = Arrows.ToString(),
        ["ArrowShape"] = ArrowShape.ToString(),
        ["Mode"] = Mode.ToString(),
        ["PixelSize"] = PixelSize.ToString(CultureInfo.InvariantCulture),
        ["BlurRadius"] = BlurRadius.ToString(CultureInfo.InvariantCulture),
        ["CornerRadius"] = CornerRadius.ToString(CultureInfo.InvariantCulture),
        ["Effect"] = Effect.ToString(),
        ["Accent"] = ColorToText(Accent),
        ["Bubble"] = Bubble.ToString(),
        ["StepShape"] = StepShape.ToString(),
        ["StepFormat"] = StepFormat.ToString(),
        ["Magnify"] = Magnify.ToString(CultureInfo.InvariantCulture),
    };

    public static Style FromDictionary(ToolKind tool, IReadOnlyDictionary<string, string>? values)
    {
        var s = DefaultFor(tool);
        if (values is null) return s;
        if (values.TryGetValue("Line", out var v) && TextToColor(v) is { } line) s.Line = line;
        if (values.TryGetValue("Fill", out v) && TextToColor(v) is { } fill) s.Fill = fill;
        if (values.TryGetValue("Thickness", out v) && int.TryParse(v, out int thickness)) s.Thickness = Math.Clamp(thickness, 0, 100);
        if (values.TryGetValue("Shadow", out v) && bool.TryParse(v, out bool shadow)) s.Shadow = shadow;
        if (values.TryGetValue("FontName", out v) && v.Length > 0) s.FontName = v;
        if (values.TryGetValue("FontSize", out v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float size)) s.FontSize = Math.Clamp(size, 4f, 200f);
        if (values.TryGetValue("Bold", out v) && bool.TryParse(v, out bool bold)) s.Bold = bold;
        if (values.TryGetValue("Italic", out v) && bool.TryParse(v, out bool italic)) s.Italic = italic;
        if (values.TryGetValue("HAlign", out v) && Enum.TryParse(v, out StringAlignment h)) s.HAlign = h;
        if (values.TryGetValue("VAlign", out v) && Enum.TryParse(v, out StringAlignment va)) s.VAlign = va;
        if (values.TryGetValue("Arrows", out v) && Enum.TryParse(v, out ArrowHeads arrows)) s.Arrows = arrows;
        if (values.TryGetValue("ArrowShape", out v) && Enum.TryParse(v, out ArrowShape arrowShape)) s.ArrowShape = arrowShape;
        if (values.TryGetValue("Mode", out v) && Enum.TryParse(v, out ObfuscateMode mode)) s.Mode = mode;
        if (values.TryGetValue("PixelSize", out v) && int.TryParse(v, out int pixel)) s.PixelSize = Math.Clamp(pixel, 2, 100);
        if (values.TryGetValue("BlurRadius", out v) && int.TryParse(v, out int blur)) s.BlurRadius = Math.Clamp(blur, 1, 100);
        if (values.TryGetValue("CornerRadius", out v) && int.TryParse(v, out int corner)) s.CornerRadius = Math.Clamp(corner, 0, 200);
        if (values.TryGetValue("Effect", out v) && Enum.TryParse(v, out TextEffect effect)) s.Effect = effect;
        if (values.TryGetValue("Accent", out v) && TextToColor(v) is { } accent) s.Accent = accent;
        if (values.TryGetValue("Bubble", out v) && Enum.TryParse(v, out BubbleShape bubble)) s.Bubble = bubble;
        if (values.TryGetValue("StepShape", out v) && Enum.TryParse(v, out StepShape stepShape)) s.StepShape = stepShape;
        if (values.TryGetValue("StepFormat", out v) && Enum.TryParse(v, out StepFormat stepFormat)) s.StepFormat = stepFormat;
        if (values.TryGetValue("Magnify", out v) && int.TryParse(v, out int magnify)) s.Magnify = Math.Clamp(magnify, 2, 8);
        return s;
    }

    public static string ColorToText(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color? TextToColor(string text)
    {
        if (text.Length == 9 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
            return Color.FromArgb(unchecked((int)argb));
        return null;
    }
}
