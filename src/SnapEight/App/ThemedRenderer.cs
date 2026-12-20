namespace SnapEight.App;

/// <summary>
/// Disegna barre, menu e barre di stato con i colori di <see cref="Theme.Current"/>, come le barre dei comandi di Windows 11:
/// fondo piatto, elementi con gli angoli di 4 px e un velo al passaggio del mouse, voce attiva con un fondo appena più chiaro
/// e la barretta d'accento. Il Tag di un pulsante sceglie l'aspetto (<see cref="Primary"/>, <see cref="Standard"/>),
/// quello di una barra il fondo su cui sta (<see cref="OnLayer"/>, <see cref="OnSurface"/>).
/// </summary>
internal sealed class ThemedRenderer : ToolStripProfessionalRenderer
{
    /// <summary>Tag del pulsante principale di una barra (pieno, col colore d'accento).</summary>
    public static readonly object Primary = new();

    /// <summary>Tag di un pulsante con l'aspetto dei pulsanti normali di Windows: fondo chiaro e bordo sottile.</summary>
    public static readonly object Standard = new();

    /// <summary>Tag di un'etichetta secondaria (il nome di una proprietà): testo attenuato.</summary>
    public static readonly object Muted = new();

    /// <summary>Tag di una barra che sta sullo strato del contenuto (<see cref="Palette.Layer"/>), con le linee sopra e sotto.</summary>
    public static readonly object OnLayer = new();

    /// <summary>Tag di una barra dentro un pannello che galleggia (<see cref="Palette.Surface"/>).</summary>
    public static readonly object OnSurface = new();

    public ThemedRenderer() : base(new Colors()) => RoundedEdges = false;

    private static Palette P => Theme.Current;

    private static float Unit(ToolStripItem item) => (item.Owner?.DeviceDpi ?? 96) / 96f;

    private static Color Back(ToolStrip? strip) =>
        strip is ToolStripDropDown || ReferenceEquals(strip?.Tag, OnSurface) ? P.Surface
        : ReferenceEquals(strip?.Tag, OnLayer) ? P.Layer
        : P.Bar;

