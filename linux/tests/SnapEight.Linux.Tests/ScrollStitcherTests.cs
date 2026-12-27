using SnapEight.Capture;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SnapEight.Capture.Scroll;
using SnapEight.Native;

namespace SnapEight.Tests;

/// <summary>Bitmap sintetiche per provare la cucitura senza schermo.</summary>
internal static class Synthetic
{
    public const int W = 300, H = 400, S = 24;
    private static readonly int White = Color.White.ToArgb();

    /// <summary>Righe casuali e distinte; ogni 37 righe un tratto di 6 righe bianche.</summary>
    public static Bitmap Document(int width, int height, int seed)
    {
        var random = new Random(seed);
        var pixels = new int[width * height];
        for (int y = 0; y < height; y++)
        {
            bool blank = y % 37 >= 31;
            for (int x = 0; x < width; x++)
            {
                pixels[y * width + x] = blank ? White : unchecked((int)0xFF000000) | random.Next(0x1000000);
            }
        }
        return FromPixels(pixels, width, height);
    }

    /// <summary>Documento in cui le righe si ripetono ogni <paramref name="period"/> righe.</summary>
    public static Bitmap Repeating(int width, int height, int period, int seed)
    {
        using var motif = Document(width, period, seed);
        var source = Pixels(motif);
        var pixels = new int[width * height];
        for (int y = 0; y < height; y++) Array.Copy(source, (y % period) * width, pixels, y * width, width);
        return FromPixels(pixels, width, height);
    }

    public static Bitmap Uniform(int width, int height, Color color)
    {
        var pixels = new int[width * height];
        Array.Fill(pixels, color.ToArgb());
        return FromPixels(pixels, width, height);
    }

    public static Bitmap View(Bitmap doc, int top, int height) =>
        doc.Clone(new Rectangle(0, top, doc.Width, height), PixelFormat.Format32bppArgb);

