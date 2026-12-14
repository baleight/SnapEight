using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text.Json;
using SnapEight.Editor;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class PngChunkTests
{
    private static byte[] Png(int width = 20, int height = 10)
    {
        using var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.SteelBlue);
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    [Fact]
    public void Inserted_chunk_is_read_back_and_image_still_opens()
    {
        byte[] data = [1, 2, 3, 4, 5];
        byte[] png = PngChunks.Insert(Png(), "snEd", data);
        Assert.Equal(data, PngChunks.Read(png, "snEd"));
        using var image = Image.FromStream(new MemoryStream(png));
        Assert.Equal(new Size(20, 10), image.Size);
    }

    [Fact]
    public void Inserting_again_replaces_the_chunk()
    {
        byte[] png = PngChunks.Insert(PngChunks.Insert(Png(), "snEd", [1]), "snEd", [2, 2]);
        Assert.Equal([2, 2], PngChunks.Read(png, "snEd"));
        Assert.Equal(Png().Length + 12 + 2, png.Length);
    }

    [Fact]
    public void Damaged_or_truncated_file_gives_null()
    {
        byte[] png = PngChunks.Insert(Png(), "snEd", [9, 9, 9, 9]);
        byte[] damaged = (byte[])png.Clone();
        int at = IndexOf(damaged, "snEd"u8.ToArray()) + 5;
        damaged[at] ^= 0xFF;
        Assert.Null(PngChunks.Read(damaged, "snEd"));
        Assert.Null(PngChunks.Read(png[..(png.Length / 2)], "snEd"));
        Assert.Null(PngChunks.Read(Png(), "snEd"));
        Assert.Null(PngChunks.Read([1, 2, 3], "snEd"));
    }

    private static int IndexOf(byte[] data, byte[] value)
    {
        for (int i = 0; i + value.Length <= data.Length; i++)
        {
            if (data.AsSpan(i, value.Length).SequenceEqual(value)) return i;
        }
        return -1;
    }
}

public class EditorProjectTests
{
    private static Bitmap Background()
    {
        // Metà trasparente (come la tela allargata), metà colorata
        var image = new Bitmap(100, 80, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.Transparent);
        g.FillRectangle(Brushes.Orange, 0, 0, 50, 80);
        return image;
    }

    private static List<Drawable> AllKinds(Bitmap inserted)
    {
        var arrow = new LineDrawable(true);
        arrow.SetPoints(new PointF(5, 6), new PointF(60, 70));
        var bubbleStyle = Style.DefaultFor(ToolKind.Bubble);
        bubbleStyle.Line = Color.FromArgb(255, 10, 20, 30);
        bubbleStyle.FontSize = 18;
        bubbleStyle.Bold = true;
        return
        [
            new RectDrawable { Bounds = new RectangleF(1, 2, 30, 20), Style = Style.DefaultFor(ToolKind.Rect) },
            arrow,
            new FreehandDrawable { Points = [new(1, 1), new(5, 9), new(12, 4)], Bounds = new RectangleF(1, 1, 11, 8) },
            new TextDrawable { Text = "ciao", Bounds = new RectangleF(10, 10, 60, 20), Style = Style.DefaultFor(ToolKind.Text) },
            new BubbleDrawable { Text = "fumetto", Tail = new PointF(90, 75), Bounds = new RectangleF(20, 20, 50, 30), Style = bubbleStyle },
            new StepDrawable { Pointer = new PointF(3, 4), Bounds = new RectangleF(40, 40, 30, 30) },
            new StepDrawable { Bounds = new RectangleF(70, 40, 30, 30) },
            new MagnifierDrawable { Target = new PointF(25, 25), Bounds = new RectangleF(50, 0, 40, 40) },
            new BraceDrawable { Flip = true, Bounds = new RectangleF(0, 0, 10, 60) },
            new PolylineDrawable { Points = [new(0, 0), new(10, 0), new(10, 10)], Bounds = new RectangleF(0, 0, 10, 10) },
            new HighlightDrawable { Bounds = new RectangleF(5, 5, 20, 10) },
            new ObfuscateDrawable { Bounds = new RectangleF(30, 30, 20, 10) },
            new StampDrawable(new StampRef(StampKind.Emoji, "😀")) { Bounds = new RectangleF(60, 60, 20, 20) },
            new ImageDrawable(inserted) { Bounds = new RectangleF(70, 10, 8, 6) },
            new ImageDrawable(inserted) { Bounds = new RectangleF(80, 10, 8, 6) },
        ];
    }

