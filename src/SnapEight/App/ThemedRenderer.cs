namespace SnapEight.App;

/// <summary>
/// Disegna barre, menu e barre di stato con i colori di <see cref="Theme.Current"/>: fondo piatto, elementi arrotondati
/// al passaggio del mouse, pulsante attivo pieno del colore d'accento. Un pulsante con <see cref="Primary"/> come Tag è l'azione principale.
/// </summary>
internal sealed class ThemedRenderer : ToolStripProfessionalRenderer
{
    /// <summary>Tag del pulsante principale di una barra (pieno, col colore d'accento).</summary>
    public static readonly object Primary = new();

    /// <summary>Tag di un pulsante da mettere in evidenza senza farne l'azione principale: bordo e testo d'accento.</summary>
    public static readonly object Outlined = new();

    public ThemedRenderer() : base(new Colors()) => RoundedEdges = false;

    private static Palette P => Theme.Current;

    private static float Radius(ToolStripItem item) => 6f * (item.Owner?.DeviceDpi ?? 96) / 96f;

    private static bool IsAccent(ToolStripItem item) =>
        item.Enabled && (ReferenceEquals(item.Tag, Primary) || item is ToolStripButton { Checked: true });

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(e.ToolStrip is ToolStripDropDown ? P.Surface : P.Bar);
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
        else e.Graphics.DrawLine(line, 0, h - 1, w, h - 1);
    }

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        Color? fill =
            IsAccent(item) ? (item.Pressed ? P.AccentPressed : P.Accent)
            : !item.Enabled ? null
            : item.Pressed ? P.Pressed
            : item.Selected ? P.Hover
            : null;
        var bounds = new RectangleF(1, 1, item.Width - 2, item.Height - 2);
        if (fill is { } color) Theme.FillRound(e.Graphics, color, bounds, Radius(item));
        if (item.Enabled && ReferenceEquals(item.Tag, Outlined))
        {
            using var path = Theme.RoundRect(new RectangleF(1.5f, 1.5f, item.Width - 3, item.Height - 3), Radius(item));
            using var pen = new Pen(P.Accent, 1.5f * (item.Owner?.DeviceDpi ?? 96) / 96f);
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(pen, path);
            e.Graphics.SmoothingMode = smoothing;
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var item = e.Item;
        if (!item.Enabled || !(item.Selected || item.Pressed)) return;
        Theme.FillRound(e.Graphics, P.Hover, new RectangleF(3, 1, item.Width - 6, item.Height - 2), Radius(item));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        // I collegamenti della barra di stato tengono il loro colore
        if (e.Item is not ToolStripLabel { IsLink: true })
        {
            e.TextColor = !e.Item.Enabled ? P.Muted : IsAccent(e.Item) ? P.AccentText
                : ReferenceEquals(e.Item.Tag, Outlined) ? P.Accent : P.Text;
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
        using var pen = new Pen(P.Line);
        int w = e.Item.Width, h = e.Item.Height;
        if (e.Vertical) e.Graphics.DrawLine(pen, w / 2, 5, w / 2, h - 6);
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

        public override Color ToolStripDropDownBackground => P.Surface;
        public override Color MenuBorder => P.Border;
        public override Color MenuItemBorder => P.Hover;
        public override Color MenuItemSelected => P.Hover;
        public override Color MenuItemSelectedGradientBegin => P.Hover;
        public override Color MenuItemSelectedGradientEnd => P.Hover;
        public override Color MenuItemPressedGradientBegin => P.Pressed;
        public override Color MenuItemPressedGradientMiddle => P.Pressed;
        public override Color MenuItemPressedGradientEnd => P.Pressed;
        public override Color ImageMarginGradientBegin => P.Surface;
        public override Color ImageMarginGradientMiddle => P.Surface;
        public override Color ImageMarginGradientEnd => P.Surface;
        public override Color SeparatorDark => P.Line;
        public override Color SeparatorLight => P.Bar;
        public override Color ButtonSelectedBorder => P.Hover;
        public override Color ButtonSelectedHighlight => P.Hover;
        public override Color ButtonSelectedHighlightBorder => P.Hover;
        public override Color ButtonSelectedGradientBegin => P.Hover;
        public override Color ButtonSelectedGradientMiddle => P.Hover;
        public override Color ButtonSelectedGradientEnd => P.Hover;
        public override Color ButtonPressedBorder => P.Pressed;
        public override Color ButtonPressedHighlight => P.Pressed;
        public override Color ButtonPressedHighlightBorder => P.Pressed;
        public override Color ButtonPressedGradientBegin => P.Pressed;
        public override Color ButtonPressedGradientMiddle => P.Pressed;
        public override Color ButtonPressedGradientEnd => P.Pressed;
        public override Color ButtonCheckedHighlight => P.Accent;
        public override Color ButtonCheckedHighlightBorder => P.Accent;
        public override Color ButtonCheckedGradientBegin => P.Accent;
        public override Color ButtonCheckedGradientMiddle => P.Accent;
        public override Color ButtonCheckedGradientEnd => P.Accent;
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
