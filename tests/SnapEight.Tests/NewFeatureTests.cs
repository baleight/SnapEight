using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using SnapEight.Editor;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class PdfWriterTests
{
    [Fact]
    public void Pdf_has_header_trailer_size_and_valid_xref()
    {
        using var image = new Bitmap(40, 30);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.SteelBlue);
        using var stream = new MemoryStream();
        PdfWriter.Write(image, stream);
        byte[] bytes = stream.ToArray();
        string text = Encoding.Latin1.GetString(bytes);

        Assert.StartsWith("%PDF-1.4\n", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("/Width 40 /Height 30", text);
        Assert.Contains("/MediaBox [0 0 30 22.5]", text);

        // startxref punta alla tabella, e ogni voce punta all'inizio del suo oggetto
        int startxref = int.Parse(Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value);
        Assert.StartsWith("xref", text[startxref..]);
        var offsets = Regex.Matches(text[startxref..], @"(\d{10}) 00000 n ").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(5, offsets.Count);
        for (int i = 0; i < offsets.Count; i++) Assert.StartsWith($"{i + 1} 0 obj", text[offsets[i]..]);
    }

    [Fact]
    public void ImageWriter_saves_pdf_by_extension()
    {
        string path = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            using var image = new Bitmap(10, 10);
            ImageWriter.Save(image, path, 80);
            Assert.StartsWith("%PDF", File.ReadAllText(path, Encoding.Latin1));
            Assert.Equal("pdf", ImageWriter.NormalizeFormat(".pdf"));
            Assert.False(ImageWriter.IsImageFile(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class CanvasGrowthTests
{
    private static Surface NewSurface(int width = 200, int height = 100)
    {
        var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
        return new Surface(image);
    }

    [Fact]
    public void ExpandCanvas_keeps_image_at_offset_and_new_area_transparent()
    {
        using var source = new Bitmap(10, 10);
        using (var g = Graphics.FromImage(source)) g.Clear(Color.Red);
        using var result = ImageOps.ExpandCanvas(source, new Size(30, 20), new Point(5, 4));
        Assert.Equal(new Size(30, 20), result.Size);
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(5, 4).ToArgb());
        Assert.Equal(Color.Red.ToArgb(), result.GetPixel(14, 13).ToArgb());
        Assert.Equal(0, result.GetPixel(0, 0).A);
        Assert.Equal(0, result.GetPixel(29, 19).A);
    }

    [Fact]
    public void Inserting_a_larger_image_grows_canvas_and_undo_restores_it()
    {
        using var surface = NewSurface(200, 100);
        // Centrata in (100, 50): sporge di 50 a sinistra, 50 a destra, 100 sopra e sotto
        surface.AddImage(new Bitmap(300, 300), new PointF(100, 50));
        Assert.Equal(new Size(300, 300), surface.Image.Size);
        Assert.Equal(new RectangleF(0, 0, 300, 300), surface.Items[0].Bounds);

        surface.Undo();
        Assert.Equal(new Size(200, 100), surface.Image.Size);
        Assert.Empty(surface.Items);
    }

    [Fact]
    public void Moving_an_image_out_grows_canvas_and_shifts_other_items()
    {
        using var surface = NewSurface(200, 100);
        surface.AddImage(new Bitmap(20, 20), new PointF(100, 50));
        var rect = new RectDrawable { Bounds = new RectangleF(10, 10, 5, 5) };
        surface.Apply("", () => surface.Items.Add(rect));
        surface.SelectItems([surface.Items[0]]);

        // L'immagine va a x = 90 - 100 = -10: la tela cresce di 10 a sinistra e tutto si sposta
        surface.Nudge(-100, 0);
        Assert.Equal(new Size(210, 100), surface.Image.Size);
        Assert.Equal(0, surface.Items[0].Bounds.X);
        Assert.Equal(20, surface.Items[1].Bounds.X);
    }

    [Fact]
    public void A_shape_going_out_grows_canvas_including_half_the_outline()
    {
        using var surface = NewSurface(200, 100);
        var rect = new RectDrawable { Bounds = new RectangleF(150, 50, 200, 200) };
        rect.Style.Thickness = 4;
        surface.Apply("", () => surface.Items.Add(rect));
        // 150 + 200 + 2 (metà contorno) a destra, 50 + 200 + 2 in basso
        Assert.Equal(new Size(352, 252), surface.Image.Size);
    }

    [Fact]
    public void Bubble_tail_out_on_the_left_grows_canvas_and_shifts_everything()
    {
        using var surface = NewSurface(200, 100);
        var bubble = new BubbleDrawable { Bounds = new RectangleF(20, 20, 80, 40), Tail = new PointF(-30, 70) };
        bubble.Style.Thickness = 0;
        surface.Apply("", () => surface.Items.Add(bubble));
        Assert.Equal(new Size(230, 100), surface.Image.Size);
        var moved = (BubbleDrawable)surface.Items[0];
        Assert.Equal(0, moved.Tail.X);
        Assert.Equal(50, moved.Bounds.X);
    }

    [Fact]
    public void Step_pointer_below_grows_canvas_down()
    {
        using var surface = NewSurface(200, 100);
        var step = new StepDrawable { Bounds = new RectangleF(50, 30, 24, 24), Pointer = new PointF(60, 160) };
        surface.Apply("", () => surface.Items.Add(step));
        Assert.Equal(200, surface.Image.Width);
        Assert.Equal(160, surface.Image.Height);
    }

    [Fact]
    public void Text_nudged_out_grows_canvas_and_undo_restores_it()
    {
        using var surface = NewSurface(200, 100);
        var text = new TextDrawable { Text = "Ciao", Bounds = new RectangleF(150, 10, 40, 20) };
        text.Style.Thickness = 0;
        surface.Apply("", () => surface.Items.Add(text));
        surface.SelectItems([surface.Items[0]]);
        surface.Nudge(30, 0);
        Assert.Equal(new Size(220, 100), surface.Image.Size);
        surface.Undo();
        Assert.Equal(new Size(200, 100), surface.Image.Size);
    }

    [Fact]
    public void Highlight_going_out_does_not_grow_canvas()
    {
        using var surface = NewSurface(200, 100);
        surface.Apply("", () => surface.Items.Add(new HighlightDrawable { Bounds = new RectangleF(150, 50, 200, 200) }));
        Assert.Equal(new Size(200, 100), surface.Image.Size);
    }

    [Fact]
    public void Horizontal_line_out_grows_canvas()
    {
        using var surface = NewSurface(200, 100);
        var line = new LineDrawable(arrow: false);
        line.Style.Thickness = 2;
        line.SetPoints(new PointF(100, 50), new PointF(260, 50));
        surface.Apply("", () => surface.Items.Add(line));
        Assert.Equal(new Size(261, 100), surface.Image.Size);
    }
}

public class DefaultsAndImportTests
{
    private static string TempPath(string extension = "") =>
        Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N") + extension);

    [Fact]
    public void New_settings_save_and_copy_without_pointer()
    {
        string path = TempPath(".json");
        var settings = AppSettings.LoadFrom(path);
        Assert.Equal(["File", "Clipboard"], settings.Destinations);
        Assert.False(settings.CaptureMousePointer);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Old_picker_only_settings_are_migrated_once()
    {
        string path = TempPath(".json");
        try
        {
            File.WriteAllText(path, """{ "Destinations": ["Picker"], "CaptureMousePointer": true }""");
            var settings = AppSettings.LoadFrom(path);
            Assert.Equal(["File", "Clipboard"], settings.Destinations);
            Assert.False(settings.CaptureMousePointer);

            // Dopo la migrazione le scelte dell'utente restano
            settings.CaptureMousePointer = true;
            settings.Destinations = ["Picker"];
            settings.Save();
            var again = AppSettings.LoadFrom(path);
            Assert.True(again.CaptureMousePointer);
            Assert.Equal(["Picker"], again.Destinations);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Custom_destinations_are_kept_by_migration()
    {
        string path = TempPath(".json");
        try
        {
            File.WriteAllText(path, """{ "Destinations": ["Editor", "File"] }""");
            Assert.Equal(["Editor", "File"], AppSettings.LoadFrom(path).Destinations);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImportFile_copies_with_free_name_and_skips_files_already_there()
    {
        string source = TempPath(), folder = TempPath();
        try
        {
            Directory.CreateDirectory(source);
            string file = Path.Combine(source, "foto.png");
            File.WriteAllBytes(file, [1, 2, 3]);
            File.SetLastWriteTime(file, new DateTime(2020, 1, 1));

            string first = Destinations.ImportFile(file, folder);
            string second = Destinations.ImportFile(file, folder);
            Assert.Equal(Path.Combine(folder, "foto.png"), first);
            Assert.Equal(Path.Combine(folder, "foto (2).png"), second);
            Assert.True(File.GetLastWriteTime(first) > new DateTime(2025, 1, 1));

            Assert.Equal(first, Destinations.ImportFile(first, folder));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            if (Directory.Exists(source)) Directory.Delete(source, true);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}

public class ThemeTests
{
    [Theory]
    [InlineData("Dark", true, true)]
    [InlineData("Light", false, false)]
    [InlineData("System", true, false)]
    [InlineData("System", false, true)]
    [InlineData(null, false, true)]
    [InlineData("boh", true, false)]
    public void IsDark_follows_setting_then_windows(string? mode, bool systemUsesLight, bool expected) =>
        Assert.Equal(expected, SnapEight.App.Theme.IsDark(mode, systemUsesLight));

    [Fact]
    public void Palettes_keep_text_readable_on_their_backgrounds()
    {
        foreach (var p in new[] { SnapEight.App.Theme.Light, SnapEight.App.Theme.DarkPalette })
        {
            Assert.True(Contrast(p.Text, p.Background) >= 7, "testo su sfondo");
            Assert.True(Contrast(p.Text, p.Selected) >= 7, "testo su riga selezionata");
            Assert.True(Contrast(p.Muted, p.Background) >= 4.5, "testo secondario");
            Assert.True(Contrast(p.AccentText, p.Accent) >= 3, "testo su accento");
        }
    }

    [Fact]
    public void Accent_comes_from_the_windows_palette_and_keeps_its_text_readable()
    {
        // Otto colori RGBA dal più chiaro al più scuro: sullo scuro si usa il secondo, sul chiaro il quinto
        byte[] palette = new byte[32];
        (palette[4], palette[5], palette[6]) = (0x60, 0xCD, 0xFF);
        (palette[16], palette[17], palette[18]) = (0x00, 0x5F, 0xB8);
        Assert.Equal(Color.FromArgb(0x60, 0xCD, 0xFF), SnapEight.App.Theme.AccentFromPalette(palette, dark: true));
        Assert.Equal(Color.FromArgb(0x00, 0x5F, 0xB8), SnapEight.App.Theme.AccentFromPalette(palette, dark: false));
        Assert.Null(SnapEight.App.Theme.AccentFromPalette(null, dark: true));
        Assert.Null(SnapEight.App.Theme.AccentFromPalette(new byte[10], dark: false));

        // Qualunque accento scelga l'utente, il testo sopra resta leggibile
        foreach (var accent in new[] { Color.Yellow, Color.Navy, Color.FromArgb(0xE8, 0x11, 0x23), Color.FromArgb(0x60, 0xCD, 0xFF), Color.White, Color.Black })
        {
            var p = SnapEight.App.Theme.WithAccent(SnapEight.App.Theme.DarkPalette, accent);
            Assert.Equal(accent.ToArgb(), p.Accent.ToArgb());
            Assert.True(Contrast(p.AccentText, p.Accent) >= 4.5, $"testo su accento {accent}");
        }
        Assert.Same(SnapEight.App.Theme.Light, SnapEight.App.Theme.WithAccent(SnapEight.App.Theme.Light, null));
    }

    private static double Contrast(Color a, Color b)
    {
        static double Lum(Color c)
        {
            static double Ch(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        double x = Lum(a), y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}

public class AppIconTests
{
    // Le dimensioni che usa il programma (tray a 100-200% DPI, finestre). La 256 è PNG compresso: System.Drawing.Icon
    // non la legge e ripiega sulla 128, ma serve solo a Esplora file, che la legge dall'exe con il suo lettore.
    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(48)]
    public void Embedded_icon_loads_in_the_requested_size(int size)
    {
        using var icon = SnapEight.App.TrayApp.CreateIcon(size);
        Assert.Equal(new Size(size, size), icon.Size);
    }
}
