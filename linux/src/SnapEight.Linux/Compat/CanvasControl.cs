using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using Point = System.Drawing.Point;
using PointF = System.Drawing.PointF;
using Size = System.Drawing.Size;

namespace SnapEight.Compat;

internal enum MouseButtons { None, Left, Right, Middle }

/// <summary>Un evento del mouse in pixel dello schermo rispetto al controllo.</summary>
internal sealed record MouseEventArgs(MouseButtons Button, Point Location);

internal static class Cursors
{
    public static readonly Cursor? Default = Of(StandardCursorType.Arrow), Cross = Of(StandardCursorType.Cross), Hand = Of(StandardCursorType.Hand),
        IBeam = Of(StandardCursorType.Ibeam), SizeAll = Of(StandardCursorType.SizeAll), SizeNS = Of(StandardCursorType.SizeNorthSouth),
        SizeWE = Of(StandardCursorType.SizeWestEast), SizeNWSE = Of(StandardCursorType.TopLeftCorner), SizeNESW = Of(StandardCursorType.TopRightCorner);

    /// <summary>Senza un'applicazione avviata (test della superficie) i puntatori non esistono.</summary>
    private static Cursor? Of(StandardCursorType type) => Application.Current is null ? null : new Cursor(type);
}

/// <summary>
/// Un controllo disegnato a mano con <see cref="Graphics"/>, in pixel veri dello schermo (non nelle unità di Avalonia):
/// con lo zoom al 100% un pixel dell'immagine è un pixel del monitor anche con scala frazionaria.
/// Il disegno si registra sul thread dell'interfaccia e si riproduce su quello di Avalonia, quindi può leggere lo stato senza blocchi.
/// </summary>
internal abstract class CanvasControl : Control
{
    private Size _pixels = new(1, 1);
    private double _scaling = 1;
    private TopLevel? _top;
    private readonly List<(Control Child, Rectangle Area)> _children = [];

