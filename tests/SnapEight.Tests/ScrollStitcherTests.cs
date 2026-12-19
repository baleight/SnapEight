using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SnapEight.Capture.Scroll;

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

        Assert.Equal(StitchStep.NoMatch, stitcher.Add(hovered, 0));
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

    [Theory]
    [InlineData(0, 0, 4, 0, false)]
    [InlineData(0, 0, 3, 3, true)]
    [InlineData(0, 0, 5, 0, true)]
    public void Mouse_moved_beyond_four_pixels(int x0, int y0, int x1, int y1, bool expected)
    {
        Assert.Equal(expected, ScrollCapture.MouseMoved(new Point(x0, y0), new Point(x1, y1)));
    }
}
