using System.Runtime.CompilerServices;
using Microsoft.Win32;
using SnapEight.Native;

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
/// Tema dell'interfaccia: segue Windows oppure è forzato dalle impostazioni (<c>System | Light | Dark</c>); l'accento è quello di Windows.
/// I controlli standard diventano scuri con <see cref="Application.SetColorMode"/>; barre e menu li disegna <see cref="ThemedRenderer"/>.
/// Le finestre prendono il tema quando si aprono: quelle già aperte restano com'erano.
/// </summary>
internal static class Theme
{
    /// <summary>Raggio degli angoli dei controlli e dei pannelli, a 96 dpi.</summary>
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

    /// <summary>Scuro se forzato, oppure se la modalità è "System" e Windows usa le app scure.</summary>
    public static bool IsDark(string? mode, bool systemUsesLight) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "dark" => true,
        "light" => false,
        _ => !systemUsesLight,
    };

    private static bool SystemUsesLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// L'accento di Windows nella sfumatura che le app usano sul tema dato: la seconda più chiara sullo scuro, la prima più scura sul chiaro.
    /// <paramref name="accentPalette"/> è il valore <c>AccentPalette</c> del registro: otto colori di quattro byte (R, G, B, A),
    /// dal più chiaro al più scuro, con l'accento al quarto posto. Se manca o è corto restituisce null.
    /// </summary>
    public static Color? AccentFromPalette(byte[]? accentPalette, bool dark)
    {
        int offset = (dark ? 1 : 4) * 4;
        if (accentPalette is null || accentPalette.Length < offset + 3) return null;
        return Color.FromArgb(accentPalette[offset], accentPalette[offset + 1], accentPalette[offset + 2]);
    }

    private static Color? SystemAccent(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            return AccentFromPalette(key?.GetValue("AccentPalette") as byte[], dark);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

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

    private static Palette Resolve(string mode)
    {
        bool dark = IsDark(mode, SystemUsesLight());
        return WithAccent(dark ? DarkPalette : Light, SystemAccent(dark));
    }

    /// <summary>Applica il tema delle impostazioni; da chiamare all'avvio e dopo ogni salvataggio.</summary>
    public static void Apply(string? mode)
    {
        _mode = mode ?? "System";
        Current = Resolve(_mode);
        bool dark = Current.Dark;
        try
        {
            Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic);
        }
        catch (Exception ex)
        {
            Log.Error("Cambio della modalità colore fallito", ex);
        }
        ToolStripManager.Renderer = new ThemedRenderer();
        if (!_watching)
        {
            _watching = true;
            // Windows è passato da chiaro a scuro (o viceversa), o ha cambiato accento, mentre il programma gira
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                bool relevant = e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color;
                if (relevant && Resolve(_mode) != Current) Apply(_mode);
            };
        }
        Log.Info($"Tema: {_mode} -> {(dark ? "scuro" : "chiaro")}, accento #{Current.Accent.R:X2}{Current.Accent.G:X2}{Current.Accent.B:X2}");
    }

    /// <summary>Colori di base e barra del titolo di una finestra. <paramref name="rounded"/>: pannello senza bordo, con gli angoli di Windows 11.</summary>
    public static void StyleWindow(Form form, bool rounded = false)
    {
        var p = Current;
        form.BackColor = rounded ? p.Surface : p.Background;
        form.ForeColor = p.Text;
        void Native()
        {
            Dwm.SetDarkTitleBar(form.Handle, p.Dark);
            // La barra del titolo ha il colore della finestra: nessuno stacco con la barra dei comandi
            Dwm.SetCaptionColor(form.Handle, p.Background);
            if (rounded)
            {
                Dwm.SetRoundCorners(form.Handle);
                Dwm.SetBorderColor(form.Handle, p.Border);
            }
        }
        if (form.IsHandleCreated) Native();
        else form.HandleCreated += (_, _) => Native();
    }

    /// <summary>
    /// Pulsanti, tendine e caselle dentro <paramref name="root"/> prendono i colori del tema.
    /// <paramref name="primary"/> è il pulsante dell'azione principale: pieno, col colore d'accento.
    /// </summary>
    public static void StyleControls(Control root, Button? primary = null)
    {
        var p = Current;
        foreach (Control control in root.Controls)
        {
            switch (control)
            {
                case Button button:
                    StyleButton(button, ReferenceEquals(button, primary));
                    break;
                case ComboBox combo:
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.BackColor = p.Field;
                    combo.ForeColor = p.Text;
                    break;
                case TextBox or NumericUpDown or ListBox:
                    control.BackColor = p.Field;
                    control.ForeColor = p.Text;
                    break;
            }
            if (control.HasChildren && control is not NumericUpDown) StyleControls(control, primary);
        }
    }

    /// <summary>Stato di un pulsante disegnato da <see cref="PaintButton"/>.</summary>
    private sealed class ButtonLook
    {
        public bool Primary, Hover, Down, Keyboard;
    }

    private static readonly ConditionalWeakTable<Button, ButtonLook> Buttons = new();

    /// <summary>
    /// Pulsante come quelli di Windows 11: angoli di 4 px, fondo chiaro col bordo sottile oppure pieno d'accento (<paramref name="primary"/>).
    /// Resta un <see cref="Button"/> normale (tastiera, <c>DialogResult</c>, accessibilità): cambia solo il disegno.
    /// </summary>
    public static void StyleButton(Button button, bool primary = false)
    {
        if (Buttons.TryGetValue(button, out var known))
        {
            known.Primary |= primary;
            return;
        }
        var look = new ButtonLook { Primary = primary };
        Buttons.Add(button, look);
        var p = Current;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? p.Accent : p.Field;
        button.ForeColor = primary ? p.AccentText : p.Text;
        button.Padding = new Padding(8, 2, 8, 2);
        button.MouseEnter += (_, _) => { look.Hover = true; button.Invalidate(); };
        button.MouseLeave += (_, _) => { look.Hover = look.Down = false; button.Invalidate(); };
        button.MouseDown += (_, _) => { look.Down = true; look.Keyboard = false; button.Invalidate(); };
        button.MouseUp += (_, _) => { look.Down = false; button.Invalidate(); };
        // L'anello del fuoco compare solo arrivando con la tastiera, come in Windows 11
        button.Enter += (_, _) => look.Keyboard = Control.MouseButtons == MouseButtons.None;
        button.Paint += (_, e) => PaintButton(button, look, e.Graphics);
    }

    private static void PaintButton(Button button, ButtonLook look, Graphics g)
    {
        var p = Current;
        var behind = Behind(button);
        g.Clear(behind);
        float unit = button.DeviceDpi / 96f;
        var rect = new RectangleF(0.5f, 0.5f, button.Width - 1f, button.Height - 1f);
        Color fill, ink;
        if (!button.Enabled)
        {
            fill = Blend(behind, p.Text, 0.06f);
            ink = Blend(behind, p.Text, 0.4f);
        }
        else if (look.Primary)
        {
            fill = look.Down ? p.AccentPressed : look.Hover ? p.AccentHover : p.Accent;
            ink = p.AccentText;
        }
        else
        {
            fill = look.Down ? Blend(p.Field, behind, 0.5f) : look.Hover ? p.HoverOn(p.Field) : p.Field;
            ink = p.Text;
        }
        FillRound(g, fill, rect, ControlRadius * unit);
        if (!look.Primary || !button.Enabled) DrawRound(g, p.Border, rect, ControlRadius * unit);
        if (button.Focused && look.Keyboard)
        {
            DrawRound(g, look.Primary ? p.AccentText : p.Text, RectangleF.Inflate(rect, -2 * unit, -2 * unit), Math.Max(1f, (ControlRadius - 2) * unit));
        }
        TextRenderer.DrawText(g, button.Text, button.Font, button.ClientRectangle, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    /// <summary>Il colore che sta dietro un controllo: il primo fondo non trasparente risalendo i contenitori.</summary>
    public static Color Behind(Control control)
    {
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.BackColor.A == 255) return parent.BackColor;
        }
        return Current.Background;
    }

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
        using var pen = new Pen(color, width);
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
