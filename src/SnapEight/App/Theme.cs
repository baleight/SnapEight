using Microsoft.Win32;
using SnapEight.Native;

namespace SnapEight.App;

/// <summary>I colori dell'interfaccia in una delle due versioni (chiara o scura) dello stile "scuro professionale".</summary>
internal sealed record Palette(
    bool Dark,
    Color Background, Color Bar, Color Surface, Color Field, Color Border, Color Line,
    Color Text, Color Muted, Color Accent, Color AccentText, Color Canvas)
{
    /// <summary>Fondo di un elemento sotto il mouse.</summary>
    public Color Hover { get; } = Theme.Blend(Bar, Dark ? Color.White : Color.Black, Dark ? 0.08f : 0.07f);
    /// <summary>Fondo di un elemento premuto.</summary>
    public Color Pressed { get; } = Theme.Blend(Bar, Dark ? Color.White : Color.Black, Dark ? 0.14f : 0.13f);
    /// <summary>Fondo di una riga o voce selezionata: l'accento molto attenuato.</summary>
    public Color Selected { get; } = Theme.Blend(Background, Accent, Dark ? 0.18f : 0.13f);
    public Color AccentPressed { get; } = Theme.Blend(Accent, Color.Black, 0.15f);
}

/// <summary>
/// Tema dell'interfaccia: segue Windows oppure è forzato dalle impostazioni (<c>System | Light | Dark</c>).
/// I controlli standard diventano scuri con <see cref="Application.SetColorMode"/>; barre e menu li disegna <see cref="ThemedRenderer"/>.
/// Le finestre prendono il tema quando si aprono: quelle già aperte restano com'erano.
/// </summary>
internal static class Theme
{
    public static readonly Palette Light = new(false,
        Hex(0xE7E7EA), Hex(0xECECEF), Hex(0xF2F2F4), Hex(0xFAFAFA), Hex(0xC8C8CE), Hex(0xD4D4D9),
        Hex(0x18181B), Hex(0x5C5C66), Hex(0xD93644), Color.White, Hex(0xCFD0D5));

    public static readonly Palette DarkPalette = new(true,
        Hex(0x1C1C1F), Hex(0x232326), Hex(0x26262A), Hex(0x2E2E33), Hex(0x34343A), Hex(0x2F2F35),
        Hex(0xECECF0), Hex(0x9A9AA4), Hex(0xFF5A64), Color.White, Hex(0x141416));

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

    /// <summary>Applica il tema delle impostazioni; da chiamare all'avvio e dopo ogni salvataggio.</summary>
    public static void Apply(string? mode)
    {
        _mode = mode ?? "System";
        bool dark = IsDark(_mode, SystemUsesLight());
        Current = dark ? DarkPalette : Light;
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
            // Windows è passato da chiaro a scuro (o viceversa) mentre il programma gira
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category == UserPreferenceCategory.General && IsDark(_mode, SystemUsesLight()) != Current.Dark) Apply(_mode);
            };
        }
        Log.Info($"Tema: {_mode} -> {(dark ? "scuro" : "chiaro")}");
    }

    /// <summary>Colori di base e barra del titolo di una finestra.</summary>
    public static void StyleWindow(Form form, bool rounded = false)
    {
        var p = Current;
        form.BackColor = p.Background;
        form.ForeColor = p.Text;
        void Native()
        {
            Dwm.SetDarkTitleBar(form.Handle, p.Dark);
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
    /// Pulsanti, tendine e caselle dentro <paramref name="root"/> prendono i colori del tema (piatti, col bordo sottile).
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
                    bool main = ReferenceEquals(button, primary);
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderSize = main ? 0 : 1;
                    button.FlatAppearance.BorderColor = p.Border;
                    button.FlatAppearance.MouseOverBackColor = main ? Blend(p.Accent, Color.White, 0.1f) : p.Hover;
                    button.FlatAppearance.MouseDownBackColor = main ? p.AccentPressed : p.Pressed;
                    button.BackColor = main ? p.Accent : p.Field;
                    button.ForeColor = main ? p.AccentText : p.Text;
                    button.UseVisualStyleBackColor = false;
                    button.Padding = new Padding(8, 2, 8, 2);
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
}
