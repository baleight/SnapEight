using SnapEight.Editor;

namespace SnapEight.Tests;

/// <summary>Le immagini inserite stanno sullo stesso livello dello sfondo: tutti gli strumenti le vedono.</summary>
public class InsertedImageTests
{
    private static void RunSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static Bitmap Solid(int width, int height, Color color)
    {
        var bitmap = new Bitmap(width, height);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(color);
        return bitmap;
    }

    /// <summary>Sfondo bianco 100×100 con un'immagine 40×40 (metà sinistra rossa, metà destra blu) in (50, 30).</summary>
    private static Surface WithPicture()
    {
        var picture = Solid(40, 40, Color.Red);
        using (var g = Graphics.FromImage(picture)) g.FillRectangle(Brushes.Blue, 20, 0, 20, 40);
        var surface = new Surface(Solid(100, 100, Color.White));
        surface.AddImage(picture, new PointF(70, 50));
        return surface;
    }

    private static ImageDrawable Picture(Surface surface) => surface.Items.OfType<ImageDrawable>().Single();

    private static void AssertColor(Color expected, Color actual) => Assert.Equal(expected.ToArgb(), actual.ToArgb());

    [Fact]
    public void Highlight_and_obfuscate_work_on_inserted_images() => RunSta(() =>
    {
        using var surface = WithPicture();
        var highlight = new HighlightDrawable { Bounds = new RectangleF(55, 35, 10, 10) };
        highlight.Style.Fill = Color.Yellow;
        surface.Apply("", () => surface.Items.Add(highlight));
        using (var rendered = surface.Render()) AssertColor(Color.Red, rendered.GetPixel(60, 40));

        highlight.Style.Fill = Color.Lime;
        using (var rendered = surface.Render()) AssertColor(Color.Black, rendered.GetPixel(60, 40));

        var obfuscate = new ObfuscateDrawable { Bounds = new RectangleF(60, 50, 20, 10) };
        obfuscate.Style.Mode = ObfuscateMode.Pixelate;
        obfuscate.Style.PixelSize = 20;
        surface.Apply("", () => surface.Items.Add(obfuscate));
        using var mixed = surface.Render();
        var pixel = mixed.GetPixel(65, 55);
        Assert.InRange(pixel.R, 60, 200);
        Assert.InRange(pixel.B, 60, 200);
    });

    [Fact]
    public void Inserted_images_stay_below_annotations() => RunSta(() =>
    {
        using var surface = new Surface(Solid(100, 100, Color.White));
        surface.Apply("", () => surface.Items.Add(new RectDrawable { Bounds = new RectangleF(10, 10, 20, 20) }));
        surface.AddImage(Solid(20, 20, Color.Red), new PointF(50, 50));

        Assert.IsType<ImageDrawable>(surface.Items[0]);
        Assert.IsType<RectDrawable>(surface.Items[1]);
        Assert.Same(surface.Items[0], Assert.Single(surface.Selection));
    });

    [Fact]
    public void Rotate_turns_inserted_pixels_and_undo_restores_them() => RunSta(() =>
    {
        using var surface = WithPicture();
        surface.RotateImage(true);
        using (var rendered = surface.Render())
        {
            // (50..90, 30..70) diventa (30..70, 50..90): il rosso va in alto, il blu in basso
            AssertColor(Color.Red, rendered.GetPixel(50, 60));
            AssertColor(Color.Blue, rendered.GetPixel(50, 80));
        }

        surface.Undo();
        using var restored = surface.Render();
        AssertColor(Color.Red, restored.GetPixel(60, 50));
        AssertColor(Color.Blue, restored.GetPixel(80, 50));
    });

    [Fact]
    public void Crop_cuts_inserted_images_without_regrowing_the_canvas() => RunSta(() =>
    {
        using var surface = WithPicture();
        surface.Tool = ToolKind.Crop;
        // La cornice parte da tutta l'immagine: si porta l'angolo in basso a destra a (80, 60)
        typeof(Surface).GetProperty(nameof(Surface.CropArea))!.SetValue(surface, new Rectangle(0, 0, 80, 60));
        surface.ApplyCrop();

        Assert.Equal(new Size(80, 60), surface.Image.Size);
        Assert.Equal(new RectangleF(50, 30, 30, 30), Picture(surface).Bounds);
        Assert.Equal(new Size(30, 30), Picture(surface).Image.Size);
        using var rendered = surface.Render();
        AssertColor(Color.Blue, rendered.GetPixel(75, 50));

        surface.Undo();
        Assert.Equal(new Size(40, 40), Picture(surface).Image.Size);
    });

    [Fact]
    public void Cut_out_removes_the_strip_from_inserted_pixels() => RunSta(() =>
    {
        using var surface = WithPicture();
        surface.Tool = ToolKind.CutOut;
        surface.SetCutOut(new Rectangle(60, 0, 20, 100), vertical: true);
        surface.ApplyCutOut();

        Assert.Equal(new Size(80, 100), surface.Image.Size);
        Assert.Equal(new RectangleF(50, 30, 20, 40), Picture(surface).Bounds);
        Assert.Equal(new Size(20, 40), Picture(surface).Image.Size);
        using var rendered = surface.Render();
        AssertColor(Color.Red, rendered.GetPixel(55, 50));
        AssertColor(Color.Blue, rendered.GetPixel(65, 50));
    });
}
