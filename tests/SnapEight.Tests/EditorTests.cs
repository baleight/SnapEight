using System.Drawing;
using SnapEight.Editor;
using SnapEight.Ocr;

namespace SnapEight.Tests;

public class EditorTests
{
    private static Surface NewSurface(int width = 200, int height = 100)
    {
        var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
        return new Surface(image);
    }

    private static RectDrawable AddRect(Surface surface, float x, float y, float w, float h)
    {
        var rect = new RectDrawable { Bounds = new RectangleF(x, y, w, h) };
        surface.Apply("", () =>
        {
            surface.Items.Add(rect);
            surface.Selection.Clear();
            surface.Selection.Add(rect);
        });
        return rect;
    }

    [Fact]
    public void Undo_and_redo_restore_items_and_selection()
    {
        using var surface = NewSurface();
        AddRect(surface, 10, 10, 50, 20);
        AddRect(surface, 60, 40, 30, 30);
        Assert.Equal(2, surface.Items.Count);

        surface.Undo();
        Assert.Single(surface.Items);
        Assert.Equal(new RectangleF(10, 10, 50, 20), surface.Items[0].Bounds);
        Assert.Single(surface.Selection);

        surface.Undo();
        Assert.Empty(surface.Items);
        Assert.False(surface.CanUndo);

        surface.Redo();
        surface.Redo();
        Assert.Equal(2, surface.Items.Count);
        Assert.False(surface.CanRedo);
    }

    [Fact]
    public void Consecutive_nudges_merge_into_one_undo_step()
    {
        using var surface = NewSurface();
        AddRect(surface, 10, 10, 50, 20);
        surface.Nudge(1, 0);
        surface.Nudge(1, 0);
        surface.Nudge(0, 5);
        Assert.Equal(new RectangleF(12, 15, 50, 20), surface.Items[0].Bounds);

        surface.Undo();
        Assert.Equal(new RectangleF(10, 10, 50, 20), surface.Items[0].Bounds);
        surface.Undo();
        Assert.Empty(surface.Items);
    }

    [Fact]
    public void A_new_edit_clears_the_redo_stack()
    {
        using var surface = NewSurface();
        AddRect(surface, 10, 10, 50, 20);
        surface.Undo();
        AddRect(surface, 1, 1, 5, 5);
        Assert.False(surface.CanRedo);
    }

