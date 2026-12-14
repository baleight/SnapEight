using System.Drawing;
using SnapEight.Capture;
using SnapEight.Capture.Overlay;
using SnapEight.Output;

namespace SnapEight.Tests;

public class FileNameTemplateTests
{
    private static readonly FileNameContext Context = new(new DateTime(2026, 3, 7, 9, 5, 2), "Fattura: marzo/aprile?", "chrome", 800, 600, 7);

    [Fact]
    public void Expand_replaces_date_title_and_size()
    {
        string name = FileNameTemplate.Expand("{yyyy}-{MM}-{dd}_{HH}{mm}{ss}_{title}_{w}x{h}", Context);
        Assert.Equal("2026-03-07_090502_Fattura_ marzo_aprile_800x600", name);
    }

    [Fact]
    public void Expand_formats_counter_and_keeps_unknown_variables()
    {
        Assert.Equal("shot_007_{boh}", FileNameTemplate.Expand("shot_{num:000}_{boh}", Context));
        Assert.Equal("7", FileNameTemplate.Expand("{num}", Context));
    }

    [Fact]
    public void Expand_backslash_creates_subfolder()
    {
        Assert.Equal(Path.Combine("2026-03", "chrome"), FileNameTemplate.Expand(@"{yyyy}-{MM}\{process}", Context));
    }

    [Fact]
    public void Expand_empty_title_does_not_leave_trailing_separator()
    {
        var context = Context with { Title = "" };
        Assert.Equal("2026-03-07", FileNameTemplate.Expand("{yyyy}-{MM}-{dd}_{title}", context));
    }

    [Fact]
    public void Sanitize_limits_length_to_80()
    {
        Assert.Equal(80, FileNameTemplate.Sanitize(new string('a', 200)).Length);
    }

    [Fact]
    public void NextFreePath_adds_number_until_free()
    {
        var taken = new HashSet<string> { @"C:\x\a.png", @"C:\x\a (2).png" };
        Assert.Equal(@"C:\x\a (3).png", FileNameTemplate.NextFreePath(@"C:\x\a.png", taken.Contains));
        Assert.Equal(@"C:\x\b.png", FileNameTemplate.NextFreePath(@"C:\x\b.png", taken.Contains));
    }

    [Theory]
    [InlineData("JPEG", "jpg")]
    [InlineData(".tif", "tiff")]
    [InlineData("webp", "png")]
    [InlineData(null, "png")]
    public void NormalizeFormat_maps_aliases_and_unknown(string? input, string expected) =>
        Assert.Equal(expected, ImageWriter.NormalizeFormat(input));

    [Fact]
    public void Save_and_load_round_trip_every_format()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var image = new Bitmap(40, 30);
            using (var g = Graphics.FromImage(image)) g.Clear(Color.SteelBlue);
            // Il PDF si scrive soltanto: ha i suoi test
            foreach (string format in ImageWriter.Formats.Where(f => f != "pdf"))
            {
                string path = Path.Combine(folder, "sub", "test." + format);
                ImageWriter.Save(image, path, 80);
                using var loaded = ImageWriter.Load(path);
                Assert.Equal(new Size(40, 30), loaded.Size);
            }
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void CleanTitle_removes_configured_suffixes_and_ignores_bad_patterns()
    {
        string title = WindowFinder.CleanTitle("Posta in arrivo - Google Chrome", [" [-–—] Google Chrome$", "(["]);
        Assert.Equal("Posta in arrivo", title);
    }
}

public class OverlayGeometryTests
{
    [Fact]
    public void FromPoints_includes_both_pixels_in_any_direction()
    {
        Assert.Equal(new Rectangle(10, 20, 31, 11), OverlayGeometry.FromPoints(new Point(10, 20), new Point(40, 30)));
        Assert.Equal(new Rectangle(10, 20, 31, 11), OverlayGeometry.FromPoints(new Point(40, 30), new Point(10, 20)));
        Assert.Equal(new Rectangle(5, 5, 1, 1), OverlayGeometry.FromPoints(new Point(5, 5), new Point(5, 5)));
    }

    [Fact]
    public void LockAxis_keeps_the_dominant_direction()
    {
        Assert.Equal(new Point(50, 10), OverlayGeometry.LockAxis(new Point(10, 10), new Point(50, 20)));
        Assert.Equal(new Point(10, 90), OverlayGeometry.LockAxis(new Point(10, 10), new Point(20, 90)));
    }

    [Fact]
    public void PlaceBeside_flips_at_monitor_edges()
    {
        var monitor = new Rectangle(0, 0, 1000, 800);
        var size = new Size(200, 220);
        Assert.Equal(new Rectangle(124, 124, 200, 220), OverlayGeometry.PlaceBeside(new Point(100, 100), size, monitor, 24));
        Assert.Equal(new Rectangle(726, 506, 200, 220), OverlayGeometry.PlaceBeside(new Point(950, 750), size, monitor, 24));
    }

    [Fact]
    public void Difference_covers_exactly_the_changed_area()
    {
        var before = new Rectangle(0, 0, 100, 100);
        var after = new Rectangle(0, 0, 120, 100);
        var changed = OverlayGeometry.Difference(before, after).ToList();
        Assert.Equal(20 * 100, changed.Sum(r => r.Width * r.Height));
        Assert.All(changed, r => Assert.True(r.Left >= 100));
    }

    [Fact]
    public void Crop_leaves_area_outside_monitors_transparent()
    {
        var virtualScreen = new Rectangle(-100, 0, 200, 100);
        using var screen = new Bitmap(200, 100, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(screen)) g.Clear(Color.Red);
        // Un solo monitor a sinistra: la metà destra dello schermo virtuale non appartiene a nessun monitor
        using var result = ScreenGrabber.Crop(screen, virtualScreen, new Rectangle(-50, 10, 100, 20), [new Rectangle(-100, 0, 100, 100)], null);
        Assert.Equal(new Size(100, 20), result.Size);
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(10, 5).ToArgb());
        Assert.Equal(0, result.GetPixel(80, 5).A);
    }
}
