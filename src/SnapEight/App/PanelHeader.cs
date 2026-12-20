using SnapEight.Localization;

namespace SnapEight.App;

/// <summary>
/// Intestazione comune dei pannelli (storico, impostazioni): titolo in grassetto a sinistra e azioni a destra, su una riga sola.
/// Le azioni si aggiungono dall'esterno verso l'interno: la prima aggiunta è quella più a destra.
/// I colori li dà <see cref="ThemedRenderer"/>: le icone sono piatte, un pulsante con testo può essere principale (pieno d'accento)
/// o normale (fondo chiaro e bordo sottile). Sta dentro il pannello dello storico, quindi sul fondo <see cref="Palette.Surface"/>.
/// </summary>
internal sealed class PanelHeader : ToolStrip
{
    public ToolStripLabel Title { get; }

    public PanelHeader(string title, Font font, int dpi)
    {
        GripStyle = ToolStripGripStyle.Hidden;
        Dock = DockStyle.Top;
        AutoSize = false;
        Height = 52 * dpi / 96;
        Tag = ThemedRenderer.OnSurface;
        int gap = 6 * dpi / 96;
        Padding = new Padding(gap + 4 * dpi / 96, 0, gap, 0);
        int icon = 20 * dpi / 96;
        ImageScalingSize = new Size(icon, icon);
        Font = font;
        Title = new ToolStripLabel(title) { Font = new Font(font.FontFamily, font.SizeInPoints + 3f, FontStyle.Bold), Margin = new Padding(gap, 0, 0, 0) };
        Items.Add(Title);
    }

    /// <summary>Pulsante con la sola icona; nome e scorciatoia sono nel suggerimento.</summary>
    public ToolStripButton AddIcon(string key, Image icon, Action action, string shortcut = "")
    {
        var button = Add(key, icon, action, shortcut);
        button.DisplayStyle = ToolStripItemDisplayStyle.Image;
        // Quadrato di 36 px attorno all'icona di 20
        button.AutoSize = false;
        button.Size = new Size(36 * DeviceDpi / 96, 36 * DeviceDpi / 96);
        button.Margin = new Padding(1, (Height - button.Height) / 2, 1, (Height - button.Height) / 2);
        return button;
    }

    /// <param name="style"><see cref="ThemedRenderer.Primary"/>, <see cref="ThemedRenderer.Standard"/> o null (pulsante semplice).</param>
    public ToolStripButton AddText(string key, Action action, object? style = null, string shortcut = "", Image? icon = null)
    {
        var button = Add(key, icon, action, shortcut);
        button.DisplayStyle = icon is null ? ToolStripItemDisplayStyle.Text : ToolStripItemDisplayStyle.ImageAndText;
        button.TextImageRelation = TextImageRelation.ImageBeforeText;
        button.Tag = style;
        button.Padding = new Padding(10 * DeviceDpi / 96, 3 * DeviceDpi / 96, 10 * DeviceDpi / 96, 3 * DeviceDpi / 96);
        // Più basso della riga: il fondo pieno o il bordo non toccano i margini dell'intestazione
        button.Margin = new Padding(3 * DeviceDpi / 96, 10 * DeviceDpi / 96, 3 * DeviceDpi / 96, 10 * DeviceDpi / 96);
        return button;
    }

    private ToolStripButton Add(string key, Image? icon, Action action, string shortcut)
    {
        string text = L.T(key);
        var button = new ToolStripButton(text, icon)
        {
            Alignment = ToolStripItemAlignment.Right,
            ToolTipText = shortcut.Length > 0 ? $"{text} ({shortcut})" : text,
            AutoToolTip = false,
            Name = key,
        };
        button.Click += (_, _) => action();
        Items.Add(button);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (ToolStripItem item in Items) item.Image?.Dispose();
            Title.Font.Dispose();
        }
        base.Dispose(disposing);
    }
}
