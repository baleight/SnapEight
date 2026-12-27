using Avalonia.Controls;
using SnapEight.App;
using SnapEight.Compat;
using System.Drawing.Text;
using SnapEight.Localization;
using SnapEight.Output;

namespace SnapEight.Editor;

/// <summary>
/// Il selettore dei timbri: dimensione in alto, poi le sezioni (recenti, classici, frecce, mouse, testo, reazioni, simboli, i miei timbri).
/// </summary>
internal sealed class StampPicker : DockPanel
{
    private const int GridWidth = 456;

    public StampPicker(double scaling, IReadOnlyList<StampRef> recent, string folder, int scalePercent,
        Action<StampRef> pick, Action<int> scaleChanged, Action browse)
    {
        Width = GridWidth + 14;
        MaxHeight = 510;
        var value = new TextBlock { Text = scalePercent + "%", Width = 44, TextAlignment = Avalonia.Media.TextAlignment.Right, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var slider = new Slider { Minimum = 50, Maximum = 300, SmallChange = 10, LargeChange = 25, TickFrequency = 5, IsSnapToTickEnabled = true, Value = Math.Clamp(scalePercent, 50, 300) };
        slider.ValueChanged += (_, _) =>
        {
            value.Text = (int)slider.Value + "%";
            scaleChanged((int)slider.Value);
        };
        var label = new TextBlock { Text = L.T("stamp.size"), Margin = new(0, 0, 12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var top = new DockPanel { Margin = new(8, 0, 8, 0), Height = 40 };
        SetDock(label, Dock.Left);
        SetDock(value, Dock.Right);
        top.Children.AddRange([label, value, slider]);
        SetDock(top, Dock.Top);
        Children.Add(top);
        int dpi = (int)Math.Round(96 * scaling);
        Children.Add(new ScrollViewer { Content = new StampGrid(GridWidth * dpi / 96, dpi, recent, folder, pick, browse) });
    }
}

/// <summary>La griglia dei timbri, disegnata a mano: una sola finestra per centinaia di caselle.</summary>
internal sealed class StampGrid : CanvasControl
{
    private sealed record Cell(Rectangle Bounds, StampRef? Stamp, Action? Command, string? Text);

    private readonly List<(string Title, Rectangle Bounds)> _headers = [];
    private readonly List<Cell> _cells = [];
    private readonly Action<StampRef> _pick;
    private readonly int _cell, _gap, _pad, _header;
    private readonly Font _font;
    private int _hover = -1;

    public StampGrid(int width, int dpi, IReadOnlyList<StampRef> recent, string folder, Action<StampRef> pick, Action browse)
    {
        _pick = pick;
        _cell = 40 * dpi / 96;
        _gap = 4 * dpi / 96;
        _pad = 8 * dpi / 96;
        _header = 24 * dpi / 96;
        _font = new Font("Segoe UI", 12.5f * dpi / 96);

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
            (L.T("stamp.openFolder"), () => Destinations.OpenFolder(EnsureFolder(folder))));

        PixelSize = new Size(width, y + _pad);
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
            Log.Error("Cartella dei timbri non leggibile: " + folder, ex);
            return [];
        }
    }

    public static string EnsureFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        return folder;
    }

    protected override void OnPaint(Graphics g)
    {
        g.Clear(AppTheme.Current.Surface);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var title = new Font(_font, FontStyle.Bold);
        using var line = new Pen(AppTheme.Current.Line);
        using var text = new SolidBrush(AppTheme.Current.Text);
        using var left = new StringFormat { LineAlignment = StringAlignment.Center };
        foreach (var (caption, bounds) in _headers)
        {
            g.DrawString(caption, title, text, bounds, left);
            float captionWidth = g.MeasureString(caption, title).Width + 6;
            g.DrawLine(line, bounds.X + captionWidth, bounds.Y + bounds.Height / 2, bounds.Right, bounds.Y + bounds.Height / 2);
        }

        using var hover = new SolidBrush(Color.FromArgb(60, AppTheme.Current.Accent));
        using var hoverBorder = new Pen(AppTheme.Current.Accent);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var link = new SolidBrush(AppTheme.Current.Accent);
        int inset = Math.Max(2, _cell / 10);
        for (int i = 0; i < _cells.Count; i++)
        {
            var cell = _cells[i];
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
                using var border = new Pen(AppTheme.Current.Border);
                g.DrawRectangle(border, cell.Bounds.X, cell.Bounds.Y, cell.Bounds.Width - 1, cell.Bounds.Height - 1);
                g.DrawString(caption, _font, link, cell.Bounds, center);
            }
        }
    }

    private int CellAt(Point p) => _cells.FindIndex(cell => cell.Bounds.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hover = CellAt(e.Location);
        if (hover == _hover) return;
        _hover = hover;
        Invalidate();
        if (_hover >= 0)
        {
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

    private void ShowTip(string? text) => ToolTip.SetTip(this, text);

    protected override void OnMouseLeave()
    {
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || CellAt(e.Location) is not (>= 0 and var index)) return;
        var cell = _cells[index];
        if (cell.Stamp is { } stamp) _pick(stamp);
        else cell.Command?.Invoke();
    }
}
