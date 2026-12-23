using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SnapEight.App;
using SnapEight.Capture.Scroll;
using SnapEight.Localization;
using SnapEight.Native;

namespace SnapEight.Capture.Overlay;

/// <summary>
/// Ciò che l'utente ha scelto nell'overlay; la regione è in coordinate dello schermo. Per la cattura a scorrimento anche l'area
/// che scorre e se va presa tutta (clic) o solo da dove si trova (trascinamento).
/// </summary>
internal sealed record OverlayResult(Rectangle Region, WindowInfo? Window, bool IncludeCursor, bool Ocr, ScrollArea? Area = null, bool WholeContent = false);

/// <summary>
/// Overlay a tutto schermo virtuale sopra la bitmap congelata. Ridisegna solo i rettangoli che cambiano:
/// li compone in una bitmap di appoggio e li copia sulla finestra, senza sfarfallio.
/// </summary>
internal sealed class SelectionOverlay : Form
{
    private const int WmDpiChanged = 0x02E0;
    private const int Zoom = 8;
    private const int DragThreshold = 3;

    /// <summary>Quello che è disegnato sopra lo schermo congelato, in coordinate della finestra.</summary>
    private readonly record struct Visual(Rectangle? Frame, bool Dim, Point? Cross, Rectangle Magnifier, Rectangle Label, string Text);

    private readonly DibSurface _screenSurface;
    private readonly Bitmap _screen;
    private readonly DibSurface _black = new(1, 1);
    private readonly Rectangle _virtual;
    private readonly IReadOnlyList<WindowInfo> _windows;
    private readonly CursorImage? _cursor;
    private readonly bool _remote = SystemInformation.TerminalServerSession;
    private readonly Action? _firstPaint;

    private static readonly BLENDFUNCTION DimBlend = new() { SourceConstantAlpha = 110 };
    private readonly SolidBrush _crossBrush = new(Color.FromArgb(220, 255, 64, 64));
    private readonly SolidBrush _panelBrush = new(Color.FromArgb(235, 32, 32, 32));
    private readonly SolidBrush _frameBrush = new(Theme.DarkPalette.Accent);
    private readonly SolidBrush _labelBrush = new(Theme.Light.Accent);
    private readonly Pen _gridPen = new(Color.FromArgb(50, 128, 128, 128));
    private readonly Pen _areaPen = new(Theme.DarkPalette.Accent);
    private readonly Font _font;
    private readonly Graphics _measure = Graphics.FromHwnd(IntPtr.Zero);

    private DibSurface? _back;
    private Visual _visual;
    private bool _painted;

    // Cattura a scorrimento: al posto delle finestre si scelgono le aree che scorrono, cercate mentre l'overlay è già visibile
    private readonly bool _scroll;
    private readonly CancellationTokenSource _search = new();
    private List<ScrollArea> _areas = [], _hoverAreas = [];
    private bool _searching;
    private bool _windowMode, _includeCursor, _showMagnifier, _ocr;
    private Point _mouse;
    private bool _pressed, _dragging;
    private Point _down, _anchor;
    private Point? _shiftOrigin;
    private Rectangle _selection;
    private WindowInfo? _hover;
    private List<Rectangle>? _candidates;
    private int _candidateIndex;

    public OverlayResult? Result { get; private set; }

    public SelectionOverlay(DibSurface screen, Rectangle virtualScreen, IReadOnlyList<WindowInfo> windows, CursorImage? cursor,
        bool windowMode, bool includeCursor, bool showMagnifier, bool ocr, Action? firstPaint = null, bool scroll = false)
    {
        // A scorrimento: niente scelta delle finestre e niente OCR
        _scroll = _searching = scroll;
        if (scroll) windowMode = ocr = false;
        _screenSurface = screen;
        _screen = screen.Bitmap;
        _virtual = virtualScreen;
        _windows = windows;
        _cursor = cursor;
        _windowMode = windowMode;
        _includeCursor = includeCursor && cursor is not null;
        _showMagnifier = showMagnifier;
        _ocr = ocr;
        _firstPaint = firstPaint;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Bounds = virtualScreen;
        Cursor = Cursors.Cross;
        // I browser si fermano quando una finestra opaca li copre del tutto, e non preparerebbero l'elenco delle aree: un filo di
        // trasparenza (254 su 255, invisibile) basta perché non si considerino coperti
        if (scroll) Opacity = 254 / 255.0;
        Text = "SnapEight";
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);

