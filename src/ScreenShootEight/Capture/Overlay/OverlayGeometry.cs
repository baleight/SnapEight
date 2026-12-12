namespace ScreenShootEight.Capture.Overlay;

/// <summary>Calcoli dell'overlay senza interfaccia, così si possono provare con i test.</summary>
internal static class OverlayGeometry
{
    /// <summary>Il rettangolo che comprende entrambi i pixel, quello di partenza e quello sotto il cursore.</summary>
    public static Rectangle FromPoints(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X) + 1, Math.Abs(a.Y - b.Y) + 1);

    /// <summary>Con Shift premuto il cursore si muove solo lungo l'asse dello spostamento maggiore.</summary>
    public static Point LockAxis(Point origin, Point current) =>
        Math.Abs(current.X - origin.X) >= Math.Abs(current.Y - origin.Y)
            ? new Point(current.X, origin.Y)
            : new Point(origin.X, current.Y);

    /// <summary>La lente sta in basso a destra del cursore e passa dall'altro lato quando uscirebbe dal monitor.</summary>
    public static Rectangle PlaceBeside(Point cursor, Size size, Rectangle monitor, int gap)
    {
        int x = cursor.X + gap;
        int y = cursor.Y + gap;
        if (x + size.Width > monitor.Right) x = cursor.X - gap - size.Width;
        if (y + size.Height > monitor.Bottom) y = cursor.Y - gap - size.Height;
        return new Rectangle(Math.Max(monitor.Left, x), Math.Max(monitor.Top, y), size.Width, size.Height);
    }

    /// <summary>I rettangoli in cui l'oscuramento cambia quando l'area chiara passa da <paramref name="before"/> a <paramref name="after"/>.</summary>
    public static IEnumerable<Rectangle> Difference(Rectangle before, Rectangle after)
    {
        using var region = new Region(before);
        region.Xor(after);
        using var identity = new System.Drawing.Drawing2D.Matrix();
        foreach (var scan in region.GetRegionScans(identity)) yield return Rectangle.Round(scan);
    }

    /// <summary>Le quattro strisce del bordo di un rettangolo.</summary>
    public static IEnumerable<Rectangle> Border(Rectangle r, int thickness)
    {
        var o = Rectangle.Inflate(r, thickness, thickness);
        int t = thickness * 2;
        yield return new Rectangle(o.Left, o.Top, o.Width, t);
        yield return new Rectangle(o.Left, o.Bottom - t, o.Width, t);
        yield return new Rectangle(o.Left, o.Top, t, o.Height);
        yield return new Rectangle(o.Right - t, o.Top, t, o.Height);
    }
}
