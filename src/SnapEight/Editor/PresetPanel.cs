using SnapEight.App;
﻿using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SnapEight.Localization;

namespace SnapEight.Editor;

/// <summary>Una finestra a comparsa che si chiude da sola quando si fa clic altrove.</summary>
internal static class Popup
{
    public static ToolStripDropDown Show(Control owner, Control content, Point screen)
    {
        var host = new ToolStripControlHost(content) { AutoSize = false, Size = content.Size, Margin = Padding.Empty, Padding = Padding.Empty };
        var drop = new ToolStripDropDown { Padding = Padding.Empty, AutoClose = true, DropShadowEnabled = true };
        drop.Items.Add(host);
        content.SizeChanged += (_, _) => host.Size = content.Size;
        drop.Closed += (_, _) => owner.BeginInvoke(drop.Dispose);
        drop.Show(screen);
        content.Focus();
        return drop;
    }
}

/// <summary>Le anteprime degli stili: ogni oggetto campione si disegna con il suo codice, quindi l'anteprima è fedele.</summary>
internal static class Previews
{
    public static Bitmap Preset(ToolKind tool, Style style, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        using var background = SampleBackground(width, height);
        if (tool is ToolKind.Highlight or ToolKind.Obfuscate or ToolKind.Magnifier) g.DrawImage(background, 0, 0);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Sample(tool, style, width, height) is { } item) item.Draw(g, new DrawContext(background, 0, 1));
        return bitmap;
    }

    /// <summary>Uno sfondo con righe di "testo" grigio, per evidenziatore, offuscamento e lente.</summary>
    private static Bitmap SampleBackground(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        float line = Math.Max(4f, height / 6f);
        int[] words = [14, 22, 9, 17, 25, 12, 19, 8, 15, 21];
        int w = 0;
        for (float y = line * 0.6f; y < height - 2; y += line)
        {
            for (float x = 4; x < width - 4; w++)
            {
                float length = words[w % words.Length] * width / 140f;
                g.FillRectangle(Brushes.DimGray, x, y, Math.Min(length, width - 4 - x), line * 0.45f);
                x += length + width / 40f;
            }
        }
        return bitmap;
    }

    /// <summary>L'oggetto campione dello strumento, sistemato nell'area dell'anteprima.</summary>
    private static Drawable? Sample(ToolKind tool, Style style, float w, float h)
    {
        var s = style.Clone();
        var box = new RectangleF(w * 0.18f, h * 0.2f, w * 0.64f, h * 0.6f);
        // I testi grandi si rimpiccioliscono per stare nella casella
        void FitFont(float maxPixels)
        {
            if (s.FontPixels > maxPixels) s.FontSize = maxPixels * 72f / 96f;
        }
        switch (tool)
        {
            case ToolKind.Rect: return new RectDrawable { Style = s, Bounds = box };
            case ToolKind.Ellipse: return new EllipseDrawable { Style = s, Bounds = box };
            case ToolKind.Highlight: return new HighlightDrawable { Style = s, Bounds = box };
            case ToolKind.Obfuscate: return new ObfuscateDrawable { Style = s, Bounds = box };
            case ToolKind.Line:
            case ToolKind.Arrow:
            {
                var line = new LineDrawable(tool == ToolKind.Arrow) { Style = s };
                line.SetPoints(new PointF(w * 0.12f, h * 0.64f), new PointF(w * 0.86f, h * 0.36f));
                return line;
            }
            case ToolKind.Polyline:
            {
                var polyline = new PolylineDrawable { Style = s };
                polyline.Points = s.Fill.A > 0
                    ? [new(w * 0.22f, h * 0.8f), new(w * 0.8f, h * 0.8f), new(w * 0.68f, h * 0.18f)]
                    : [new(w * 0.12f, h * 0.7f), new(w * 0.38f, h * 0.3f), new(w * 0.6f, h * 0.68f), new(w * 0.86f, h * 0.3f)];
                polyline.UpdateBounds();
                return polyline;
            }
            case ToolKind.Freehand:
            {
                var freehand = new FreehandDrawable { Style = s };
                for (float x = 0.12f; x <= 0.88f; x += 0.04f) freehand.Add(new PointF(w * x, h * (0.5f + 0.22f * MathF.Sin(x * 11f))));
                return freehand;
            }
            case ToolKind.Text:
                s.HAlign = s.VAlign = StringAlignment.Center;
                FitFont(h * 0.5f);
                return new TextDrawable { Style = s, Text = "AaBb", Bounds = new RectangleF(w * 0.08f, h * 0.1f, w * 0.84f, h * 0.8f) };
            case ToolKind.Bubble:
            {
                var body = new RectangleF(w * 0.22f, h * 0.1f, w * 0.56f, h * 0.56f);
                FitFont(body.Height * 0.5f);
                return new BubbleDrawable { Style = s, Text = "AaBb", Bounds = body, Tail = new PointF(w * 0.32f, h * 0.92f) };
            }
            case ToolKind.Step:
            {
                float size = h * 0.62f;
                var step = new StepDrawable { Style = s, Bounds = new RectangleF((w - size) / 2, (h - size) / 2, size, size) };
                if (s.StepShape == StepShape.Pin) step.Bounds = new RectangleF((w - size) / 2, h * 0.08f, size, h * 0.84f);
                return step;
            }
            case ToolKind.Magnifier:
            {
                float lens = h * 0.82f;
                var magnifier = new MagnifierDrawable { Style = s, Target = new PointF(w * 0.24f, h * 0.55f) };
                magnifier.Bounds = new RectangleF(w * 0.86f - lens, (h - lens) / 2, lens, lens);
                return magnifier;
            }
            case ToolKind.Brace:
                return new BraceDrawable { Style = s, Bounds = new RectangleF(w * 0.42f, h * 0.1f, w * 0.16f, h * 0.8f) };
            default:
                return null;
        }
    }
}