        float fontPixels = Math.Clamp(13f * Screen.PrimaryScreen!.Bounds.Height / 1080f, 13f, 22f);
        _font = new Font("Segoe UI", fontPixels, GraphicsUnit.Pixel);
        var position = Cursor.Position;
        _mouse = new Point(position.X - virtualScreen.X, position.Y - virtualScreen.Y);
        UpdateHover();
        _visual = ComputeVisual();
    }

    // ---- stato → cosa disegnare ------------------------------------------------------------

    private Point ToScreen(Point client) => new(client.X + _virtual.X, client.Y + _virtual.Y);
    private Rectangle ToClient(Rectangle screen) => new(screen.X - _virtual.X, screen.Y - _virtual.Y, screen.Width, screen.Height);

    private ScrollArea? HoverArea() => _hoverAreas.Count > 0 ? _hoverAreas[_candidateIndex % _hoverAreas.Count] : null;

    private Rectangle? HoverRectangle()
    {
        if (_scroll) return HoverArea() is { } area ? ToClient(area.Bounds) : null;
        if (_hover is null) return null;
        var rect = _candidates is { Count: > 0 } ? _candidates[_candidateIndex] : _hover.Bounds;
        return ToClient(rect);
    }

    private void UpdateHover()
    {
        if (_scroll)
        {
            var under = ScrollAreaFinder.At(_areas, _windows, ToScreen(_mouse));
            if (!under.SequenceEqual(_hoverAreas)) _candidateIndex = 0;
            _hoverAreas = under;
            return;
        }
        var top = WindowFinder.TopMostAt(_windows, ToScreen(_mouse));
        if (ReferenceEquals(top, _hover)) return;
        _hover = top;
        _candidates = null;
        _candidateIndex = 0;
    }

    private Visual ComputeVisual()
    {
        Rectangle? frame = _dragging ? _selection : HoverRectangle();
        bool dim = _dragging || _windowMode || _scroll;
        Point? cross = !_dragging && !_windowMode && !_scroll && !_remote ? _mouse : null;
        var monitor = ToClient(Screen.FromPoint(ToScreen(_mouse)).Bounds);

        var magnifier = Rectangle.Empty;
        if (_showMagnifier && !_windowMode && (!_scroll || _dragging))
        {
            int cells = Math.Clamp(Math.Min(monitor.Width, monitor.Height) / 5, 120, 320) / Zoom | 1;
            var size = new Size(cells * Zoom + 2, cells * Zoom + 2 + _font.Height + 8);
            magnifier = OverlayGeometry.PlaceBeside(_mouse, size, monitor, 24);
        }

        string text = "";
        var label = Rectangle.Empty;
        if (frame is { } f && (_dragging || _windowMode))
        {
            text = $"{f.Width} × {f.Height}";
        }
        else if (_scroll)
        {
            text = HoverArea() is { } area ? L.T("scroll.pick", area.Bounds.Width, area.ContentHeight)
                : _areas.Count > 0 ? L.T("scroll.hint") : L.T(_searching ? "scroll.searching" : "scroll.none");
        }
        if (_ocr) text = text.Length == 0 ? "OCR" : text + "  ·  OCR";
        if (text.Length > 0)
        {
            var measured = Size.Ceiling(_measure.MeasureString(text, _font));
            var size = new Size(measured.Width + 12, _font.Height + 8);
            var anchor = frame ?? new Rectangle(_mouse, Size.Empty);
            int y = anchor.Y - size.Height - 6;
            if (y < monitor.Top) y = anchor.Y + 6;
            int x = Math.Clamp(anchor.X, monitor.Left, Math.Max(monitor.Left, monitor.Right - size.Width));
            if (frame is null) { x = Math.Clamp(_mouse.X + 24, monitor.Left, Math.Max(monitor.Left, monitor.Right - size.Width)); y = Math.Max(monitor.Top, _mouse.Y - size.Height - 12); }
            label = new Rectangle(new Point(x, y), size);
        }

        return new Visual(frame, dim, cross, magnifier, label, text);
    }

    /// <summary>Dopo un cambio di stato: ridisegna solo i rettangoli in cui il disegno è cambiato.</summary>
    private void UpdateVisual(bool full = false)
    {
        var before = _visual;
        var after = _visual = ComputeVisual();
        if (!IsHandleCreated || !_painted) return;

        if (full || before.Dim != after.Dim || (after.Dim && before.Frame.HasValue != after.Frame.HasValue))
        {
            Invalidate();
            return;
        }

        var dirty = new List<Rectangle>(24);
        if (before.Frame != after.Frame)
        {
            if (after.Dim && before.Frame is { } b && after.Frame is { } a) dirty.AddRange(OverlayGeometry.Difference(b, a));
            if (before.Frame is { } b2) dirty.AddRange(OverlayGeometry.Border(b2, 3));
            if (after.Frame is { } a2) dirty.AddRange(OverlayGeometry.Border(a2, 3));
        }
        if (before.Cross != after.Cross)
        {
            if (before.Cross is { } c1) AddCross(dirty, c1);
            if (after.Cross is { } c2) AddCross(dirty, c2);
        }
        if (before.Magnifier != after.Magnifier || !after.Magnifier.IsEmpty)
        {
            dirty.Add(before.Magnifier);
            dirty.Add(after.Magnifier);
        }
        if (before.Label != after.Label || before.Text != after.Text)
        {
            dirty.Add(before.Label);
            dirty.Add(after.Label);
        }

        IntPtr window = Gdi32.GetDC(Handle);
        try
        {
            foreach (var rect in dirty) Compose(window, rect);
        }
        finally
        {
            Gdi32.ReleaseDC(Handle, window);
        }
    }

    private void AddCross(List<Rectangle> dirty, Point p)
    {
        dirty.Add(new Rectangle(0, p.Y, ClientSize.Width, 1));
        dirty.Add(new Rectangle(p.X, 0, 1, ClientSize.Height));
    }

    /// <summary>Esegue una volta calcolo e disegno su una bitmap, senza mostrare la finestra.</summary>
    public void Prewarm()
    {
        using var target = new DibSurface(_screen.Width, _screen.Height);
        var all = new Rectangle(0, 0, target.Width, target.Height);
        Compose(target.Dc, all);
        _dragging = true;
        _selection = new Rectangle(8, 8, 24, 24);
        _visual = ComputeVisual();
        Compose(target.Dc, all);
        _ = OverlayGeometry.Difference(_selection, all).Count();
    }

    // ---- disegno ---------------------------------------------------------------------------

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        IntPtr window = e.Graphics.GetHdc();
        try
        {
            Compose(window, e.ClipRectangle);
        }
        finally
        {
            e.Graphics.ReleaseHdc(window);
        }
        if (_painted) return;
        _painted = true;
        _firstPaint?.Invoke();
    }

    /// <summary>
    /// Compone un rettangolo nella bitmap di appoggio e lo copia sul DC di destinazione. Schermo congelato e oscuramento
    /// passano da GDI (BitBlt e AlphaBlend), molto più veloce di GDI+ su aree grandi; solo gli elementi piccoli usano GDI+.
    /// </summary>
    private void Compose(IntPtr target, Rectangle clip)
    {
        clip.Intersect(new Rectangle(0, 0, _screenSurface.Width, _screenSurface.Height));
        if (clip.Width <= 0 || clip.Height <= 0) return;
        _back ??= new DibSurface(_screenSurface.Width, _screenSurface.Height);
        var v = _visual;

        Gdi32.BitBlt(_back.Dc, clip.X, clip.Y, clip.Width, clip.Height, _screenSurface.Dc, clip.X, clip.Y, Gdi32.SRCCOPY);
        if (v.Dim)
        {
            foreach (var area in Outside(clip, v.Frame))
            {
                Gdi32.GdiAlphaBlend(_back.Dc, area.X, area.Y, area.Width, area.Height, _black.Dc, 0, 0, 1, 1, DimBlend);
            }
        }
        using (var g = Graphics.FromHdc(_back.Dc))
        {
            DrawOverlays(g, clip, v);
        }
        Gdi32.BitBlt(target, clip.X, clip.Y, clip.Width, clip.Height, _back.Dc, clip.X, clip.Y, Gdi32.SRCCOPY);
    }

    /// <summary>Le parti di <paramref name="clip"/> fuori dal rettangolo chiaro: sopra, sotto, a sinistra e a destra.</summary>
    private static IEnumerable<Rectangle> Outside(Rectangle clip, Rectangle? clear)
    {
        if (clear is not { } c || !c.IntersectsWith(clip))
        {
            yield return clip;
            yield break;
        }
        c.Intersect(clip);
        if (c.Top > clip.Top) yield return Rectangle.FromLTRB(clip.Left, clip.Top, clip.Right, c.Top);
        if (c.Bottom < clip.Bottom) yield return Rectangle.FromLTRB(clip.Left, c.Bottom, clip.Right, clip.Bottom);
        if (c.Left > clip.Left) yield return Rectangle.FromLTRB(clip.Left, c.Top, c.Left, c.Bottom);
        if (c.Right < clip.Right) yield return Rectangle.FromLTRB(c.Right, c.Top, clip.Right, c.Bottom);
    }

    private void DrawOverlays(Graphics g, Rectangle clip, Visual v)
    {
        g.SetClip(clip);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.None;
        g.SmoothingMode = SmoothingMode.None;

        if (_includeCursor && _cursor is not null)
        {
            var at = new Rectangle(_cursor.Position.X - _virtual.X, _cursor.Position.Y - _virtual.Y, _cursor.Image.Width, _cursor.Image.Height);
            if (at.IntersectsWith(clip)) g.DrawImageUnscaled(_cursor.Image, at.Location);
        }

        foreach (var area in _areas)
        {
            var outline = ToClient(area.Bounds);
            outline.Width--;
            outline.Height--;
            if (!outline.IntersectsWith(clip)) continue;
            // Il contorno si vede solo dove la finestra non è coperta da quelle sopra
            foreach (var above in _windows.TakeWhile(w => w.Handle != area.Window)) g.ExcludeClip(ToClient(above.Bounds));
            g.DrawRectangle(_areaPen, outline);
            g.SetClip(clip);
        }

        if (v.Frame is { } frame)
        {
            // Bordo di 2 px tutto all'esterno: i pixel selezionati restano visibili
            g.FillRectangle(_frameBrush, frame.X - 2, frame.Y - 2, frame.Width + 4, 2);
            g.FillRectangle(_frameBrush, frame.X - 2, frame.Bottom, frame.Width + 4, 2);
            g.FillRectangle(_frameBrush, frame.X - 2, frame.Y, 2, frame.Height);
            g.FillRectangle(_frameBrush, frame.Right, frame.Y, 2, frame.Height);
        }

        if (v.Cross is { } cross)
        {
            g.FillRectangle(_crossBrush, 0, cross.Y, ClientSize.Width, 1);
            g.FillRectangle(_crossBrush, cross.X, 0, 1, ClientSize.Height);
        }

        if (!v.Magnifier.IsEmpty && v.Magnifier.IntersectsWith(clip)) DrawMagnifier(g, v.Magnifier);

        if (!v.Label.IsEmpty && v.Label.IntersectsWith(clip))
        {
            g.FillRectangle(_labelBrush, v.Label);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.DrawString(v.Text, _font, Brushes.White, v.Label.X + 6, v.Label.Y + 4);
        }
    }

    private void DrawMagnifier(Graphics g, Rectangle rect)
    {
        int side = rect.Width - 2;
        int cells = side / Zoom;
        var inner = new Rectangle(rect.X + 1, rect.Y + 1, side, side);
        g.FillRectangle(Brushes.Black, rect);

        var source = new Rectangle(_mouse.X - cells / 2, _mouse.Y - cells / 2, cells, cells);
        var visible = Rectangle.Intersect(source, new Rectangle(Point.Empty, _screen.Size));
        if (!visible.IsEmpty)
        {
            var target = new Rectangle(inner.X + (visible.X - source.X) * Zoom, inner.Y + (visible.Y - source.Y) * Zoom, visible.Width * Zoom, visible.Height * Zoom);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_screen, target, visible, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.None;
        }

        for (int i = 1; i < cells; i++)
        {
            g.DrawLine(_gridPen, inner.X + i * Zoom, inner.Y, inner.X + i * Zoom, inner.Bottom - 1);
            g.DrawLine(_gridPen, inner.X, inner.Y + i * Zoom, inner.Right - 1, inner.Y + i * Zoom);
        }

        var center = new Rectangle(inner.X + cells / 2 * Zoom, inner.Y + cells / 2 * Zoom, Zoom, Zoom);
        g.DrawRectangle(Pens.Black, center.X - 1, center.Y - 1, Zoom + 1, Zoom + 1);
        g.DrawRectangle(Pens.White, center.X, center.Y, Zoom - 1, Zoom - 1);

        Color pixel = _mouse.X >= 0 && _mouse.Y >= 0 && _mouse.X < _screen.Width && _mouse.Y < _screen.Height
            ? _screen.GetPixel(_mouse.X, _mouse.Y)
            : Color.Black;
        var footer = new Rectangle(rect.X, inner.Bottom + 1, rect.Width, rect.Bottom - inner.Bottom - 1);
        g.FillRectangle(_panelBrush, footer);
        using (var swatch = new SolidBrush(Color.FromArgb(255, pixel)))
        {
            g.FillRectangle(swatch, footer.X + 5, footer.Y + 4, footer.Height - 8, footer.Height - 8);
        }
        var screenPoint = ToScreen(_mouse);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.DrawString($"{screenPoint.X}, {screenPoint.Y}   #{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}", _font, Brushes.White, footer.X + footer.Height, footer.Y + 3);
        g.DrawRectangle(Pens.White, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
    }

    // ---- mouse -----------------------------------------------------------------------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.Location;
        if (_pressed && !_dragging && (Math.Abs(point.X - _down.X) > DragThreshold || Math.Abs(point.Y - _down.Y) > DragThreshold))
        {
            _dragging = true;
            _anchor = _down;
        }

        if (_dragging && (ModifierKeys & Keys.Shift) != 0)
        {
            _shiftOrigin ??= _mouse;
            point = OverlayGeometry.LockAxis(_shiftOrigin.Value, point);
        }
        else
        {
            _shiftOrigin = null;
        }

        if (point == _mouse && !_dragging) return;
        _mouse = point;
        if (_dragging) _selection = Rectangle.Intersect(OverlayGeometry.FromPoints(_anchor, _mouse), ClientRectangle);
        else UpdateHover();
        UpdateVisual();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            _down = e.Location;
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (_dragging) CancelDrag();
            else Cancel();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        // Dopo un trascinamento annullato con il tasto destro, il rilascio del sinistro non deve catturare nulla
        if (e.Button != MouseButtons.Left || !_pressed) return;
        _pressed = false;
        if (_dragging) Finish(_selection, null);
        else FinishWindow();
    }

    private void CancelDrag()
    {
        _dragging = false;
        _pressed = false;
        _shiftOrigin = null;
        UpdateHover();
        UpdateVisual(full: true);
    }

    // ---- tastiera --------------------------------------------------------------------------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool ctrl = (keyData & Keys.Control) != 0, shift = (keyData & Keys.Shift) != 0;
        int step = ctrl ? 10 : 1;
        switch (keyData & Keys.KeyCode)
        {
            case Keys.Escape: Cancel(); break;
            case Keys.Left: MoveCursor(-step, 0); break;
            case Keys.Right: MoveCursor(step, 0); break;
            case Keys.Up: MoveCursor(0, -step); break;
            case Keys.Down: MoveCursor(0, step); break;
            case Keys.Space:
                if (_scroll) break;
                _windowMode = !_windowMode;
                CancelDrag();
                break;
            case Keys.Enter:
                if (_dragging) Finish(_selection, null);
                else if (_windowMode || HoverArea() is not null) FinishWindow();
                else
                {
                    // Selezione da tastiera: Invio fissa il primo angolo, le frecce spostano, Invio conferma
                    _dragging = true;
                    _anchor = _mouse;
                    _selection = OverlayGeometry.FromPoints(_anchor, _mouse);
                    UpdateVisual(full: true);
                }
                break;
            case Keys.Tab:
                if (_scroll)
                {
                    if (_dragging || _hoverAreas.Count < 2) break;
                    _candidateIndex = (_candidateIndex + (shift ? _hoverAreas.Count - 1 : 1)) % _hoverAreas.Count;
                    UpdateVisual();
                    break;
                }
                if (_hover is null || _dragging) break;
                _candidates ??= _hover.CandidatesAt(ToScreen(_mouse));
                _candidateIndex = (_candidateIndex + (shift ? _candidates.Count - 1 : 1)) % _candidates.Count;
                UpdateVisual();
                break;
            case Keys.M:
                _includeCursor = !_includeCursor && _cursor is not null;
                UpdateVisual(full: true);
                break;
            case Keys.Z:
                _showMagnifier = !_showMagnifier;
                UpdateVisual(full: true);
                break;
            case Keys.T:
                if (_scroll) break;
                _ocr = !_ocr;
                UpdateVisual(full: true);
                break;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
    }

    private static void MoveCursor(int dx, int dy)
    {
        var p = Cursor.Position;
        Cursor.Position = new Point(p.X + dx, p.Y + dy);
    }

    // ---- chiusura --------------------------------------------------------------------------

    private void FinishWindow()
    {
        if (HoverRectangle() is { } rect) Finish(rect, _hover);
    }

    private void Finish(Rectangle clientRect, WindowInfo? window)
    {
        if (clientRect.Width < 1 || clientRect.Height < 1) return;
        var region = new Rectangle(ToScreen(clientRect.Location), clientRect.Size);
        // Trascinando dentro un'area che scorre si usa quella per muovere il contenuto, senza tornare all'inizio
        var area = !_scroll ? null : _dragging
            ? ScrollAreaFinder.At(_areas, _windows, new Point(region.X + region.Width / 2, region.Y + region.Height / 2)).FirstOrDefault(a => a.Bounds.Contains(region))
            : HoverArea();
        Result = new OverlayResult(region, window, _includeCursor, _ocr, area, area is not null && !_dragging);
        DialogResult = DialogResult.OK;
    }

    private void Cancel()
    {
        Result = null;
        DialogResult = DialogResult.Cancel;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        User32.SetForegroundWindow(Handle);
        if (_scroll) _ = SearchAreasAsync();
    }

    private async Task SearchAreasAsync()
    {
        try
        {
            await ScrollAreaFinder.SearchAsync(_windows, (areas, searching) =>
            {
                var chosen = HoverArea()?.Bounds;
                _areas = areas;
                _searching = searching;
                UpdateHover();
                // La scelta fatta con Tab resta quando arriva un elenco aggiornato
                _candidateIndex = Math.Max(0, _hoverAreas.FindIndex(a => a.Bounds == chosen));
                UpdateVisual(full: true);
            }, _search.Token);
        }
        catch (OperationCanceledException)
        {
            // L'overlay si è chiuso durante la ricerca
        }
        catch (Exception ex)
        {
            Log.Error("Ricerca delle aree che scorrono fallita", ex);
        }
    }

    protected override void WndProc(ref Message m)
    {
        // La finestra copre monitor con DPI diversi: non deve ridimensionarsi quando Windows segnala il cambio
        if (m.Msg == WmDpiChanged) return;
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _back?.Dispose();
            _black.Dispose();
            _measure.Dispose();
            _font.Dispose();

            _crossBrush.Dispose();
            _panelBrush.Dispose();
            _frameBrush.Dispose();
            _labelBrush.Dispose();
            _gridPen.Dispose();
            _areaPen.Dispose();
            _search.Cancel();
            _search.Dispose();
        }
        base.Dispose(disposing);
    }
}