    public static Bitmap FromPixels(int[] pixels, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < height; y++) Marshal.Copy(pixels, y * width, data.Scan0 + y * data.Stride, width);
        bitmap.UnlockBits(data);
        return bitmap;
    }

    public static int[] Pixels(Bitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        var pixels = new int[width * height];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
        bitmap.UnlockBits(data);
        return pixels;
    }

    public static void AssertSamePixels(Bitmap expected, Bitmap actual)
    {
        Assert.Equal(expected.Size, actual.Size);
        var a = Pixels(expected);
        var b = Pixels(actual);
        int first = -1;
        for (int i = 0; i < a.Length && first < 0; i++) if (a[i] != b[i]) first = i;
        Assert.True(first < 0, $"Primo pixel diverso alla riga {first / expected.Width}, colonna {first % expected.Width}");
    }

    /// <summary>Incolla le bitmap una sotto l'altra.</summary>
    public static Bitmap Stack(params Bitmap[] parts)
    {
        var result = new Bitmap(parts[0].Width, parts.Sum(p => p.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        int y = 0;
        foreach (var part in parts)
        {
            g.DrawImageUnscaled(part, 0, y);
            y += part.Height;
        }
        return result;
    }

    /// <summary>Simula una barra di scorrimento: striscia grigia a destra con il cursore scuro alto 60 a <paramref name="thumbY"/>.</summary>
    public static Bitmap WithThumb(Bitmap view, int thumbY)
    {
        var result = view.Clone(new Rectangle(Point.Empty, view.Size), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.FillRectangle(Brushes.LightGray, view.Width - S, 0, S, view.Height);
        g.FillRectangle(Brushes.DimGray, view.Width - S, thumbY, S, 60);
        return result;
    }

    /// <summary>Fa scorrere la finestra sul documento con i passi dati; restituisce le risposte di Add.</summary>
    public static List<StitchStep> Scroll(ScrollStitcher stitcher, Bitmap doc, IEnumerable<int> steps, int height = H)
    {
        var results = new List<StitchStep>();
        int top = 0, expected = 0;
        foreach (int step in steps)
        {
            top += step;
            using var view = View(doc, top, height);
            results.Add(stitcher.Add(view, expected));
            expected = step;
        }
        return results;
    }
}

public class ScrollStitcherTests
{
    private const int W = Synthetic.W, H = Synthetic.H, S = Synthetic.S;

    private static ScrollStitcher Start(Bitmap doc, int maxHeight = 30000, int height = H)
    {
        using var first = Synthetic.View(doc, 0, height);
        return new ScrollStitcher(first, maxHeight, S);
    }

    [Fact]
    public void Regular_steps_rebuild_the_document_exactly()
    {
        using var doc = Synthetic.Document(W, 2000, 1);
        using var stitcher = Start(doc);
        var steps = Enumerable.Repeat(250, 1600 / 250).ToList();
        steps.Add(1600 - steps.Sum());

        var results = Synthetic.Scroll(stitcher, doc, steps);

        Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Theory, InlineData(1), InlineData(7), InlineData(333), InlineData(368)]
    public void Any_step_up_to_the_minimum_overlap_works(int step)
    {
        using var doc = Synthetic.Document(W, H + 5 * step, 2);
        using var stitcher = Start(doc);

        var results = Synthetic.Scroll(stitcher, doc, Enumerable.Repeat(step, 5));

        Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Variable_steps_rebuild_the_document_exactly()
    {
        int[] steps = [120, 300, 17, 250];
        using var doc = Synthetic.Document(W, H + steps.Sum(), 3);
        using var stitcher = Start(doc);

        var results = Synthetic.Scroll(stitcher, doc, steps);

        Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Shorter_last_step_duplicates_nothing()
    {
        using var doc = Synthetic.Document(W, 1000, 4);
        using var stitcher = Start(doc);

        var results = Synthetic.Scroll(stitcher, doc, [300, 300, 0]);

        Assert.Equal([StitchStep.Appended, StitchStep.Appended, StitchStep.NoChange], results);
        Assert.Equal(1000, stitcher.Height);
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Repetitive_rows_use_the_expected_shift()
    {
        // Periodo 60: 200 non ne è multiplo, quindi il fotogramma cambia, ma d = 20, 80, 140, 200, 260, 320 sono alla pari
        using var doc = Synthetic.Repeating(W, H + 200, 60, 5);
        using var stitcher = Start(doc);
        using var view = Synthetic.View(doc, 200, H);

        Assert.Equal(StitchStep.Appended, stitcher.Add(view, 200));
        Assert.Equal(200, stitcher.LastShift);
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Identical_frame_is_NoChange()
    {
        using var doc = Synthetic.Document(W, H, 6);
        using var stitcher = Start(doc);
        using var same = Synthetic.View(doc, 0, H);

        Assert.Equal(StitchStep.NoChange, stitcher.Add(same, 0));
        Assert.Equal(H, stitcher.Height);
    }

    [Fact]
    public void Unrelated_frame_is_NoMatch()
    {
        using var doc = Synthetic.Document(W, H, 7);
        using var other = Synthetic.Document(W, H, 70);
        using var stitcher = Start(doc);

        Assert.Equal(StitchStep.NoMatch, stitcher.Add(other, 0));
        Assert.Equal(H, stitcher.Height);
    }

    [Fact]
    public void Uniform_frames_are_NoChange()
    {
        using var first = Synthetic.Uniform(W, H, Color.White);
        using var second = Synthetic.Uniform(W, H, Color.White);
        using var stitcher = new ScrollStitcher(first, 30000, S);

        Assert.Equal(StitchStep.NoChange, stitcher.Add(second, 0));
    }

    [Fact]
    public void Tiny_frames_are_NoMatch_without_throwing()
    {
        using var doc = Synthetic.Document(W, 50, 8);
        using var stitcher = Start(doc, height: 40);
        using var view = Synthetic.View(doc, 10, 40);

        Assert.Equal(StitchStep.NoMatch, stitcher.Add(view, 0));
        using var image = stitcher.Compose();
        Assert.Equal(40, image.Height);
    }

    [Fact]
    public void Limit_cuts_exactly_at_max_height()
    {
        using var doc = Synthetic.Document(W, 2000, 9);
        using var stitcher = Start(doc, maxHeight: 1000);

        var results = Synthetic.Scroll(stitcher, doc, [250, 250, 250]);

        Assert.Equal([StitchStep.Appended, StitchStep.Appended, StitchStep.LimitReached], results);
        Assert.Equal(1000, stitcher.Height);
        using var image = stitcher.Compose();
        using var expected = Synthetic.View(doc, 0, 1000);
        Synthetic.AssertSamePixels(expected, image);
    }

    [Fact]
    public void Fixed_header_and_footer_appear_once()
    {
        const int central = H - 40 - 30;
        using var header = Synthetic.Document(W, 40, 20);
        using var footer = Synthetic.Document(W, 30, 21);
        using var doc = Synthetic.Document(W, central + 600, 22);
        Bitmap Frame(int top)
        {
            using var view = Synthetic.View(doc, top, central);
            return Synthetic.Stack(header, view, footer);
        }

        using var first = Frame(0);
        using var stitcher = new ScrollStitcher(first, 30000, S);
        foreach (int top in new[] { 200, 400, 600 })
        {
            using var frame = Frame(top);
            Assert.Equal(StitchStep.Appended, stitcher.Add(frame, 200));
        }

        Assert.Equal(central, stitcher.CentralHeight);
        using var image = stitcher.Compose();
        using var expected = Synthetic.Stack(header, doc, footer);
        Synthetic.AssertSamePixels(expected, image);
    }

    [Fact]
    public void Blank_rows_at_the_bottom_are_not_taken_for_a_footer()
    {
        using var doc = Synthetic.Document(W, H + 400, 23);
        using (var g = Graphics.FromImage(doc))
        {
            g.FillRectangle(Brushes.White, 0, 380, W, 20);
            g.FillRectangle(Brushes.White, 0, 580, W, 20);
        }
        using var stitcher = Start(doc);

        var results = Synthetic.Scroll(stitcher, doc, [200, 200]);

        Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
        Assert.Equal(H, stitcher.CentralHeight);
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Scrollbar_strip_is_matched_around_and_cut()
    {
        using var doc = Synthetic.Document(W, H + 1000, 24);
        Bitmap Frame(int step)
        {
            using var view = Synthetic.View(doc, step * 250, H);
            return Synthetic.WithThumb(view, step * 40);
        }

        using var first = Frame(0);
        using var stitcher = new ScrollStitcher(first, 30000, S);
        for (int step = 1; step <= 4; step++)
        {
            using var frame = Frame(step);
            Assert.Equal(StitchStep.Appended, stitcher.Add(frame, 250));
        }

        using var image = stitcher.Compose();
        Assert.Equal(W - S, image.Width);
        using var expected = doc.Clone(new Rectangle(0, 0, W - S, doc.Height), PixelFormat.Format32bppArgb);
        Synthetic.AssertSamePixels(expected, image);
    }

    [Fact]
    public void Strip_without_a_scrollbar_is_kept()
    {
        using var doc = Synthetic.Document(W, H + 500, 25);
        using var stitcher = Start(doc);

        Synthetic.Scroll(stitcher, doc, [250, 250]);

        using var image = stitcher.Compose();
        Assert.Equal(W, image.Width);
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Bands_leaving_less_than_64_central_rows_are_ignored()
    {
        using var header = Synthetic.Document(W, 200, 26);
        using var footer = Synthetic.Document(W, 150, 27);
        using var doc = Synthetic.Document(W, 50 + 20, 28);
        using var view0 = Synthetic.View(doc, 0, 50);
        using var view1 = Synthetic.View(doc, 20, 50);
        using var first = Synthetic.Stack(header, view0, footer);
        using var second = Synthetic.Stack(header, view1, footer);
        using var stitcher = new ScrollStitcher(first, 30000, S);

        stitcher.Add(second, 0);

        Assert.Equal(H, stitcher.CentralHeight);
    }

    [Fact]
    public void Change_without_scrolling_does_not_lock_the_bands()
    {
        // Evidenziazione al passaggio del mouse: cambiano le righe 150–249, ma il contenuto non scorre
        using var doc = Synthetic.Document(W, H + 200, 30);
        using var stitcher = Start(doc);
        using var hovered = Synthetic.View(doc, 0, H);
        using (var g = Graphics.FromImage(hovered)) g.FillRectangle(Brushes.LightYellow, 0, 150, W, 100);

        Assert.Equal(StitchStep.NoChange, stitcher.Add(hovered, 0));
        using var scrolled = Synthetic.View(doc, 200, H);
        Assert.Equal(StitchStep.Appended, stitcher.Add(scrolled, 0));

        Assert.Equal(H, stitcher.CentralHeight);
        using var image = stitcher.Compose();
        Synthetic.AssertSamePixels(doc, image);
    }

    [Fact]
    public void Ambiguous_first_step_on_periodic_content_is_NoMatch()
    {
        using var doc = Synthetic.Repeating(W, H + 200, 60, 31);
        using var stitcher = Start(doc);
        using var view = Synthetic.View(doc, 200, H);

        Assert.Equal(StitchStep.NoMatch, stitcher.Add(view, 0));
        Assert.Equal(H, stitcher.Height);
    }

    [Fact]
    public void Same_detects_one_different_pixel()
    {
        using var a = Synthetic.Document(W, 100, 10);
        using var b = Synthetic.Document(W, 100, 10);
        Assert.True(ScrollStitcher.Same(a, b));

        b.SetPixel(123, 45, Color.FromArgb(255, 1, 2, 3));
        Assert.False(ScrollStitcher.Same(a, b));
    }
}

public class ScrollCaptureTests
{
    [Theory]
    [InlineData(100, 900, 6)]
    [InlineData(100, 120, 1)]
    [InlineData(0, 900, 1)]
    [InlineData(-40, 900, 1)]
    public void Notches_cover_two_thirds_of_the_central_zone(int perNotch, int central, int expected)
    {
        Assert.Equal(expected, ScrollCapture.NotchesFor(perNotch, central));
    }

    [Theory]
    [InlineData(100, 1, 900, 2)]    // passo misurato 100 px: servirebbero 6 scatti, ma al massimo si raddoppia
    [InlineData(600, 6, 900, 6)]    // 100 px a scatto: 6 scatti
    [InlineData(1, 6, 900, 1)]      // passo parziale (1 px in 6 scatti): passo ignoto, si torna a 1 scatto e si rimisura
    [InlineData(0, 4, 900, 1)]
    [InlineData(500, 1, 900, 1)]    // 500 px a scatto: basta 1 scatto
    public void Next_notches_grow_at_most_twofold(int lastShift, int sent, int central, int expected)
    {
        Assert.Equal(expected, ScrollCapture.NextNotches(lastShift, sent, central));
    }
}

/// <summary>Pagine vere: video, pulsanti e barre laterali che non scorrono col resto.</summary>
public class ScrollStitcherNoiseTests
{
    private static readonly SolidBrush Green = new(Color.Green), Gray = new(Color.Gray), Navy = new(Color.Navy);
    private const int W = 640, H = 400, S = 24, Step = 240;

    /// <summary>Fotogrammi del documento a passi di <see cref="Step"/>; <paramref name="paint"/> disegna sopra ciò che non è contenuto.</summary>
    private static (Bitmap Image, List<StitchStep> Results) Run(Bitmap doc, Action<Graphics, int> paint, int count, bool reliable = false, int error = 0)
    {
        Bitmap Frame(int i)
        {
            var view = Synthetic.View(doc, i * Step, H);
            using var g = Graphics.FromImage(view);
            paint(g, i);
            return view;
        }

        using var first = Frame(0);
        using var stitcher = new ScrollStitcher(first, 30000, S);
        var results = new List<StitchStep>();
        for (int i = 1; i <= count; i++)
        {
            using var frame = Frame(i);
            results.Add(stitcher.Add(frame, reliable ? Step + error : 0, reliable));
        }
        return (stitcher.Compose(), results);
    }

    private static void DrawNoise(Graphics g, Rectangle area, int seed)
    {
        using var noise = Synthetic.Document(area.Width, area.Height, 1000 + seed);
        g.DrawImageUnscaled(noise, area.X, area.Y);
    }

    [Fact]
    public void Video_that_scrolls_with_the_page_does_not_break_the_seam()
    {
        using var doc = Synthetic.Document(W, H + 4 * Step, 40);
        // Un video largo mezza pagina, alto 300, fermo nel documento ma sempre diverso
        var (image, results) = Run(doc, (g, i) => DrawNoise(g, new Rectangle(0, 100 - i * Step, 320, 300), i), 4);

        using (image)
        {
            Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
            Assert.Equal(doc.Height, image.Height);
            var right = new Rectangle(320, 0, W - 320, doc.Height);
            using var expected = doc.Clone(right, PixelFormat.Format32bppArgb);
            using var actual = image.Clone(right, PixelFormat.Format32bppArgb);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Theory, InlineData(0), InlineData(8), InlineData(-8)]
    public void Declared_shift_is_corrected_by_the_pixels(int error)
    {
        using var doc = Synthetic.Document(W, H + 3 * Step, 41);
        var (image, results) = Run(doc, (_, _) => { }, 3, reliable: true, error);

        using (image)
        {
            Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
            Synthetic.AssertSamePixels(doc, image);
        }
    }

    [Fact]
    public void Declared_shift_is_enough_when_a_video_fills_the_area()
    {
        using var doc = Synthetic.Document(W, H + 2 * Step, 42);
        var (image, results) = Run(doc, (g, i) => DrawNoise(g, new Rectangle(0, 0, W, H), i), 2, reliable: true);

        using (image)
        {
            Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
            Assert.Equal(doc.Height, image.Height);
        }
    }

    [Fact]
    public void Shadow_of_a_fixed_bar_does_not_mark_the_seams()
    {
        using var doc = Synthetic.Document(W, H - 60 + 3 * Step, 47);
        using var tall = Synthetic.Stack(doc, doc);
        void Bar(Graphics g, int _)
        {
            using var shadow = new SolidBrush(Color.FromArgb(60, Color.Black));
            g.FillRectangle(shadow, 0, H - 70, W - S, 10);
            g.FillRectangle(Brushes.White, 0, H - 60, W, 60);
            g.FillRectangle(Brushes.Black, 20, H - 60, W - 60, 50);
        }
        var (image, _) = Run(tall, Bar, 3);

        using (image)
        {
            using var expected = Synthetic.View(doc, 0, 3 * Step + H - 80);
            using var actual = Synthetic.View(image, 0, 3 * Step + H - 80);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Fact]
    public void Floating_button_is_kept_only_at_the_end()
    {
        using var doc = Synthetic.Document(W, H + 4 * Step, 43);
        var button = new Rectangle(20, H - 60, 45, 45);
        var (image, _) = Run(doc, (g, _) => DrawNoise(g, button, 0), 4);

        using (image)
        {
            // Tutto tranne l'ultimo fotogramma, dove il pulsante copre davvero il contenuto
            int clean = 4 * Step + 200;
            using var expected = Synthetic.View(doc, 0, clean);
            using var actual = Synthetic.View(image, 0, clean);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Fact]
    public void Floating_button_on_a_blank_margin_is_removed_too()
    {
        // Margine bianco con qualche immagine: sopra e sotto il pulsante lo sfondo è uguale in tutti i fotogrammi
        using var doc = Synthetic.Document(W, H + 4 * Step, 45);
        using (var g = Graphics.FromImage(doc))
        {
            g.FillRectangle(Brushes.White, 0, 0, 100, doc.Height);
            for (int y = 60; y < doc.Height; y += 330) g.FillRectangle(Green, 0, y, 100, 50);
        }
        var (image, _) = Run(doc, (g, _) => g.FillEllipse(Brushes.Red, 20, H - 60, 45, 45), 4);

        using (image)
        {
            int clean = 4 * Step + 200;
            using var expected = Synthetic.View(doc, 0, clean);
            using var actual = Synthetic.View(image, 0, clean);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Fact]
    public void Fixed_header_and_button_on_the_same_margin_are_not_a_sidebar()
    {
        using var doc = Synthetic.Document(W, H + 4 * Step, 46);
        using (var g = Graphics.FromImage(doc)) g.FillRectangle(Brushes.White, 0, 0, 100, doc.Height);
        void Paint(Graphics g, int _)
        {
            g.FillRectangle(Brushes.Black, 0, 0, 300, 40);
            g.FillEllipse(Brushes.Red, 20, H - 60, 45, 45);
        }
        var (image, _) = Run(doc, Paint, 4);

        using (image)
        {
            // Sotto l'intestazione del primo fotogramma e prima dell'ultimo
            var clean = new Rectangle(0, 48, W, 4 * Step + 150);
            using var expected = doc.Clone(clean, PixelFormat.Format32bppArgb);
            using var actual = image.Clone(clean, PixelFormat.Format32bppArgb);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Fact]
    public void Sparse_content_next_to_a_sidebar_is_never_erased()
    {
        // Riquadri grigi lunghi su sfondo bianco: molti blocchi restano uguali per caso, ma è contenuto che scorre
        using var doc = Synthetic.Uniform(W, H + 4 * Step, Color.White);
        using (var g = Graphics.FromImage(doc))
        {
            g.FillRectangle(Gray, 200, 130, 380, 520);
            g.FillRectangle(Gray, 200, 760, 380, 450);
            for (int y = 20; y < doc.Height; y += 170) g.FillRectangle(Brushes.Black, 210, y, 100 + y % 270, 10);
        }
        void Sidebar(Graphics g, int _)
        {
            for (int y = 10; y < H; y += 50) g.FillRectangle(Navy, 20, y, 40 + y * 7 % 90, 12);
        }
        var (image, results) = Run(doc, Sidebar, 4, reliable: true);

        using (image)
        {
            Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
            var content = new Rectangle(190, 0, W - 190, doc.Height);
            using var expected = doc.Clone(content, PixelFormat.Format32bppArgb);
            using var actual = image.Clone(content, PixelFormat.Format32bppArgb);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }

    [Fact]
    public void Fixed_sidebar_is_drawn_only_at_the_top_and_in_the_last_frame()
    {
        using var doc = Synthetic.Document(W, H + 3 * Step, 44);
        const int side = 160;
        void Sidebar(Graphics g, int _)
        {
            g.FillRectangle(Navy, 0, 0, side, H);
            for (int y = 10; y < H; y += 50) g.FillRectangle(Brushes.White, 20, y, 40 + y * 7 % 90, 12);
        }
        var (image, results) = Run(doc, Sidebar, 3);

        using (image)
        {
            Assert.All(results, r => Assert.Equal(StitchStep.Appended, r));
            foreach (int x in new[] { 24, 70, 115 })
            {
                for (int y = H; y < H + 2 * Step; y++) Assert.True(image.GetPixel(x, y).ToArgb() == Color.Navy.ToArgb(), $"Resto della barra a {x}, {y}: {image.GetPixel(x, y)}");
            }
            Assert.Equal(Color.White.ToArgb(), image.GetPixel(30, 62).ToArgb());
            var right = new Rectangle(side + 16, 0, W - side - 16, doc.Height);
            using var expected = doc.Clone(right, PixelFormat.Format32bppArgb);
            using var actual = image.Clone(right, PixelFormat.Format32bppArgb);
            Synthetic.AssertSamePixels(expected, actual);
        }
    }
}

/// <summary>Il ciclo della cattura a scorrimento su una pagina finta.</summary>
public class ScrollLoopTests
{
    private sealed class Page(int length, int height, int perNotch) : IScrollSource, IDisposable
    {
        private readonly Bitmap _page = Paint(length);
        private int _top;
        public int StopAfter { get; init; } = int.MaxValue;
        public int Reported { get; private set; }
        public bool Stopped { get; private set; }

        private static Bitmap Paint(int length)
        {
            var page = new Bitmap(200, length);
            var random = new Random(7);
            for (int y = 0; y < length; y++)
            {
                for (int x = 0; x < 160; x += 5) page.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
            }
            return page;
        }

        public Bitmap Expected(int rows) => _page.Clone(new Rectangle(0, 0, 200, rows), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        public Task<Bitmap> GrabAsync() => Task.FromResult(_page.Clone(new Rectangle(0, _top, 200, height), System.Drawing.Imaging.PixelFormat.Format32bppArgb));

        public Task WheelAsync(int notches)
        {
            _top = Math.Min(length - height, _top + notches * perNotch);
            return Task.CompletedTask;
        }

        public Task ReportAsync(int value)
        {
            Reported = value;
            Stopped = value >= StopAfter;
            return Task.CompletedTask;
        }

        public void Dispose() => _page.Dispose();
    }

    private static Task<ScrollOutcome> Run(Page page, int max = 30000) => ScrollCapture.RunAsync(page, max, 1, _ => Task.CompletedTask);

    [Fact]
    public async Task A_long_page_becomes_one_image()
    {
        using var page = new Page(2000, 300, 40);
        var outcome = await Run(page);
        using var image = outcome.Image;
        using var expected = page.Expected(2000);
        Assert.Equal(ScrollStop.End, outcome.Reason);
        Assert.Equal(2000, page.Reported);
        Assert.True(ScrollStitcher.Same(expected, image));
    }

    [Fact]
    public async Task It_stops_at_the_limit_on_request_and_when_nothing_scrolls()
    {
        using var page = new Page(2000, 300, 40);
        var limited = await Run(page, 900);
        using (limited.Image) Assert.Equal((ScrollStop.Limit, 900), (limited.Reason, limited.Image.Height));

        using var stopped = new Page(2000, 300, 40) { StopAfter = 500 };
        var user = await Run(stopped);
        using (user.Image) Assert.Equal(ScrollStop.User, user.Reason);

        using var still = new Page(300, 300, 40);
        var none = await Run(still);
        using (none.Image) Assert.Equal((ScrollStop.NoScroll, 300), (none.Reason, none.Image.Height));
    }

    /// <summary>Prova sullo schermo vero, solo a richiesta: <c>SNAPEIGHT_SCROLL="monitor|x,y,l,a|file.png"</c> (pixel fisici).</summary>
    [Fact]
    public async Task Live_scroll_when_asked()
    {
        if (Environment.GetEnvironmentVariable("SNAPEIGHT_SCROLL")?.Split('|') is not [var output, var area, var file]) return;
        int[] r = [.. area.Split(',').Select(int.Parse)];
        using var session = new ScrollSession(output, new Rectangle(r[0], r[1], r[2], r[3]), "Altezza: {} px · Esc per fermare");
        var outcome = await ScrollCapture.RunAsync(session, 30000, 1.5);
        using (outcome.Image) SnapEight.Output.ImageWriter.Save(outcome.Image, file, 90);
        Assert.Equal(ScrollStop.End, outcome.Reason);
    }
}