/// <summary>
/// Il pannello degli stili rapidi di uno strumento: anteprime numerate, × per eliminare,
/// "+" per salvare lo stile corrente, "Ripristina predefiniti" in fondo.
/// </summary>
internal sealed class PresetPanel : Control
{
    private const int Columns = 3;

    private readonly ToolKind _tool;
    private readonly List<Style> _presets;
    private readonly Func<Style> _current;
    private readonly Action<Style> _apply;
    private readonly Action<List<Style>> _save;
    private readonly List<Bitmap> _previews = [];
    private readonly int _cellW, _cellH, _gap, _pad, _footer, _close, _numberW;
    private int _hover = -1;
    private bool _hoverClose, _hoverFooter;

    public event EventHandler? CloseRequested;

    public PresetPanel(ToolKind tool, List<Style> presets, Func<Style> current, Action<Style> apply, Action<List<Style>> save, int dpi)
    {
        _tool = tool;
        _presets = presets;
        _current = current;
        _apply = apply;
        _save = save;
        _cellW = 104 * dpi / 96;
        _cellH = 52 * dpi / 96;
        _gap = 6 * dpi / 96;
        _pad = 8 * dpi / 96;
        _footer = 24 * dpi / 96;
        _close = 14 * dpi / 96;
        _numberW = 14 * dpi / 96;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        BackColor = SystemColors.Window;
        Rebuild();
    }

    private int CellCount => _presets.Count + 1;

    private void Rebuild()
    {
        _previews.ForEach(p => p.Dispose());
        _previews.Clear();
        foreach (var preset in _presets) _previews.Add(Previews.Preset(_tool, preset, _cellW - 8 - _numberW, _cellH - 8));
        int rows = (CellCount + Columns - 1) / Columns;
        Size = new Size(_pad * 2 + Columns * _cellW + (Columns - 1) * _gap, _pad * 2 + rows * _cellH + (rows - 1) * _gap + _footer);
        _hover = -1;
        Invalidate();
    }

    private Rectangle CellRect(int index)
    {
        int column = index % Columns, row = index / Columns;
        return new Rectangle(_pad + column * (_cellW + _gap), _pad + row * (_cellH + _gap), _cellW, _cellH);
    }

