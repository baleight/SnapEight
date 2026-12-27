using System.Drawing;
using SnapEight.Capture;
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
        var taken = new HashSet<string> { "/x/a.png", "/x/a (2).png" };
        Assert.Equal("/x/a (3).png", FileNameTemplate.NextFreePath("/x/a.png", taken.Contains));
        Assert.Equal("/x/b.png", FileNameTemplate.NextFreePath("/x/b.png", taken.Contains));
    }

    [Theory]
    [InlineData("JPEG", "jpg")]
    [InlineData(".tif", "png")]
    [InlineData("webp", "webp")]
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
        string title = Compositor.CleanTitle("Posta in arrivo - Google Chrome", [" [-–—] Google Chrome$", "(["]);
        Assert.Equal("Posta in arrivo", title);
    }
}