    [Fact]
    public void Every_kind_of_object_survives_the_round_trip()
    {
        using var background = Background();
        using var inserted = new Bitmap(8, 6);
        using (var g = Graphics.FromImage(inserted)) g.Clear(Color.Lime);
        var items = AllKinds(inserted);

        byte[] png = EditorProject.EncodePng(background, background, items, stepStart: 5);
        var loaded = EditorProject.TryRead(png);
        Assert.NotNull(loaded);
        try
        {
            Assert.Equal(5, loaded.StepStart);
            Assert.Equal(background.Size, loaded.Background.Size);
            Assert.Equal(0, loaded.Background.GetPixel(90, 40).A);
            Assert.Equal(Color.Orange.ToArgb(), loaded.Background.GetPixel(10, 40).ToArgb());
            Assert.Equal(items.Select(i => i.GetType()), loaded.Items.Select(i => i.GetType()));
            Assert.Equal(items.Select(i => i.Bounds), loaded.Items.Select(i => i.Bounds));
            Assert.Equal(items.Select(i => i.Style.ToDictionary()), loaded.Items.Select(i => i.Style.ToDictionary()));

            var arrow = Assert.IsType<LineDrawable>(loaded.Items[1]);
            Assert.True(arrow.IsArrow);
            Assert.Equal((new PointF(5, 6), new PointF(60, 70)), (arrow.Start, arrow.End));
            Assert.Equal(((FreehandDrawable)items[2]).Points, ((FreehandDrawable)loaded.Items[2]).Points);
            Assert.Equal("ciao", ((TextDrawable)loaded.Items[3]).Text);
            var bubble = (BubbleDrawable)loaded.Items[4];
            Assert.Equal(("fumetto", new PointF(90, 75)), (bubble.Text, bubble.Tail));
            Assert.Equal(new PointF(3, 4), ((StepDrawable)loaded.Items[5]).Pointer);
            Assert.Null(((StepDrawable)loaded.Items[6]).Pointer);
            Assert.Equal(new PointF(25, 25), ((MagnifierDrawable)loaded.Items[7]).Target);
            Assert.True(((BraceDrawable)loaded.Items[8]).Flip);
            Assert.Equal(3, ((PolylineDrawable)loaded.Items[9]).Points.Count);
            Assert.Equal(new StampRef(StampKind.Emoji, "😀"), ((StampDrawable)loaded.Items[12]).Stamp);

            // L'immagine inserita due volte si salva una volta e torna condivisa
            var first = (ImageDrawable)loaded.Items[13];
            var second = (ImageDrawable)loaded.Items[14];
            Assert.Same(first.Image, second.Image);
            Assert.Equal(Color.Lime.ToArgb(), first.Image.GetPixel(3, 3).ToArgb());
        }
        finally
        {
            loaded.Items.OfType<ImageDrawable>().Select(i => i.Image).Distinct().ToList().ForEach(i => i.Dispose());
            loaded.Background.Dispose();
        }
    }

    [Fact]
    public void Png_without_objects_has_no_chunk()
    {
        using var background = Background();
        byte[] png = EditorProject.EncodePng(background, background, [], 1);
        Assert.Null(PngChunks.Read(png, EditorProject.ChunkType));
        Assert.Null(EditorProject.TryRead(png));
    }