    private Rectangle CloseRect(int index)
    {
        var cell = CellRect(index);
        return new Rectangle(cell.Right - _close - 2, cell.Top + 2, _close, _close);
    }

    private Rectangle FooterRect => new(_pad, Height - _footer - _pad / 2, Width - _pad * 2, _footer);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var border = new Pen(SystemColors.ControlDark);
        using var hover = new Pen(Theme.Current.Accent, 2);
        using var number = new SolidBrush(SystemColors.GrayText);
        using var format = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Far };

        for (int i = 0; i < _presets.Count; i++)
        {
            var cell = CellRect(i);
            var preview = _previews[i];
            g.DrawImage(preview, cell.X + 4, cell.Y + (cell.Height - preview.Height) / 2);
            using (var path = Geometry.RoundRect(cell, 4)) g.DrawPath(i == _hover ? hover : border, path);
            if (i < 9) g.DrawString((i + 1).ToString(), Font, number, new RectangleF(cell.X, cell.Y, cell.Width - 4, cell.Height - 2), format);
            if (i == _hover)
            {
                var close = CloseRect(i);
                using var closeBrush = new SolidBrush(_hoverClose ? Color.Firebrick : SystemColors.ControlDark);
                g.FillEllipse(closeBrush, close);
                using var cross = new Pen(Color.White, Math.Max(1.5f, close.Width / 8f));
                float m = close.Width * 0.3f;
                g.DrawLine(cross, close.Left + m, close.Top + m, close.Right - m, close.Bottom - m);
                g.DrawLine(cross, close.Right - m, close.Top + m, close.Left + m, close.Bottom - m);
            }
        }

        var add = CellRect(_presets.Count);
        using (var dashed = new Pen(_hover == _presets.Count ? Theme.Current.Accent : SystemColors.ControlDark) { DashStyle = DashStyle.Dash })
        using (var path = Geometry.RoundRect(add, 4))
            g.DrawPath(dashed, path);
        using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString("+  " + L.T("preset.save"), Font, number, add, center);

        var footer = FooterRect;
        using var link = new Font(Font, _hoverFooter ? FontStyle.Underline : FontStyle.Regular);
        using var linkBrush = new SolidBrush(Theme.Current.Accent);
        using var left = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(L.T("preset.reset"), link, linkBrush, footer, left);
        using var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        g.DrawString(L.T("preset.hint"), Font, number, footer, right);
    }

    private int CellAt(Point p)
    {
        for (int i = 0; i < CellCount; i++)
        {
            if (CellRect(i).Contains(p)) return i;
        }
        return -1;
    }

    private bool OverReset(Point p)
    {
        var footer = FooterRect;
        using var g = CreateGraphics();
        var size = g.MeasureString(L.T("preset.reset"), Font);
        return new RectangleF(footer.X, footer.Y, size.Width, footer.Height).Contains(p);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hover = CellAt(e.Location);
        bool overClose = hover >= 0 && hover < _presets.Count && CloseRect(hover).Contains(e.Location);
        bool overFooter = OverReset(e.Location);
        if (hover == _hover && overClose == _hoverClose && overFooter == _hoverFooter) return;
        _hover = hover;
        _hoverClose = overClose;
        _hoverFooter = overFooter;
        Cursor = hover >= 0 || overFooter ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        _hoverFooter = false;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int index = CellAt(e.Location);
        if (index >= 0 && index < _presets.Count && CloseRect(index).Contains(e.Location))
        {
            _presets.RemoveAt(index);
            _save(_presets);
            Rebuild();
        }
        else if (index >= 0 && index < _presets.Count)
        {
            _apply(_presets[index]);
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (index == _presets.Count)
        {
            _presets.Add(_current().Clone());
            _save(_presets);
            Rebuild();
        }
        else if (OverReset(e.Location))
        {
            _presets.Clear();
            _presets.AddRange(Style.DefaultPresets(_tool));
            _save(_presets);
            Rebuild();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previews.ForEach(p => p.Dispose());
        }
        base.Dispose(disposing);
    }
}
