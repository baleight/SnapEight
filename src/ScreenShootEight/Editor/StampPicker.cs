using System.Diagnostics;
using System.Drawing.Text;
using ScreenShootEight.Localization;
using ScreenShootEight.Output;

namespace ScreenShootEight.Editor;

/// <summary>
/// Il selettore dei timbri: dimensione in alto, poi le sezioni (recenti, classici, frecce, mouse, testo, reazioni, simboli, i miei timbri).
/// </summary>
internal sealed class StampPicker : Panel
{
    public StampPicker(int dpi, IReadOnlyList<StampRef> recent, string folder, int scalePercent,
        Action<StampRef> pick, Action<int> scaleChanged, Action browse)
    {
        int width = 470 * dpi / 96;
        BackColor = SystemColors.Window;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;

        var top = new Panel { Dock = DockStyle.Top, Height = 34 * dpi / 96, Padding = new Padding(8 * dpi / 96, 4 * dpi / 96, 8 * dpi / 96, 0) };
        var label = new Label { Text = L.T("stamp.size"), AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(0, 6 * dpi / 96, 0, 0) };
        var value = new Label { Text = scalePercent + "%", AutoSize = false, Width = 48 * dpi / 96, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight };
        var slider = new TrackBar
        {
            Minimum = 50, Maximum = 300, SmallChange = 10, LargeChange = 25, TickFrequency = 25, TickStyle = TickStyle.None,
            Value = Math.Clamp(scalePercent, 50, 300), Dock = DockStyle.Fill, AutoSize = false, Height = 28 * dpi / 96,
        };
        slider.ValueChanged += (_, _) =>
        {
            value.Text = slider.Value + "%";
            scaleChanged(slider.Value);
        };
        top.Controls.Add(slider);
        top.Controls.Add(value);
        top.Controls.Add(label);

        var grid = new StampGrid(width - SystemInformation.VerticalScrollBarWidth, dpi, recent, folder, pick, browse);
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroller.Controls.Add(grid);
        grid.MouseEnter += (_, _) => scroller.Focus();

        Controls.Add(scroller);
        Controls.Add(top);
        Size = new Size(width, top.Height + Math.Min(grid.Height, 470 * dpi / 96) + 4);
    }
}

/// <summary>La griglia dei timbri, disegnata a mano: una sola finestra per centinaia di caselle.</summary>
internal sealed class StampGrid : Control
{
    private sealed record Cell(Rectangle Bounds, StampRef? Stamp, Action? Command, string? Text);

    private readonly List<(string Title, Rectangle Bounds)> _headers = [];
    private readonly List<Cell> _cells = [];
    private readonly Action<StampRef> _pick;
    private readonly int _cell, _gap, _pad, _header;
    private int _hover = -1;

    public StampGrid(int width, int dpi, IReadOnlyList<StampRef> recent, string folder, Action<StampRef> pick, Action browse)
    {
        _pick = pick;
        _cell = 40 * dpi / 96;
        _gap = 4 * dpi / 96;
        _pad = 8 * dpi / 96;
        _header = 24 * dpi / 96;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = SystemColors.Window;

        static IEnumerable<StampRef> Vector(IEnumerable<string> ids) => ids.Select(id => new StampRef(StampKind.Vector, id));
        static IEnumerable<StampRef> Emoji(IEnumerable<string> ids) => ids.Select(id => new StampRef(StampKind.Emoji, id));

        int y = _pad;
        void Section(string title, IEnumerable<StampRef> stamps, params (string Text, Action Command)[] commands)
        {
            _headers.Add((title, new Rectangle(_pad, y, width - _pad * 2, _header)));
            y += _header;
            int x = _pad;
            void Place(int span, StampRef? stamp, Action? command, string? text)
            {
                int w = span * _cell + (span - 1) * _gap;
                if (x + w > width - _pad && x > _pad)
                {
                    x = _pad;
                    y += _cell + _gap;
                }
                _cells.Add(new Cell(new Rectangle(x, y, w, _cell), stamp, command, text));
                x += w + _gap;
            }
            foreach (var stamp in stamps) Place(Stamps.IsWide(stamp) ? 3 : 1, stamp, null, null);
            foreach (var (text, command) in commands) Place(3, null, command, text);
            if (x > _pad) y += _cell + _gap;
            y += _gap;
        }

        if (recent.Count > 0) Section(L.T("stamp.recent"), recent);
        Section(L.T("stamp.classic"), Vector(Stamps.Classic));
        Section(L.T("stamp.arrows"), Vector(Stamps.Arrows));
        Section(L.T("stamp.mouse"), Vector(Stamps.Mouse));
        Section(L.T("stamp.text"), Vector(Stamps.Texts));
        Section(L.T("stamp.positive"), Emoji(Stamps.Positive));
        Section(L.T("stamp.negative"), Emoji(Stamps.Negative));
        Section(L.T("stamp.symbols"), Emoji(Stamps.Symbols));
        Section(L.T("stamp.mine"), MyStamps(folder),
            (L.T("stamp.browse"), browse),
            (L.T("stamp.openFolder"), () => Process.Start(new ProcessStartInfo(EnsureFolder(folder)) { UseShellExecute = true })));

        Size = new Size(width, y + _pad);
    }