    private static bool IsPrimary(ToolStripItem item) => item.Enabled && ReferenceEquals(item.Tag, Primary);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Back(e.ToolStrip));
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var strip = e.ToolStrip;
        int w = strip.Width, h = strip.Height;
        if (strip is ToolStripDropDown)
        {
            using var border = new Pen(P.Border);
            e.Graphics.DrawRectangle(border, 0, 0, w - 1, h - 1);
            return;
        }
        using var line = new Pen(P.Line);
        if (strip is StatusStrip) e.Graphics.DrawLine(line, 0, 0, w, 0);
        else if (strip.Dock == DockStyle.Left) e.Graphics.DrawLine(line, w - 1, 0, w - 1, h);
        else if (ReferenceEquals(strip.Tag, OnLayer))
        {
            e.Graphics.DrawLine(line, 0, 0, w, 0);
            e.Graphics.DrawLine(line, 0, h - 1, w, h - 1);
        }
    }

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        var g = e.Graphics;
        float unit = Unit(item), radius = Theme.ControlRadius * unit;
        var bounds = new RectangleF(0.5f, 0.5f, item.Width - 1f, item.Height - 1f);
        if (IsPrimary(item))
        {
            Theme.FillRound(g, item.Pressed ? P.AccentPressed : item.Selected ? P.AccentHover : P.Accent, bounds, radius);
            return;
        }
        bool standard = ReferenceEquals(item.Tag, Standard);
        bool active = item is ToolStripButton { Checked: true };
        if (standard) Theme.FillRound(g, P.Field, bounds, radius);
        if (active) Theme.FillRound(g, P.SelectedOn(Back(item.Owner)), bounds, radius);
        if (item.Enabled && (item.Pressed || item.Selected)) Theme.FillRound(g, item.Pressed ? P.Pressed : P.Hover, bounds, radius);
        if (standard) Theme.DrawRound(g, P.Border, bounds, radius);
        if (active)
        {
            // Barretta d'accento: a sinistra nelle barre verticali, sotto in quelle orizzontali
            if (item.Owner?.Orientation == Orientation.Vertical) Theme.AccentBar(g, bounds, unit);
            else
            {
                float length = Math.Min(16 * unit, bounds.Width - 4 * unit);
                Theme.FillRound(g, P.Accent, new RectangleF(bounds.X + (bounds.Width - length) / 2, bounds.Bottom - 3 * unit, length, 3 * unit), 1.5f * unit);
            }
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        if (!item.Enabled || !(item.Selected || item.Pressed)) return;
        Theme.FillRound(e.Graphics, P.Hover, new RectangleF(4, 1, item.Width - 8, item.Height - 2), Theme.ControlRadius * Unit(item));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        // I collegamenti della barra di stato tengono il loro colore
        if (e.Item is not ToolStripLabel { IsLink: true })
        {
            e.TextColor = !e.Item.Enabled ? Theme.Blend(Back(e.Item.Owner), P.Text, 0.4f)
                : IsPrimary(e.Item) ? P.AccentText
                : e.Item is ToolStripStatusLabel || ReferenceEquals(e.Item.Tag, Muted) ? P.Muted
                : P.Text;
        }
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item is { Enabled: false } ? P.Muted : P.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(P.Border);
        int w = e.Item.Width, h = e.Item.Height;
        // Nelle barre il separatore è una lineetta di 20 px al centro
        int inset = Math.Max(5, (h - (int)(20 * Unit(e.Item))) / 2);
        if (e.Vertical) e.Graphics.DrawLine(pen, w / 2, inset, w / 2, h - inset - 1);
        else e.Graphics.DrawLine(pen, 8, h / 2, w - 9, h / 2);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // Nessuna fascia laterale nei menu
    }

    /// <summary>I colori che il renderer di base usa per ciò che non si ridisegna qui (pulsanti a tendina, segni di spunta, overflow).</summary>
    private sealed class Colors : ProfessionalColorTable
    {
        public Colors() => UseSystemColors = false;

        private static Color Hover => P.HoverOn(P.Layer);
        private static Color Pressed => P.SelectedOn(P.Layer);

        public override Color ToolStripDropDownBackground => P.Surface;
        public override Color MenuBorder => P.Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color MenuItemPressedGradientBegin => Pressed;
        public override Color MenuItemPressedGradientMiddle => Pressed;
        public override Color MenuItemPressedGradientEnd => Pressed;
        public override Color ImageMarginGradientBegin => P.Surface;
        public override Color ImageMarginGradientMiddle => P.Surface;
        public override Color ImageMarginGradientEnd => P.Surface;
        public override Color SeparatorDark => P.Line;
        public override Color SeparatorLight => P.Bar;
        public override Color ButtonSelectedBorder => Hover;
        public override Color ButtonSelectedHighlight => Hover;
        public override Color ButtonSelectedHighlightBorder => Hover;
        public override Color ButtonSelectedGradientBegin => Hover;
        public override Color ButtonSelectedGradientMiddle => Hover;
        public override Color ButtonSelectedGradientEnd => Hover;
        public override Color ButtonPressedBorder => Pressed;
        public override Color ButtonPressedHighlight => Pressed;
        public override Color ButtonPressedHighlightBorder => Pressed;
        public override Color ButtonPressedGradientBegin => Pressed;
        public override Color ButtonPressedGradientMiddle => Pressed;
        public override Color ButtonPressedGradientEnd => Pressed;
        public override Color ButtonCheckedHighlight => Pressed;
        public override Color ButtonCheckedHighlightBorder => Pressed;
        public override Color ButtonCheckedGradientBegin => Pressed;
        public override Color ButtonCheckedGradientMiddle => Pressed;
        public override Color ButtonCheckedGradientEnd => Pressed;
        public override Color CheckBackground => P.Selected;
        public override Color CheckSelectedBackground => P.Selected;
        public override Color CheckPressedBackground => P.Selected;
        public override Color ToolStripBorder => P.Line;
        public override Color ToolStripGradientBegin => P.Bar;
        public override Color ToolStripGradientMiddle => P.Bar;
        public override Color ToolStripGradientEnd => P.Bar;
        public override Color ToolStripContentPanelGradientBegin => P.Background;
        public override Color ToolStripContentPanelGradientEnd => P.Background;
        public override Color ToolStripPanelGradientBegin => P.Bar;
        public override Color ToolStripPanelGradientEnd => P.Bar;
        public override Color StatusStripGradientBegin => P.Bar;
        public override Color StatusStripGradientEnd => P.Bar;
        public override Color OverflowButtonGradientBegin => P.Bar;
        public override Color OverflowButtonGradientMiddle => P.Bar;
        public override Color OverflowButtonGradientEnd => P.Bar;
        public override Color GripDark => P.Line;
        public override Color GripLight => P.Bar;
    }
}