    protected CanvasControl()
    {
        Focusable = true;
        ClipToBounds = true;
        FocusAdorner = null;
        AttachedToVisualTree += (_, e) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            _top = top;
            top.ScalingChanged += OnScalingChanged;
            ApplyScaling(top.RenderScaling);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_top is not null) _top.ScalingChanged -= OnScalingChanged;
            _top = null;
        };
    }

    private void OnScalingChanged(object? sender, EventArgs e) => ApplyScaling(((TopLevel)sender!).RenderScaling);

    private void ApplyScaling(double scaling)
    {
        _scaling = scaling;
        PixelSize = _pixels;
        OnScaled();
    }

    /// <summary>La scala del monitor è nota o è cambiata.</summary>
    protected virtual void OnScaled() { }

    /// <summary>Pixel dello schermo per unità di Avalonia.</summary>
    public double Scaling => _scaling;
    protected int DeviceDpi => (int)Math.Round(96 * _scaling);

    /// <summary>La dimensione in pixel dello schermo.</summary>
    public Size PixelSize
    {
        get => _pixels;
        protected set
        {
            bool changed = value != _pixels;
            _pixels = value;
            base.Width = value.Width / _scaling;
            base.Height = value.Height / _scaling;
            InvalidateMeasure();
            Invalidate();
            if (changed) PixelSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public new int Width => _pixels.Width;
    public new int Height => _pixels.Height;
    protected Rectangle ClientRectangle => new(Point.Empty, _pixels);
    public bool Focused => IsFocused;

    /// <summary>La dimensione in pixel è cambiata (zoom, immagine più grande, scala del monitor).</summary>
    public event EventHandler? PixelSizeChanged;

    public void Invalidate() => InvalidateVisual();

    protected static bool ShiftDown { get; private set; }
    protected static bool CtrlDown { get; private set; }

    // ---- figli (la casella di testo sopra l'immagine) --------------------------------------

    protected void AddChild(Control child, Rectangle area)
    {
        _children.Add((child, area));
        LogicalChildren.Add(child);
        VisualChildren.Add(child);
        InvalidateMeasure();
    }

    protected void RemoveChild(Control child)
    {
        _children.RemoveAll(c => ReferenceEquals(c.Child, child));
        VisualChildren.Remove(child);
        LogicalChildren.Remove(child);
    }

    private Rect ToUnits(Rectangle r) => new(r.X / _scaling, r.Y / _scaling, r.Width / _scaling, r.Height / _scaling);

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
    {
        foreach (var (child, area) in _children) child.Measure(ToUnits(area).Size);
        return new Avalonia.Size(_pixels.Width / _scaling, _pixels.Height / _scaling);
    }

    protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
    {
        foreach (var (child, area) in _children) child.Arrange(ToUnits(area));
        return finalSize;
    }

    // ---- disegno ---------------------------------------------------------------------------

    protected abstract void OnPaint(Graphics g);

    /// <summary>Il disegno del controllo su un canvas qualunque (anche dai test).</summary>
    internal void PaintTo(SKCanvas canvas)
    {
        using var g = new Graphics(canvas);
        OnPaint(g);
    }

    public override void Render(DrawingContext context)
    {
        using var recorder = new SKPictureRecorder();
        PaintTo(recorder.BeginRecording(new SKRect(0, 0, _pixels.Width, _pixels.Height)));
        context.Custom(new PictureOperation(new Rect(Bounds.Size), recorder.EndRecording(), (float)(1 / _scaling)));
    }

    private sealed class PictureOperation(Rect bounds, SKPicture picture, float scale) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Avalonia.Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() => picture.Dispose();

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            int count = canvas.Save();
            canvas.Scale(scale);
            canvas.DrawPicture(picture);
            canvas.RestoreToCount(count);
        }
    }

    // ---- mouse -----------------------------------------------------------------------------

    protected virtual void OnMouseDown(MouseEventArgs e) { }
    protected virtual void OnMouseUp(MouseEventArgs e) { }
    protected virtual void OnMouseMove(MouseEventArgs e) { }
    protected virtual void OnMouseDoubleClick(MouseEventArgs e) { }
    protected virtual void OnMouseLeave() { }

    private Point At(PointerEventArgs e)
    {
        Modifiers(e.KeyModifiers);
        var p = e.GetPosition(this);
        return new Point((int)Math.Floor(p.X * _scaling + 0.01), (int)Math.Floor(p.Y * _scaling + 0.01));
    }

    private static void Modifiers(KeyModifiers keys)
    {
        ShiftDown = keys.HasFlag(KeyModifiers.Shift);
        CtrlDown = keys.HasFlag(KeyModifiers.Control);
    }

    private static MouseButtons Button(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => MouseButtons.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => MouseButtons.Right,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => MouseButtons.Middle,
        _ => MouseButtons.None,
    };

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // Un clic nella casella di testo sopra l'immagine è suo
        if (!ReferenceEquals(e.Source, this)) return;
        var args = new MouseEventArgs(Button(e.GetCurrentPoint(this).Properties.PointerUpdateKind), At(e));
        OnMouseDown(args);
        if (e.ClickCount == 2) OnMouseDoubleClick(args);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        OnMouseUp(new MouseEventArgs(Button(e.GetCurrentPoint(this).Properties.PointerUpdateKind), At(e)));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        OnMouseMove(new MouseEventArgs(MouseButtons.None, At(e)));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        OnMouseLeave();
    }

    /// <summary>Il punto, in pixel di questo controllo, al centro della parte visibile dentro <paramref name="view"/>.</summary>
    protected PointF CenterIn(Visual view)
    {
        var origin = this.TranslatePoint(default, view) ?? default;
        var visible = new Rect(origin, Bounds.Size).Intersect(new Rect(view.Bounds.Size));
        return new PointF((float)((visible.Center.X - origin.X) * _scaling), (float)((visible.Center.Y - origin.Y) * _scaling));
    }
}
