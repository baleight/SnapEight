using SnapEight.Localization;

namespace SnapEight.App;

/// <summary>
/// Intestazione comune dei pannelli (storico, impostazioni): titolo in grassetto a sinistra e azioni a destra, su una riga sola.
/// Le azioni si aggiungono dall'esterno verso l'interno: la prima aggiunta è quella più a destra.
/// I colori li dà <see cref="ThemedRenderer"/>: le icone sono piatte, un pulsante con testo può essere principale (pieno d'accento)
/// o in evidenza (bordo d'accento).
/// </summary>
internal sealed class PanelHeader : ToolStrip
{
    public ToolStripLabel Title { get; }

    public PanelHeader(string title, Font font, int dpi)
    {
        GripStyle = ToolStripGripStyle.Hidden;
        Dock = DockStyle.Top;
        AutoSize = false;
        Height = 44 * dpi / 96;
        int gap = 6 * dpi / 96;
        Padding = new Padding(gap, 0, gap, 0);
        int icon = 20 * dpi / 96;
        ImageScalingSize = new Size(icon, icon);
        Font = font;
        Title = new ToolStripLabel(title) { Font = new Font(font.FontFamily, font.SizeInPoints + 1.5f, FontStyle.Bold), Margin = new Padding(gap, 0, 0, 0) };
        Items.Add(Title);
    }

    /// <summary>Pulsante con la sola icona; nome e scorciatoia sono nel suggerimento.</summary>
    public ToolStripButton AddIcon(string key, Image icon, Action action, string shortcut = "")
    {
        var button = Add(key, icon, action, shortcut);
        button.DisplayStyle = ToolStripItemDisplayStyle.Image;
        button.Padding = new Padding(4 * DeviceDpi / 96);
        return button;
    }

    /// <param name="style"><see cref="ThemedRenderer.Primary"/>, <see cref="ThemedRenderer.Outlined"/> o null (pulsante semplice).</param>
    public ToolStripButton AddText(string key, Action action, object? style = null, string shortcut = "", Image? icon = null)
    {
        var button = Add(key, icon, action, shortcut);
        button.DisplayStyle = icon is null ? ToolStripItemDisplayStyle.Text : ToolStripItemDisplayStyle.ImageAndText;
        button.TextImageRelation = TextImageRelation.ImageBeforeText;
        button.Tag = style;
        button.Padding = new Padding(10 * DeviceDpi / 96, 3 * DeviceDpi / 96, 10 * DeviceDpi / 96, 3 * DeviceDpi / 96);
        // Più basso della riga: il fondo pieno o il bordo non toccano i margini dell'intestazione
        button.Margin = new Padding(3 * DeviceDpi / 96, 7 * DeviceDpi / 96, 3 * DeviceDpi / 96, 7 * DeviceDpi / 96);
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
