using Avalonia.Media;
using Color = System.Drawing.Color;

namespace SnapEight.App;

/// <summary>
/// I colori dell'interfaccia in una delle due versioni (chiara o scura), come quelli delle app di Windows 11:
/// fondo della finestra, strato del contenuto un po' più chiaro, schede, controlli col bordo sottile e l'accento di sistema.
/// </summary>
/// <param name="Background">Fondo delle finestre.</param>
/// <param name="Bar">Fondo delle barre dei comandi (uguale alla finestra: nessuno stacco).</param>
/// <param name="Layer">Strato del contenuto: barra delle proprietà e degli strumenti dell'editor.</param>
/// <param name="Surface">Pannelli che galleggiano: storico e menu.</param>
/// <param name="Card">Schede delle impostazioni.</param>
/// <param name="Field">Fondo di pulsanti e caselle.</param>
/// <param name="Border">Bordo di pulsanti, caselle e pannelli.</param>
/// <param name="Line">Linee di separazione e bordo delle schede.</param>
internal sealed record Palette(
    bool Dark,
    Color Background, Color Bar, Color Layer, Color Surface, Color Card, Color Field, Color Border, Color Line,
    Color Text, Color Muted, Color Accent, Color AccentText, Color Canvas)
{
    private Color Ink => Dark ? Color.White : Color.Black;

    /// <summary>Il rosso di Windows 11 per ciò che chiude o annulla: la X è sempre di questo colore, in ogni tema.</summary>
    public Color Danger => Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28);

    /// <summary>Velo su un elemento sotto il mouse: semitrasparente, vale su qualunque fondo.</summary>
    public Color Hover => Color.FromArgb(Dark ? 18 : 12, Ink);
    /// <summary>Velo su un elemento premuto.</summary>
    public Color Pressed => Color.FromArgb(Dark ? 10 : 7, Ink);
    /// <summary>Fondo di una voce selezionata sulle barre: un grigio appena più chiaro (o scuro), mai l'accento.</summary>
    public Color Selected => SelectedOn(Bar);
    public Color AccentHover => Theme.Blend(Accent, Dark ? Color.Black : Color.White, 0.1f);
    public Color AccentPressed => Theme.Blend(Accent, Dark ? Color.Black : Color.White, 0.2f);

    /// <summary>Fondo di una voce selezionata sopra <paramref name="back"/>.</summary>
    public Color SelectedOn(Color back) => Theme.Blend(back, Ink, Dark ? 0.07f : 0.055f);
    /// <summary>Fondo opaco di una voce sotto il mouse sopra <paramref name="back"/>, per chi non accetta la trasparenza.</summary>
    public Color HoverOn(Color back) => Theme.Blend(back, Ink, Dark ? 0.07f : 0.05f);
}

/// <summary>
/// Tema dell'interfaccia: segue il desktop (portale delle impostazioni) oppure è forzato (<c>System | Light | Dark</c>).
/// I colori sono gli stessi della versione Windows; i controlli di Avalonia li prendono da <see cref="ThemeResources"/>.
/// </summary>
internal static class Theme
{
    /// <summary>Raggio degli angoli dei controlli e dei pannelli.</summary>
    public const float ControlRadius = 4f, PanelRadius = 8f;

    public static readonly Palette Light = new(false,
        Hex(0xF3F3F3), Hex(0xF3F3F3), Hex(0xF9F9F9), Hex(0xF9F9F9), Hex(0xFBFBFB), Hex(0xFFFFFF), Hex(0xD6D6D6), Hex(0xE5E5E5),
        Hex(0x1B1B1B), Hex(0x5F5F5F), Hex(0x005FB8), Color.White, Hex(0xE8E8E8));

    public static readonly Palette DarkPalette = new(true,
        Hex(0x202020), Hex(0x202020), Hex(0x272727), Hex(0x2C2C2C), Hex(0x2B2B2B), Hex(0x2D2D2D), Hex(0x3F3F3F), Hex(0x333333),
        Hex(0xFFFFFF), Hex(0xC5C5C5), Hex(0x60CDFF), Color.Black, Hex(0x1C1C1C));

    public static Palette Current { get; private set; } = Light;
    private static string _mode = "System";
    private static bool _watching;