    [Fact]
    public void Saved_text_can_be_reopened_and_edited()
    {
        string path = Path.Combine(Path.GetTempPath(), $"snap8-{Guid.NewGuid():N}.png");
        try
        {
            using (var surface = new Surface(Background()))
            {
                var text = new TextDrawable { Text = "ciao", Bounds = new RectangleF(10, 10, 60, 20), Style = Style.DefaultFor(ToolKind.Text) };
                surface.Apply("", () => surface.Items.Add(text));
                using var rendered = surface.Render();
                byte[] project = EditorProject.Serialize(surface.Image, surface.Items, surface.StepStart);
                ImageWriter.Save(rendered, path, 90, project);
            }

            // Riapertura come fa AppController.OpenFile
            var loaded = EditorProject.TryRead(File.ReadAllBytes(path));
            Assert.NotNull(loaded);
            using var reopened = new Surface(loaded.Background);
            reopened.LoadItems(loaded.Items, loaded.StepStart);
            Assert.False(reopened.Modified);
            Assert.False(reopened.CanUndo);
            var item = Assert.IsType<TextDrawable>(Assert.Single(reopened.Items));
            Assert.Equal("ciao", item.Text);

            reopened.Apply("", () => ((TextDrawable)reopened.Items[0]).Text = "Ciao, come stai?");
            Assert.Equal("Ciao, come stai?", ((TextDrawable)reopened.Items[0]).Text);
            Assert.True(reopened.CanUndo);

            // Il file resta un PNG normale per gli altri programmi
            using var plain = ImageWriter.Load(path);
            Assert.Equal(new Size(100, 80), plain.Size);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unknown_objects_are_skipped_and_garbage_is_rejected()
    {
        using var background = Background();
        string backgroundPng;
        using (var stream = new MemoryStream())
        {
            background.Save(stream, ImageFormat.Png);
            backgroundPng = Convert.ToBase64String(stream.ToArray());
        }
        var data = new ProjectData
        {
            Version = 1, Width = 100, Height = 80, Background = backgroundPng,
            Items =
            [
                new ItemData { Kind = "Hologram", Bounds = [0, 0, 1, 1] },
                new ItemData { Kind = "Rect", Bounds = [1, 2, 3, 4] },
                new ItemData { Kind = "Image", Bounds = [1, 2, 3, 4], Image = 7 },
            ],
        };
        byte[] png = EditorProject.EncodePng(background, background, [], 1);

        var loaded = EditorProject.TryRead(PngChunks.Insert(png, EditorProject.ChunkType, Zip(data)));
        Assert.NotNull(loaded);
        using (loaded.Background) Assert.IsType<RectDrawable>(Assert.Single(loaded.Items));

        Assert.Null(EditorProject.TryRead(PngChunks.Insert(png, EditorProject.ChunkType, [1, 2, 3])));
        data.Width = 99;
        Assert.Null(EditorProject.TryRead(PngChunks.Insert(png, EditorProject.ChunkType, Zip(data))));
    }

    private static byte[] Zip(ProjectData data)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data, AppJsonContext.Default.ProjectData);
        using var zipped = new MemoryStream();
        using (var zip = new ZLibStream(zipped, CompressionLevel.Fastest, true)) zip.Write(json);
        return zipped.ToArray();
    }

