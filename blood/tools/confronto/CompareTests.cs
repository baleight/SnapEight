using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SnapEight.Capture.Scroll;
using SnapEight.Editor;
using SnapEight.Ocr;
using SnapEight.Output;
namespace SnapEight.Tests;
/// <summary>Confronto con SnapBlood: gira solo con SNAPCMP.</summary>
public class CompareTests
{
    static readonly string? Dir = Environment.GetEnvironmentVariable("SNAPCMP");
    static Bitmap Background(int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int c = (x / 16 + y / 16) % 2 == 0 ? 235 : 205;
            b.SetPixel(x, y, Color.FromArgb(x < 30 ? 120 : 255, (c + x / 8) % 256, (c - y / 8 + 256) % 256, (x * 7 + y * 13) % 256));
        }
        return b;
    }
    static Drawable Make(ToolKind k, RectangleF r, int n)
    {
        PointF P(float x, float y) => new(r.X + r.Width * x, r.Y + r.Height * y);
        string text = n % 2 == 0 ? "Perché “sì”\nRiga più lunga, qui" : "Testo 123";
        switch (k)
        {
            case ToolKind.Rect: return new RectDrawable { Bounds = r };
            case ToolKind.Ellipse: return new EllipseDrawable { Bounds = r };
            case ToolKind.Line: case ToolKind.Arrow: { var l = new LineDrawable(k == ToolKind.Arrow); l.SetPoints(P(0, n % 2), P(1, 1 - n % 2 * 0.7f)); return l; }
            case ToolKind.Freehand: { var f = new FreehandDrawable(); for (int i = 0; i <= 20; i++) f.Add(P(i / 20f, 0.5f + 0.45f * MathF.Sin(i * 0.7f))); return f; }
            case ToolKind.Text: return new TextDrawable { Bounds = r, Text = text };
            case ToolKind.Bubble: return new BubbleDrawable { Bounds = new(r.X, r.Y, r.Width, r.Height * 0.6f), Tail = P(n % 3 * 0.4f, 1), Text = text };
            case ToolKind.Step: return new StepDrawable { Bounds = new(r.X, r.Y, r.Height * 0.6f, r.Height * 0.6f), Pointer = n % 2 == 0 ? P(0.9f, 0.9f) : null };
            case ToolKind.Highlight: return new HighlightDrawable { Bounds = r };
            case ToolKind.Obfuscate: return new ObfuscateDrawable { Bounds = r };
            case ToolKind.Polyline: { var p = new PolylineDrawable { Points = [P(0, 1), P(0.3f, 0), P(0.6f, 0.8f), P(1, 0.1f)] }; p.UpdateBounds(); return p; }
            case ToolKind.Magnifier: return new MagnifierDrawable { Bounds = new(r.X, r.Y, r.Width * 0.3f, r.Height * 0.4f), Target = P(0.7f, 0.6f) };
            case ToolKind.Brace: return new BraceDrawable { Bounds = r, Flip = n % 2 == 1 };
        }
        throw new InvalidOperationException();
    }
    static void Write(string name, Bitmap background, List<Drawable> items)
    {
        SnapEight.Localization.L.Load("it");
        byte[] first; using (var s0 = new Surface(background)) { s0.LoadItems(items, 3); using var i0 = s0.Render(); first = EditorProject.EncodePng(i0, s0.Image, s0.Items, 3); }
        var p = EditorProject.TryRead(first)!;
        using var s = new Surface(p.Background); s.LoadItems(p.Items, p.StepStart);
        using var image = s.Render();
        File.WriteAllBytes(Path.Combine(Dir!, "in", name + ".png"), PngChunks.Insert(Png(image), EditorProject.ChunkType, PngChunks.Read(first, EditorProject.ChunkType)!));
    }
    static byte[] Png(Bitmap b) { using var m = new MemoryStream(); b.Save(m, ImageFormat.Png); return m.ToArray(); }
    [Fact]
    public void Write_projects()
    {
        if (Dir is null) return;
        foreach (ToolKind k in new[] { ToolKind.Rect, ToolKind.Ellipse, ToolKind.Line, ToolKind.Arrow, ToolKind.Freehand, ToolKind.Text, ToolKind.Bubble, ToolKind.Step,
                     ToolKind.Highlight, ToolKind.Obfuscate, ToolKind.Polyline, ToolKind.Magnifier, ToolKind.Brace })
        {
            var styles = Style.DefaultPresets(k); styles.Insert(0, Style.DefaultFor(k));
            var items = new List<Drawable>(); int n = 0;
            foreach (float w in new[] { 90.5f, 170f })
                foreach (var st in styles)
                {
                    var d = Make(k, new RectangleF(20 + n % 4 * 195 + n * 0.25f, 15 + n / 4 * 110, w, w * 0.5f), n);
                    d.Style = st.Clone(); if (n % 5 == 4) d.Style.Thickness += 5;
                    items.Add(d); n++;
                }
            Write(k.ToString(), Background(820, 20 + (n + 3) / 4 * 110), items);
        }
        var groups = new (string, StampKind, string[])[] { ("Stamps1", StampKind.Vector, [.. Stamps.Classic, .. Stamps.Arrows]), ("Stamps2", StampKind.Vector, [.. Stamps.Mouse, .. Stamps.Texts]),
            ("Emoji", StampKind.Emoji, [.. Stamps.Positive, .. Stamps.Negative, .. Stamps.Symbols]) };
        foreach (var (name, kind, names) in groups)
        {
            var items = new List<Drawable>(); int n = 0;
            foreach (string id in names)
            {
                float side = 24 + n % 4 * 18;
                items.Add(new StampDrawable(new StampRef(kind, id)) { Bounds = new(10 + n % 9 * 88, 10 + n / 9 * 88, name == "Stamps2" && id.StartsWith("text") || id.StartsWith("label") ? side * 1.1f : side, side) }); n++;
            }
            Write(name, Background(820, 20 + (n + 8) / 9 * 88), items);
        }
        Write("Img", Background(300, 220), [new ImageDrawable(Background(120, 80)) { Bounds = new(50.5f, 60, 200, 130) }]);
        Write("ImgHi", Background(300, 220), [new ImageDrawable(Background(120, 80)) { Bounds = new(50.5f, 60, 200, 130) }, Make(ToolKind.Highlight, new(10, 10, 20, 20), 1)]);
        // Tutto insieme: immagine inserita, poi strumenti che leggono lo sfondo
        Write("Mix", Background(700, 420), [new ImageDrawable(Background(120, 80)) { Bounds = new(50.5f, 60, 200, 130) },
            Make(ToolKind.Obfuscate, new(80, 90, 90, 50), 1), Make(ToolKind.Highlight, new(150, 100, 160, 60), 1), Make(ToolKind.Magnifier, new(200, 120, 300, 220), 0),
            Make(ToolKind.Bubble, new(400, 40, 200, 120), 0), Make(ToolKind.Arrow, new(300, 250, 180, 90), 1)]);
    }
    [Fact]
    public void Write_operations()
    {
        if (Dir is null) return;
        var ops = new (string, Action<Surface>)[] { ("op-rotate", s => s.RotateImage(true)), ("op-rotate-left", s => s.RotateImage(false)), ("op-resize", s => s.ResizeImage(333, 251)),
            ("op-resize-up", s => s.ResizeImage(901, 777)), ("op-border", s => s.AddBorder(7, Color.FromArgb(0, 90, 200))),
            ("op-cut", s => { s.SetCutOut(new Rectangle(0, 120, 700, 45), false); s.ApplyCutOut(); }) };
        foreach (var (name, op) in ops)
        {
            var loaded = EditorProject.TryRead(File.ReadAllBytes(Path.Combine(Dir, "in", "Mix.png")))!;
            using var s = new Surface(loaded.Background); s.LoadItems(loaded.Items, loaded.StepStart); op(s);
            using var image = s.Render(); image.Save(Path.Combine(Dir, "in", name + ".png"), ImageFormat.Png);
        }
        using var mix = ImageWriter.Load(Path.Combine(Dir, "in", "Mix.png"));
        foreach (string f in new[] { "jpg", "bmp", "gif", "tiff", "pdf", "png" }) ImageWriter.Save(mix, Path.Combine(Dir, "in", "fmt." + f), 80);
    }
    [Fact]
    public void Write_stitch()
    {
        if (Dir is null) return;
        // Una pagina con testo, intestazione fissa e un pulsante fisso
        using var page = new Bitmap(700, 3000, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(page)) { g.Clear(Color.White); using var f = new Font("Segoe UI", 12); for (int i = 0; i < 88; i++) g.DrawString($"Riga {i} " + new string((char)('a' + i % 26), 5 + i * 7 % 40), f, Brushes.Black, 20 + i % 3 * 8, 60 + i * 33); }
        foreach (var (name, button) in new[] { ("plain", 0), ("red", 1), ("icon", 2) })
        {
            ScrollStitcher? st = null; int k = 0; long ms = 0; var results = new List<string>();
            for (int top = 0; top <= 2500; top += 250, k++)
            {
                using var v = new Bitmap(700, 500, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(v))
                {
                    g.DrawImage(page, new Rectangle(0, 0, 700, 500), new Rectangle(0, top, 700, 500), GraphicsUnit.Pixel);
                    if (button > 0) { g.FillRectangle(Brushes.DarkSlateBlue, 0, 0, 700, 40); g.FillRectangle(Brushes.Red, 560, 420, 90, 50); }
                    if (button == 2) { using var f = new Font("Segoe UI", 20, FontStyle.Bold); g.DrawString("Ciao", f, Brushes.White, 565, 425); }
                }
                v.Save(Path.Combine(Dir, "frames", $"{name}-{k}.png"), ImageFormat.Png);
                var w = Stopwatch.StartNew();
                if (st is null) st = new ScrollStitcher(new Bitmap(v), 30000, 24); else results.Add(st.Add(new Bitmap(v), 250, true).ToString());
                ms += w.ElapsedMilliseconds;
            }
            using var all = st!.Compose(); all.Save(Path.Combine(Dir, "in", $"stitch-{name}.png"), ImageFormat.Png);
            File.AppendAllText(Path.Combine(Dir, "orig.txt"), $"stitch {name}: {ms} ms {string.Join(',', results.Distinct())} h={all.Height}\n");
        }
    }
    [Fact]
    public async Task Write_ocr()
    {
        if (Dir is null || Environment.GetEnvironmentVariable("SNAPBLOOD_MODELS") is not { } folder) return;
        foreach (string file in Directory.GetFiles(Path.Combine(Dir, "ocr"), "*.png"))
        {
            using var image = ImageWriter.Load(file); string name = Path.GetFileNameWithoutExtension(file);
            for (int round = 0; round < 3; round++)
            {
                var w = Stopwatch.StartNew(); string text = await WindowsOcr.RecognizeAsync(image, "it-IT"); long a = w.ElapsedMilliseconds;
                w.Restart(); var lines = PaddleOcr.Recognize(PixelImage.From(image), folder, PaddleModels.ForLanguage("it-IT")); long b = w.ElapsedMilliseconds;
                File.AppendAllText(Path.Combine(Dir, "orig.txt"), $"ocr {name} giro {round}: windows {a} ms, paddle {b} ms\n");
                File.WriteAllText(Path.Combine(Dir, "ocr", name + ".win.orig.txt"), text); File.WriteAllText(Path.Combine(Dir, "ocr", name + ".paddle.orig.txt"), OcrLayout.Text(lines));
            }
        }
    }
    [Fact]
    public void Read_blood()
    {
        if (Dir is null) return;
        foreach (string file in Directory.GetFiles(Path.Combine(Dir, "back"), "*.png"))
        {
            var p = EditorProject.TryRead(File.ReadAllBytes(file)); if (p is null) { File.AppendAllText(Path.Combine(Dir, "orig.txt"), "ILLEGGIBILE " + file + "\n"); continue; }
            using var s = new Surface(p.Background); s.LoadItems(p.Items, p.StepStart);
            using var image = s.Render(); image.Save(Path.Combine(Dir, "again", Path.GetFileName(file)), ImageFormat.Png);
        }
    }
}