    private static Color Hex(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));

    public static Color Blend(Color from, Color to, float amount) => Color.FromArgb(
        (int)Math.Round(from.R + (to.R - from.R) * amount),
        (int)Math.Round(from.G + (to.G - from.G) * amount),
        (int)Math.Round(from.B + (to.B - from.B) * amount));

    /// <summary>Scuro se forzato, oppure se la modalità è "System" e il desktop usa il tema scuro.</summary>
    public static bool IsDark(string? mode, bool systemUsesLight) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "dark" => true,
        "light" => false,
        _ => !systemUsesLight,
    };

    /// <summary>La palette chiara o scura con l'accento dato; il testo sopra l'accento è il più leggibile tra bianco e nero.</summary>
    public static Palette WithAccent(Palette palette, Color? accent)
    {
        if (accent is not { } color) return palette;
        return palette with { Accent = color, AccentText = Luminance(color) > 0.179 ? Color.Black : Color.White };
    }

    /// <summary>Luminanza relativa (WCAG): sopra 0,179 il nero si legge meglio del bianco.</summary>
    private static double Luminance(Color c)
    {
        static double Channel(int v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    /// <summary>Tema e accento chiesti al desktop all'avvio: Avalonia li riceve solo dopo che la prima finestra è già aperta.</summary>
    private static Task<(bool? Dark, Color? Accent)> _desktop = Task.FromResult<(bool?, Color?)>(default);

    /// <summary>Chiede al portale tema e accento, senza aspettare la risposta.</summary>
    public static void AskDesktop() => _desktop = Task.Run(async () =>
    {
        try
        {
            var result = await Native.Tools.RunAsync("gdbus", ["call", "--session", "--timeout", "1", "--dest", "org.freedesktop.portal.Desktop",
                "--object-path", "/org/freedesktop/portal/desktop", "--method", "org.freedesktop.portal.Settings.ReadAll", "['org.freedesktop.appearance']"]);
            return ParsePortal(result.Text);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("Tema del desktop non letto: " + ex.Message);
            return default;
        }
    });

    /// <summary>La risposta del portale: <c>color-scheme</c> (1 scuro, 2 chiaro) e <c>accent-color</c> (tre numeri da 0 a 1; fuori scala = nessuno).</summary>
    internal static (bool? Dark, Color? Accent) ParsePortal(string text)
    {
        var scheme = System.Text.RegularExpressions.Regex.Match(text, @"'color-scheme': <(?:uint32 )?(\d)>");
        bool? dark = scheme.Success ? scheme.Groups[1].Value switch { "1" => true, "2" => false, _ => null } : null;
        var accent = System.Text.RegularExpressions.Regex.Match(text, @"'accent-color': <\((-?[\d.e-]+), (-?[\d.e-]+), (-?[\d.e-]+)\)>");
        if (!accent.Success) return (dark, null);
        double[] rgb = [.. accent.Groups.Values.Skip(1).Select(g => double.TryParse(g.Value, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : -1)];
        return (dark, rgb.All(v => v is >= 0 and <= 1) ? Color.FromArgb((int)Math.Round(rgb[0] * 255), (int)Math.Round(rgb[1] * 255), (int)Math.Round(rgb[2] * 255)) : null);
    }

    /// <summary>
    /// Applica il tema delle impostazioni; da chiamare all'avvio e dopo ogni salvataggio. Le finestre prendono i colori quando
    /// si aprono (<see cref="Ui.StyleWindow"/>): quelle già aperte restano com'erano, come su Windows.
    /// </summary>
    public static void Apply(string? mode)
    {
        _mode = mode ?? "System";
        var (systemDark, accent) = _desktop.Wait(1200) ? _desktop.Result : default;
        Current = WithAccent(IsDark(_mode, systemDark != true) ? DarkPalette : Light, accent);
        if (!_watching && Avalonia.Application.Current?.PlatformSettings is { } platform)
        {
            _watching = true;
            platform.ColorValuesChanged += async (_, _) =>
            {
                AskDesktop();
                await _desktop;
                Apply(_mode);
            };
        }
        Log.Info($"Tema: {_mode} -> {(Current.Dark ? "scuro" : "chiaro")}, accento #{Current.Accent.R:X2}{Current.Accent.G:X2}{Current.Accent.B:X2}");
    }

    public static Avalonia.Media.Color ToAvalonia(this Color c) => Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B);

    public static IBrush Brush(Color c) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c.ToAvalonia());

    /// <summary>Rettangolo con gli angoli arrotondati (da liberare dopo l'uso).</summary>
    public static System.Drawing.Drawing2D.GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        float d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics g, Color color, RectangleF r, float radius)
    {
        var mode = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = RoundRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        g.SmoothingMode = mode;
    }

    /// <summary>Contorno arrotondato; <paramref name="r"/> va dato sul mezzo pixel perché la linea di 1 px resti nitida.</summary>
    public static void DrawRound(Graphics g, Color color, RectangleF r, float radius, float width = 1f)
    {
        var mode = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path = RoundRect(r, radius);
        using var pen = new System.Drawing.Pen(color, width);
        g.DrawPath(pen, path);
        g.SmoothingMode = mode;
    }

    /// <summary>La barretta d'accento che segna la voce selezionata (3 × <paramref name="length"/> px a 96 dpi), verticale a sinistra di <paramref name="area"/>.</summary>
    public static void AccentBar(Graphics g, RectangleF area, float unit, float length = 16f)
    {
        float h = Math.Min(length * unit, area.Height - 4 * unit);
        FillRound(g, Current.Accent, new RectangleF(area.X, area.Y + (area.Height - h) / 2, 3 * unit, h), 1.5f * unit);
    }
}
