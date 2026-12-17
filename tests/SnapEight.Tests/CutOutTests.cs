using System.Drawing;
using SnapEight.Editor;

namespace SnapEight.Tests;

/// <summary>Ritaglia inverso: si toglie una striscia e le due parti si uniscono.</summary>
public class CutOutTests
{
    /// <summary>Immagine 100×60 a tre fasce orizzontali (rosso, verde, blu) alte 20 px.</summary>
    private static Bitmap Bands()
    {
        var image = new Bitmap(100, 60);
        using var g = Graphics.FromImage(image);
        g.FillRectangle(Brushes.Red, 0, 0, 100, 20);
        g.FillRectangle(Brushes.Lime, 0, 20, 100, 20);
        g.FillRectangle(Brushes.Blue, 0, 40, 100, 20);
        return image;
    }

    /// <summary>Immagine 90×40 a tre colonne (rosso, verde, blu) larghe 30 px.</summary>
    private static Bitmap Columns()
    {
        var image = new Bitmap(90, 40);
        using var g = Graphics.FromImage(image);
        g.FillRectangle(Brushes.Red, 0, 0, 30, 40);
        g.FillRectangle(Brushes.Lime, 30, 0, 30, 40);
        g.FillRectangle(Brushes.Blue, 60, 0, 30, 40);
        return image;
    }

    [Fact]
    public void Horizontal_cut_joins_top_and_bottom()
    {
        using var source = Bands();
        using var result = ImageOps.CutOut(source, 20, 20, vertical: false);
        Assert.Equal(new Size(100, 40), result.Size);
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(50, 19).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(50, 20).ToArgb());
    }

    [Fact]
    public void Vertical_cut_joins_left_and_right()
    {
        using var source = Columns();
        using var result = ImageOps.CutOut(source, 30, 30, vertical: true);
        Assert.Equal(new Size(60, 40), result.Size);
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(29, 20).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(30, 20).ToArgb());
    }

    [Fact]
    public void Cut_at_the_edge_works_like_a_crop()
    {
        using var source = Bands();
        using var result = ImageOps.CutOut(source, 0, 20, vertical: false);
        Assert.Equal(new Size(100, 40), result.Size);
        Assert.Equal(Color.Lime.ToArgb(), result.GetPixel(50, 0).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), result.GetPixel(50, 39).ToArgb());
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(0, 60)]
    [InlineData(-5, 10)]
    [InlineData(55, 10)]
    public void Empty_or_whole_cut_is_refused(int start, int length)
    {
        using var source = Bands();
        Assert.Throws<ArgumentException>(() => ImageOps.CutOut(source, start, length, vertical: false));
    }

    [Fact]
    public void Points_before_inside_and_after_the_strip()
    {
        Assert.Equal(new PointF(5, 10), ImageOps.CutOutPoint(new PointF(5, 10), 20, 20, vertical: false));
        Assert.Equal(new PointF(5, 20), ImageOps.CutOutPoint(new PointF(5, 30), 20, 20, vertical: false));
        Assert.Equal(new PointF(5, 30), ImageOps.CutOutPoint(new PointF(5, 50), 20, 20, vertical: false));
        Assert.Equal(new PointF(25, 7), ImageOps.CutOutPoint(new PointF(45, 7), 20, 20, vertical: true));
    }

    [Fact]
    public void Items_inside_are_removed_others_follow_the_join()
    {
        using var surface = new Surface(Bands());
        var inside = new RectDrawable { Bounds = new RectangleF(10, 22, 20, 10), Style = Style.DefaultFor(ToolKind.Rect) };
        var below = new RectDrawable { Bounds = new RectangleF(10, 45, 20, 10), Style = Style.DefaultFor(ToolKind.Rect) };
        var across = new RectDrawable { Bounds = new RectangleF(50, 10, 20, 40), Style = Style.DefaultFor(ToolKind.Rect) };
        surface.Apply("", () => surface.Items.AddRange([inside, below, across]));

        surface.Tool = ToolKind.CutOut;
        surface.SetCutOut(new Rectangle(0, 20, 100, 20), vertical: false);
        surface.ApplyCutOut();

        Assert.Equal(new Size(100, 40), surface.Image.Size);
        Assert.Equal(2, surface.Items.Count);
        Assert.Equal(new RectangleF(10, 25, 20, 10), surface.Items[0].Bounds);
        Assert.Equal(new RectangleF(50, 10, 20, 20), surface.Items[1].Bounds);
        Assert.Equal(ToolKind.Select, surface.Tool);

        // Un solo passo di cronologia
        surface.Undo();
        Assert.Equal(new Size(100, 60), surface.Image.Size);
        Assert.Equal(3, surface.Items.Count);
    }

    [Fact]
    public void Toggle_switches_direction_using_the_drawn_rectangle()
    {
        using var surface = new Surface(Columns());
        surface.Tool = ToolKind.CutOut;
        surface.SetCutOut(new Rectangle(30, 10, 30, 20), vertical: false);
        Assert.Equal(new Rectangle(0, 10, 90, 20), surface.CutArea);
        surface.ToggleCutDirection();
        Assert.Equal(new Rectangle(30, 0, 30, 40), surface.CutArea);
        surface.ApplyCutOut();
        Assert.Equal(new Size(60, 40), surface.Image.Size);
    }

    [Fact]
    public void Cut_covering_the_whole_image_is_not_applied()
    {
        using var surface = new Surface(Bands());
        surface.Tool = ToolKind.CutOut;
        surface.SetCutOut(new Rectangle(0, 0, 100, 60), vertical: false);
        Assert.False(surface.CanApplyCutOut);
        surface.ApplyCutOut();
        Assert.Equal(new Size(100, 60), surface.Image.Size);
    }
}
