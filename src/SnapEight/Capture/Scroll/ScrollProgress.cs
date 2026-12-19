using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Native;

namespace SnapEight.Capture.Scroll;

/// <summary>
/// Finestrella con l'altezza raggiunta durante la cattura a scorrimento. È esclusa dalla cattura dello schermo
/// (WDA_EXCLUDEFROMCAPTURE), quindi può stare anche sopra l'area senza finire nell'immagine. Non prende mai il fuoco.
/// </summary>
internal sealed class ScrollProgress : Form
{
    private const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, Gap = 8;
    private readonly Rectangle _region;
    private readonly Label _label;

    public ScrollProgress(Rectangle region)
    {
        _region = region;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Theme.StyleWindow(this, rounded: true);
        _label = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Theme.Current.Text,
            Font = new Font("Segoe UI", 11f),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        Controls.Add(_label);
        Report(0);
        Size = new Size(TextRenderer.MeasureText(L.T("scroll.progress", 999999), _label.Font).Width + 32, _label.Font.Height + 20);
        Location = Place(Size, region, Screen.FromRectangle(region).WorkingArea);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void Report(int height) => _label.Text = L.T("scroll.progress", height);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (User32.SetWindowDisplayAffinity(Handle, User32.WDA_EXCLUDEFROMCAPTURE)) return;

        Log.Warn("Finestra di avanzamento non esclusa dalla cattura: la sposto fuori dall'area");
        if (!Bounds.IntersectsWith(_region)) return;
        var elsewhere = Screen.AllScreens.Select(s => s.WorkingArea).FirstOrDefault(area => !area.IntersectsWith(_region));
        if (!elsewhere.IsEmpty) Location = new Point(elsewhere.Right - Width - Gap, elsewhere.Bottom - Height - Gap);
    }

    /// <summary>Sotto l'area, altrimenti sopra, altrimenti nell'angolo in basso a destra dell'area, lontano dal cursore.</summary>
    private static Point Place(Size size, Rectangle region, Rectangle monitor)
    {
        int x = Math.Clamp(region.Right - size.Width, monitor.Left, Math.Max(monitor.Left, monitor.Right - size.Width));
        if (region.Bottom + Gap + size.Height <= monitor.Bottom) return new Point(x, region.Bottom + Gap);
        if (region.Top - Gap - size.Height >= monitor.Top) return new Point(x, region.Top - Gap - size.Height);
        return new Point(region.Right - size.Width - Gap, region.Bottom - size.Height - Gap);
    }
}