    [Fact]
    public void Save_writes_png_next_to_files_of_other_formats()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"snap8-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string png = Path.Combine(folder, "a.png");
            Assert.Equal(png, EditorForm.EditablePath(png));
            Assert.Equal(png, EditorForm.EditablePath(Path.Combine(folder, "a.jpg")));
            File.WriteAllBytes(png, [0]);
            string other = EditorForm.EditablePath(Path.Combine(folder, "a.jpg"));
            Assert.NotEqual(png, other);
            Assert.Equal(".png", Path.GetExtension(other));
            Assert.Equal(folder, Path.GetDirectoryName(other));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

public class ClipboardDibTests
{
    [Fact]
    public void DibV5_keeps_alpha_and_paints_transparent_pixels_white()
    {
        using var image = new Bitmap(2, 2, PixelFormat.Format32bppArgb);
        image.SetPixel(0, 0, Color.Transparent);                 // in alto a sinistra
        image.SetPixel(1, 0, Color.FromArgb(255, 200, 10, 20));  // in alto a destra
        image.SetPixel(0, 1, Color.FromArgb(128, 0, 0, 255));    // in basso a sinistra, semitrasparente
        image.SetPixel(1, 1, Color.FromArgb(255, 0, 255, 0));

        byte[] dib = ImageWriter.BuildDibV5(image);
        var h = dib.AsSpan();
        Assert.Equal(ImageWriter.DibV5HeaderSize + 16, dib.Length);
        Assert.Equal(124, BinaryPrimitives.ReadInt32LittleEndian(h));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(h[4..]));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(h[8..]));
        Assert.Equal(32, BinaryPrimitives.ReadInt16LittleEndian(h[14..]));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(h[16..]));
        Assert.Equal(0xFF000000u, BinaryPrimitives.ReadUInt32LittleEndian(h[52..]));

        // Righe dal basso: prima la riga in basso, poi quella in alto. Pixel BGRA.
        var pixels = dib.AsSpan(ImageWriter.DibV5HeaderSize);
        Assert.Equal(new byte[] { 255, 0, 0, 128 }, pixels[0..4].ToArray());
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, pixels[4..8].ToArray());
        Assert.Equal(new byte[] { 255, 255, 255, 0 }, pixels[8..12].ToArray());
        Assert.Equal(new byte[] { 20, 10, 200, 255 }, pixels[12..16].ToArray());
    }
}

public class PendingInsertTests
{
    private static Surface NewSurface() => new(new Bitmap(200, 150));

    private static RectDrawable Insert(Surface surface)
    {
        var rect = new RectDrawable { Bounds = new RectangleF(20, 20, 50, 40), Style = Style.DefaultFor(ToolKind.Rect) };
        surface.Apply("", () =>
        {
            surface.Items.Add(rect);
            surface.Selection.Clear();
            surface.Selection.Add(rect);
        });
        return rect;
    }

    [Fact]
    public void Inserted_object_waits_for_confirmation_and_check_keeps_it()
    {
        using var surface = NewSurface();
        var rect = Insert(surface);
        Assert.Equal([rect], surface.Pending);

        surface.ConfirmPending();
        Assert.Null(surface.Pending);
        Assert.Empty(surface.Selection);
        Assert.Same(rect, Assert.Single(surface.Items));
    }

    [Fact]
    public void Cross_removes_the_object_and_undo_brings_it_back()
    {
        using var surface = NewSurface();
        Insert(surface);
        surface.CancelPending();
        Assert.Empty(surface.Items);
        Assert.Null(surface.Pending);

        surface.Undo();
        Assert.Single(surface.Items);
        Assert.Null(surface.Pending);
    }

    [Fact]
    public void Selecting_something_else_or_moving_keeps_the_rules()
    {
        using var surface = NewSurface();
        var rect = Insert(surface);
        surface.Nudge(5, 0);
        Assert.Equal([rect], surface.Pending);   // spostato ma ancora da confermare

        surface.SelectItems([]);
        Assert.Null(surface.Pending);
        surface.SelectItems([rect]);
        Assert.Null(surface.Pending);            // riselezionato più tardi: già confermato
    }

    [Fact]
    public void Change_counter_advances_with_every_modification()
    {
        using var surface = NewSurface();
        int start = surface.ChangeCount;
        Insert(surface);
        Assert.True(surface.Modified);
        Assert.Equal(start + 1, surface.ChangeCount);
        surface.Modified = false;
        Assert.Equal(start + 1, surface.ChangeCount);
        surface.Nudge(1, 1);
        Assert.Equal(start + 2, surface.ChangeCount);
    }
}