    [Fact]
    public void Style_change_applies_to_selection_and_becomes_tool_default()
    {
        using var surface = NewSurface();
        var rect = AddRect(surface, 10, 10, 50, 20);
        surface.ChangeStyle("line", s => s.Line = Color.Blue);
        Assert.Equal(Color.Blue.ToArgb(), surface.Items[0].Style.Line.ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), surface.ToolStyles[ToolKind.Rect].Line.ToArgb());
        surface.Undo();
        Assert.Equal(Color.Red.ToArgb(), surface.Items[0].Style.Line.ToArgb());
        Assert.NotNull(rect);
    }

    [Fact]
    public void Reorder_moves_selection_in_z_order()
    {
        using var surface = NewSurface();
        var a = AddRect(surface, 0, 0, 10, 10);
        var b = AddRect(surface, 20, 0, 10, 10);
        var c = AddRect(surface, 40, 0, 10, 10);
        surface.SelectItems([a]);
        surface.Reorder(1);
        Assert.Equal([b, a, c], surface.Items);
        surface.Reorder(int.MaxValue);
        Assert.Equal([b, c, a], surface.Items);
        surface.Reorder(int.MinValue);
        Assert.Equal([a, b, c], surface.Items);
    }

    [Fact]
    public void Rotate_maps_objects_with_the_image_and_undo_brings_back_the_bitmap()
    {
        using var surface = NewSurface(200, 100);
        AddRect(surface, 10, 20, 50, 30);
        var original = surface.Image;

        surface.RotateImage(clockwise: true);
        Assert.Equal(new Size(100, 200), surface.Image.Size);
        // In senso orario (x, y) diventa (altezza - y, x)
        Assert.Equal(new RectangleF(50, 10, 30, 50), surface.Items[0].Bounds);

        surface.Undo();
        Assert.Same(original, surface.Image);
        Assert.Equal(new RectangleF(10, 20, 50, 30), surface.Items[0].Bounds);
    }

    [Fact]
    public void Resize_and_border_move_objects()
    {
        using var surface = NewSurface(200, 100);
        AddRect(surface, 10, 20, 50, 30);
        surface.ResizeImage(400, 200);
        Assert.Equal(new RectangleF(20, 40, 100, 60), surface.Items[0].Bounds);
        surface.AddBorder(5, Color.Black);
        Assert.Equal(new Size(410, 210), surface.Image.Size);
        Assert.Equal(new RectangleF(25, 45, 100, 60), surface.Items[0].Bounds);
        Assert.Equal(Color.Black.ToArgb(), surface.Image.GetPixel(2, 2).ToArgb());
    }

    [Fact]
    public void Render_draws_objects_and_numbers_steps_in_order()
    {
        using var surface = NewSurface(100, 100);
        var rect = AddRect(surface, 20, 20, 40, 40);
        surface.ChangeStyle("fill", s => s.Fill = Color.Blue);
        surface.Apply("", () =>
        {
            surface.Items.Add(new StepDrawable { Bounds = new RectangleF(0, 0, 30, 30), Style = Style.DefaultFor(ToolKind.Step) });
            surface.Items.Add(new StepDrawable { Bounds = new RectangleF(60, 60, 30, 30), Style = Style.DefaultFor(ToolKind.Step) });
        });
        Assert.Equal(3, surface.NextStepNumber);

        using var rendered = surface.Render();
        Assert.Equal(Color.Blue.ToArgb(), rendered.GetPixel(40, 40).ToArgb());
        Assert.Equal(Color.White.ToArgb(), rendered.GetPixel(95, 5).ToArgb());
        Assert.NotNull(rect);
    }

    [Fact]
    public void Pixelate_hides_detail_and_keeps_size()
    {
        using var image = new Bitmap(40, 40);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            for (int x = 0; x < 40; x += 2) g.FillRectangle(Brushes.Black, x, 0, 1, 40);
        }
        using var result = ImageOps.Pixelate(image, new Rectangle(0, 0, 40, 40), 10);
        Assert.Equal(new Size(40, 40), result.Size);
        var pixel = result.GetPixel(15, 15);
        // Righe bianche e nere alternate diventano un grigio uniforme dentro ogni blocco
        Assert.InRange(pixel.R, 90, 170);
        Assert.Equal(pixel, result.GetPixel(12, 18));
    }

    [Theory]
    [InlineData(4, 150, 130, 150, 130)]   // angolo in basso a destra
    [InlineData(0, 20, 30, 80, 70)]       // angolo in alto a sinistra
    [InlineData(3, 160, 0, 150, 50)]      // lato destro: l'altezza non cambia
    public void ResizeBox_moves_only_the_dragged_side(int handle, float px, float py, float width, float height)
    {
        var start = new RectangleF(10, 10, 90, 90);
        if (handle == 3) start = new RectangleF(10, 10, 90, 50);
        var result = Geometry.ResizeBox(start, handle, new PointF(px, py), false, false);
        if (handle == 4) Assert.Equal(new RectangleF(10, 10, 140, 120), result);
        else Assert.Equal(new SizeF(width, height), result.Size);
    }

    [Fact]
    public void ResizeBox_with_shift_keeps_proportions()
    {
        var result = Geometry.ResizeBox(new RectangleF(0, 0, 100, 50), 4, new PointF(200, 60), keepRatio: true, fromCenter: false);
        Assert.Equal(2f, result.Width / result.Height, 3);
    }

    [Fact]
    public void SnapAngle_rounds_to_15_degrees()
    {
        var snapped = Geometry.SnapAngle(new PointF(0, 0), new PointF(100, 4));
        Assert.Equal(0f, snapped.Y, 2);
        Assert.InRange(snapped.X, 99.9f, 100.2f);
    }

    [Fact]
    public void Style_round_trips_through_settings_dictionary()
    {
        var style = Style.DefaultFor(ToolKind.Bubble);
        style.Fill = Color.FromArgb(128, 1, 2, 3);
        style.Arrows = ArrowHeads.Both;
        var loaded = Style.FromDictionary(ToolKind.Rect, style.ToDictionary());
        Assert.Equal(style.Fill.ToArgb(), loaded.Fill.ToArgb());
        Assert.Equal(20f, loaded.FontSize);
        Assert.True(loaded.Bold);
        Assert.Equal(ArrowHeads.Both, loaded.Arrows);
    }

    [Fact]
    public async Task Ocr_reads_text_drawn_on_an_image()
    {
        // Senza una lingua OCR installata in Windows non c'è nulla da provare
        if (WindowsOcr.AvailableLanguages().Count == 0) return;

        using var image = new Bitmap(420, 60);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            using var font = new Font("Segoe UI", 16f, GraphicsUnit.Pixel);
            g.DrawString("Codice cliente 48213 Modena", font, Brushes.Black, 10, 18);
        }
        string text = await WindowsOcr.RecognizeAsync(image, null);
        Assert.Contains("48213", text);
        Assert.Contains("Modena", text);
    }

    [Fact]
    public async Task Ocr_keeps_left_and_right_text_on_the_same_line()
    {
        if (WindowsOcr.AvailableLanguages().Count == 0) return;

        using var image = new Bitmap(900, 120);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            using var font = new Font("Segoe UI", 16f, GraphicsUnit.Pixel);
            g.DrawString("Codice cliente", font, Brushes.Black, 10, 20);
            g.DrawString("48213", font, Brushes.Black, 760, 20);
            g.DrawString("Sede operativa", font, Brushes.Black, 10, 70);
            g.DrawString("Modena", font, Brushes.Black, 760, 70);
        }
        string text = await WindowsOcr.RecognizeAsync(image, null);
        var lines = text.Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.Equal("Codice cliente\t48213", lines[0]);
        Assert.Equal("Sede operativa\tModena", lines[1]);
    }

    private static OcrLineBox Piece(string text, float x, float y, float height = 12)
    {
        var words = new List<OcrWordBox>();
        foreach (string word in text.Split(' '))
        {
            words.Add(new OcrWordBox(word, new RectangleF(x, y, word.Length * 7, height)));
            x += word.Length * 7 + 5;
        }
        return new OcrLineBox(words);
    }

    [Fact]
    public void OcrLayout_joins_pieces_at_the_same_height_left_to_right()
    {
        // Il motore restituisce prima tutta la colonna sinistra e poi la destra, con le righe un po' sfalsate
        var rows = OcrLayout.MergeRows([
            Piece("Codice cliente", 10, 10), Piece("Sede", 10, 30), Piece("Note", 10, 50),
            Piece("Modena", 300, 32), Piece("48213", 300, 11),
        ]);
        Assert.Equal("Codice cliente\t48213" + Environment.NewLine + "Sede\tModena" + Environment.NewLine + "Note", OcrLayout.Text(rows));
        Assert.False(rows[0].Words[1].AfterGap);
        Assert.True(rows[0].Words[2].AfterGap);
    }

    [Fact]
    public void OcrLayout_keeps_stacked_and_differently_sized_text_apart()
    {
        // Righe fitte che si toccano in verticale restano righe; un titolo alto non si unisce al testo piccolo accanto
        var rows = OcrLayout.MergeRows([
            Piece("prima riga", 10, 10), Piece("seconda riga", 10, 19),
            Piece("TITOLO", 300, 100, 40), Piece("sopra", 500, 102), Piece("sotto", 500, 124),
        ]);
        Assert.Equal(5, rows.Count);
        Assert.DoesNotContain("\t", OcrLayout.Text(rows));
    }

    [Fact]
    public void TextLayer_copies_columns_with_a_tab()
    {
        var layer = new TextLayer(OcrLayout.MergeRows([Piece("Totale", 10, 10), Piece("12,50", 300, 10)]));
        Assert.Equal("Totale\t12,50", layer.TextToCopy);
        layer.SelectLine(1);
        Assert.Equal("Totale\t12,50", layer.SelectedText);
    }

    [Fact]
    public void Ocr_prepare_pads_tiny_images_and_shrinks_huge_ones()
    {
        using var tiny = new Bitmap(30, 12);
        using var prepared = WindowsOcr.Prepare(tiny, 10000);
        Assert.True(prepared.Width >= 160 && prepared.Height >= 160);

        using var huge = new Bitmap(6000, 100);
        using var shrunk = WindowsOcr.Prepare(huge, 3000);
        Assert.True(shrunk.Width <= 3000);
    }

    private static TextLayer SampleLayer() => new(
    [
        new OcrLineBox([new OcrWordBox("Codice", new RectangleF(10, 10, 40, 12)), new OcrWordBox("cliente", new RectangleF(55, 10, 40, 12))]),
        new OcrLineBox([new OcrWordBox("48213", new RectangleF(10, 30, 35, 12))]),
    ]);

    [Fact]
    public void TextLayer_copies_everything_when_nothing_is_selected()
    {
        var layer = SampleLayer();
        Assert.Equal("Codice cliente" + Environment.NewLine + "48213", layer.TextToCopy);
    }

    [Fact]
    public void TextLayer_selects_a_range_in_either_direction()
    {
        var layer = SampleLayer();
        layer.SelectRange(2, 1);
        Assert.Equal("cliente" + Environment.NewLine + "48213", layer.SelectedText);
        Assert.False(layer.IsSelected(0));
    }

    [Fact]
    public void TextLayer_hit_test_and_nearest()
    {
        var layer = SampleLayer();
        Assert.Equal(1, layer.HitTest(new PointF(70, 15)));
        Assert.Equal(-1, layer.HitTest(new PointF(150, 100)));
        Assert.Equal(2, layer.Nearest(new PointF(20, 100)));
    }

    [Fact]
    public void TextLayer_selects_a_whole_line()
    {
        var layer = SampleLayer();
        layer.SelectLine(1);
        Assert.Equal("Codice cliente", layer.SelectedText);
    }

    [Fact]
    public void Ocr_prepare_reports_scale_and_padding_to_map_back()
    {
        using var tiny = new Bitmap(30, 12);
        using var prepared = WindowsOcr.Prepare(tiny, 10000, out double scale, out int padX, out int padY);
        Assert.Equal(2d, scale);
        // L'immagine preparata è l'originale scalata più il margine su ogni lato: da qui si riportano i rettangoli dell'OCR
        Assert.Equal((int)(30 * scale) + padX * 2, prepared.Width);
        Assert.Equal((int)(12 * scale) + padY * 2, prepared.Height);
    }
}