    /// <summary>Le immagini della cartella dei timbri personali (al massimo 200).</summary>
    private static IEnumerable<StampRef> MyStamps(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder).Where(ImageWriter.IsImageFile).Order(StringComparer.OrdinalIgnoreCase).Take(200)
                .Select(path => new StampRef(StampKind.File, path)).ToList();
        }
        catch (Exception ex)
        {
            App.Log.Error("Cartella dei timbri non leggibile: " + folder, ex);
            return [];
        }
    }

    public static string EnsureFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        return folder;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var title = new Font(Font, FontStyle.Bold);
        using var line = new Pen(SystemColors.ControlLight);
        using var text = new SolidBrush(SystemColors.ControlText);
        using var left = new StringFormat { LineAlignment = StringAlignment.Center };
        foreach (var (caption, bounds) in _headers)
        {
            if (!bounds.IntersectsWith(e.ClipRectangle)) continue;
            g.DrawString(caption, title, text, bounds, left);
            float captionWidth = g.MeasureString(caption, title).Width + 6;
            g.DrawLine(line, bounds.X + captionWidth, bounds.Y + bounds.Height / 2, bounds.Right, bounds.Y + bounds.Height / 2);
        }

        using var hover = new SolidBrush(Color.FromArgb(60, SystemColors.Highlight));
        using var hoverBorder = new Pen(SystemColors.Highlight);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var link = new SolidBrush(SystemColors.HotTrack);
        int inset = Math.Max(2, _cell / 10);
        for (int i = 0; i < _cells.Count; i++)
        {
            var cell = _cells[i];
            if (!cell.Bounds.IntersectsWith(e.ClipRectangle)) continue;
            if (i == _hover)
            {
                g.FillRectangle(hover, cell.Bounds);
                g.DrawRectangle(hoverBorder, cell.Bounds.X, cell.Bounds.Y, cell.Bounds.Width - 1, cell.Bounds.Height - 1);
            }
            if (cell.Stamp is { } stamp)
            {
                var area = RectangleF.Inflate(cell.Bounds, -inset, -inset);
                if (Stamps.IsWide(stamp) || stamp.Kind == StampKind.File)
                {
                    // Proporzioni vere, centrato nella casella
                    float ratio = Stamps.AspectRatio(stamp);
                    float w = Math.Min(area.Width, area.Height * ratio), h = w / ratio;
                    area = new RectangleF(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
                }
                Stamps.Draw(g, stamp, area, Color.FromArgb(215, 30, 30));
            }
            else if (cell.Text is { } caption)
            {
                using var border = new Pen(SystemColors.ControlDark);
                g.DrawRectangle(border, cell.Bounds.X, cell.Bounds.Y, cell.Bounds.Width - 1, cell.Bounds.Height - 1);
                g.DrawString(caption, Font, link, cell.Bounds, center);
            }
        }
    }

    private int CellAt(Point p) => _cells.FindIndex(cell => cell.Bounds.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hover = CellAt(e.Location);
        if (hover == _hover) return;
        if (_hover >= 0) Invalidate(_cells[_hover].Bounds);
        _hover = hover;
        if (_hover >= 0)
        {
            Invalidate(_cells[_hover].Bounds);
            var cell = _cells[_hover];
            Cursor = Cursors.Hand;
            if (cell.Stamp is { Kind: StampKind.File } file) ShowTip(Path.GetFileName(file.Id));
            else if (cell.Stamp is { Kind: StampKind.Vector } vector && !Stamps.IsWide(vector) && L.T("stamp." + vector.Id) is var name && name != "stamp." + vector.Id) ShowTip(name);
            else ShowTip(null);
        }
        else
        {
            Cursor = Cursors.Default;
            ShowTip(null);
        }
    }

    private ToolTip? _tip;

    private void ShowTip(string? text)
    {
        _tip ??= new ToolTip { InitialDelay = 400 };
        _tip.SetToolTip(this, text);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hover >= 0) Invalidate(_cells[_hover].Bounds);
        _hover = -1;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || CellAt(e.Location) is not (>= 0 and var index)) return;
        var cell = _cells[index];
        if (cell.Stamp is { } stamp) _pick(stamp);
        else cell.Command?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip?.Dispose();
        base.Dispose(disposing);
    }
}
