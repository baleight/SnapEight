using System.Drawing.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SnapEight.App;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Output;
using SnapEight.Settings;
using Point = Avalonia.Point;

[assembly: TestFramework("SnapEight.Tests.AvaloniaFirstFramework", "SnapEight.Linux.Tests")]

namespace SnapEight.Tests;

/// <summary>Avvia Avalonia prima di ogni altro test: il suo thread dell'interfaccia è il primo che la usa.</summary>
public sealed class AvaloniaFirstFramework : Xunit.Sdk.XunitTestFramework
{
    public AvaloniaFirstFramework(Xunit.Abstractions.IMessageSink sink) : base(sink) => UiTests.Start();
}

/// <summary>Le finestre vere, disegnate in memoria e comandate con mouse e tastiera simulati.</summary>
public sealed class UiTests : IDisposable
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<SnapApp>().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(UiTests));

    internal static void Start() => Session.Dispatch(() => 0, CancellationToken.None).GetAwaiter().GetResult();

    private readonly string _folder = Directory.CreateTempSubdirectory("snapeight-ui").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private Task Run(Func<Task> test) => Session.Dispatch(async () =>
    {
        L.Load("it");
        await test();
        return 0;
    }, CancellationToken.None);

    private AppController App()
    {
        var settings = AppSettings.LoadFrom(Path.Combine(_folder, "settings.json"));
        settings.OutputFolder = Path.Combine(_folder, "catture");
        return new AppController(settings, () => { });
    }

    /// <summary>Con <c>SNAPEIGHT_SHOTS</c> le finestre finiscono anche in quella cartella, da guardare.</summary>
    private static void Shot(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("SNAPEIGHT_SHOTS") is { Length: > 0 } folder) 
        {
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            frame?.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    private static Bitmap Sample(int width = 600, int height = 400)
    {
        var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.White);
        using var font = new Font("Segoe UI", 30f, GraphicsUnit.Pixel);
        g.DrawString("Fattura 2026 numero 48213", font, Brushes.Black, 40, 40);
        return image;
    }

    private static Surface SurfaceOf(Window window) => window.GetVisualDescendants().OfType<Surface>().Single();

    /// <summary>Un punto dell'immagine nelle coordinate della finestra.</summary>
    private static Point At(Window window, double x, double y) => SurfaceOf(window).TranslatePoint(new Point(x, y), window)!.Value;

    private static void Drag(Window window, double x1, double y1, double x2, double y2)
    {
        window.MouseMove(At(window, x1, y1));
        window.MouseDown(At(window, x1, y1), MouseButton.Left);
        window.MouseMove(At(window, (x1 + x2) / 2, (y1 + y2) / 2), RawInputModifiers.LeftMouseButton);
        window.MouseMove(At(window, x2, y2), RawInputModifiers.LeftMouseButton);
        window.MouseUp(At(window, x2, y2), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private EditorWindow Open(AppController app)
    {
        var window = new EditorWindow(app, Sample(), "Prova", null) { Width = 1300, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [Theory]
    [InlineData(Key.R, typeof(RectDrawable))]
    [InlineData(Key.E, typeof(EllipseDrawable))]
    [InlineData(Key.L, typeof(LineDrawable))]
    [InlineData(Key.A, typeof(LineDrawable))]
    [InlineData(Key.F, typeof(FreehandDrawable))]
    [InlineData(Key.O, typeof(ObfuscateDrawable))]
    [InlineData(Key.H, typeof(HighlightDrawable))]
    [InlineData(Key.G, typeof(MagnifierDrawable))]
    [InlineData(Key.B, typeof(BraceDrawable))]
    public Task A_tool_key_and_a_drag_draw_one_item(Key key, Type type) => Run(() =>
    {
        var window = Open(App());
        var surface = SurfaceOf(window);
        Press(window, key);
        Drag(window, 60, 120, 260, 240);
        Assert.IsAssignableFrom(type, Assert.Single(surface.Items));
        Shot(window, "tool-" + key);
        surface.ConfirmPending();
        surface.Undo();
        Assert.Empty(surface.Items);
        surface.Redo();
        Assert.Single(surface.Items);
        return Close(window);
    });

    private static Task Close(EditorWindow window) => window.SaveThenCloseAsync();

    [Fact]
    public Task Text_is_typed_on_the_image_and_saved_as_an_editable_png() => Run(async () =>
    {
        var app = App();
        var window = Open(app);
        var surface = SurfaceOf(window);
        Press(window, Key.T);
        Drag(window, 60, 200, 360, 260);
        Assert.True(surface.IsEditingText);
        window.KeyTextInput("Ciao Linux");
        Shot(window, "testo-in-scrittura");
        surface.CommitText();
        Assert.Equal("Ciao Linux", Assert.IsType<TextDrawable>(Assert.Single(surface.Items)).Text);
        Shot(window, "testo");
        await Close(window);

        string saved = Assert.Single(Directory.GetFiles(app.Settings.OutputFolder));
        Assert.EndsWith(".png", saved);
        var project = EditorProject.TryRead(File.ReadAllBytes(saved));
        Assert.Equal("Ciao Linux", Assert.IsType<TextDrawable>(Assert.Single(project!.Items)).Text);
    });

    [Theory]
    [InlineData(740)]
    [InlineData(1100)]
    [InlineData(1500)]
    public Task Every_property_is_visible_at_any_width(int width) => Run(async () =>
    {
        var app = App();
        var window = new EditorWindow(app, Sample(), "Prova", null) { Width = width, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        double before = At(window, 0, 0).Y;
        foreach (var key in (Key[])[Key.T, Key.S, Key.I, Key.A, Key.R, Key.O, Key.G])
        {
            Press(window, key);
            Shot(window, $"barra-{width}-{key}");
            // L'immagine non si sposta cambiando strumento
            Assert.Equal(before, At(window, 0, 0).Y);
            var panel = window.GetVisualDescendants().OfType<WrapPanel>().First(p => p.IsEffectivelyVisible);
            var bar = panel.GetVisualAncestors().OfType<Border>().First();
            foreach (var child in panel.Children.Where(c => c.IsVisible))
            {
                var corner = child.TranslatePoint(new Point(child.Bounds.Width, child.Bounds.Height), bar)!.Value;
                Assert.True(corner.X <= bar.Bounds.Width && corner.Y <= bar.Bounds.Height, $"{key} a {width}: {child} finisce in {corner}");
            }
        }
        await Close(window);
    });

    [Fact]
    public Task Crop_and_delete_work_from_the_keyboard() => Run(async () =>
    {
        var window = Open(App());
        var surface = SurfaceOf(window);
        Press(window, Key.C);
        // Dalla maniglia in alto a sinistra: il ritaglio parte grande quanto l'immagine
        Drag(window, 1, 1, 400, 300);
        Shot(window, "ritaglio");
        Press(window, Key.Enter);
        Assert.Equal(new System.Drawing.Size(200, 100), surface.Image.Size);
        Press(window, Key.Z, RawInputModifiers.Control);
        Assert.Equal(new System.Drawing.Size(600, 400), surface.Image.Size);

        Press(window, Key.R);
        Drag(window, 60, 120, 260, 240);
        Press(window, Key.Delete);
        Assert.Empty(surface.Items);
        await Close(window);
    });

    [Fact]
    public Task Every_settings_page_shows_and_saving_keeps_the_values() => Run(() =>
    {
        var app = App();
        app.Settings.JpegQuality = 65;
        var window = new SettingsWindow(app.Settings);
        window.Show();
        for (int i = 0; i < window.PageCount; i++)
        {
            window.ShowPage(i);
            Shot(window, "impostazioni-" + i);
        }
        window.ApplyChanges();
        Assert.Equal(65, app.Settings.JpegQuality);
        Assert.Equal(["File", "Clipboard"], app.Settings.Destinations);
        // Salvare senza toccare la pulizia automatica non la attiva
        Assert.False(app.Settings.AutoDeleteAsked);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task History_lists_the_newest_first_and_selects_the_new_capture() => Run(async () =>
    {
        var app = App();
        Directory.CreateDirectory(app.Settings.OutputFolder);
        string[] paths = [.. Enumerable.Range(1, 3).Select(i => Path.Combine(app.Settings.OutputFolder, $"c{i}.png"))];
        for (int i = 0; i < 3; i++)
        {
            using var image = Sample(300 + i * 100, 200);
            ImageWriter.Save(image, paths[i], 90);
            File.SetLastWriteTimeUtc(paths[i], new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
        }
        var window = new HistoryWindow(app, paths[1]);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var list = window.GetVisualDescendants().OfType<ListBox>().Single();
        Assert.Equal(["c3.png", "c2.png", "c1.png"], list.Items.OfType<HistoryItem>().Select(i => i.Name));
        Assert.Equal("c2.png", Assert.IsType<HistoryItem>(list.SelectedItem).Name);
        await Task.Delay(400);
        Shot(window, "storico");
        window.Close();
    });

    [Fact]
    public Task Edit_opens_the_editor_and_closes_the_history() => Run(async () =>
    {
        var app = App();
        Directory.CreateDirectory(app.Settings.OutputFolder);
        string path = Path.Combine(app.Settings.OutputFolder, "c1.png");
        using (var image = Sample()) ImageWriter.Save(image, path, 90);
        var window = new HistoryWindow(app, path);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        var edit = window.GetVisualDescendants().OfType<UiButton>().Single(b => b.IsEffectivelyVisible && ToolTip.GetTip(b) is string tip && tip.StartsWith(L.T("history.open")));
        var center = edit.TranslatePoint(new Point(edit.Bounds.Width / 2, edit.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Assert.True(closed);
        var editors = (List<EditorWindow>)typeof(AppController).GetField("_editors", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(app)!;
        for (int i = 0; i < 100 && editors.Count == 0; i++) await Task.Delay(20);
        await Close(Assert.Single(editors));
    });

    [Fact]
    public Task The_cross_closes_the_history() => Run(() =>
    {
        var window = new HistoryWindow(App());
        window.Show();
        Shot(window, "storico-x");
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        var cross = window.GetVisualDescendants().OfType<UiButton>().Single(b => ToolTip.GetTip(b) is string tip && tip.StartsWith(L.T("history.close")));
        var center = cross.TranslatePoint(new Point(cross.Bounds.Width / 2, cross.Bounds.Height / 2), window)!.Value;
        Assert.InRange(center.X, 330, 380);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Assert.True(closed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Closing_saves_the_changes_in_the_file() => Run(async () =>
    {
        var app = App();
        string path = Path.Combine(_folder, "prova.png");
        using (var sample = Sample()) sample.Save(path, ImageFormat.Png);
        var window = new EditorWindow(app, Sample(), "Prova", path);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var surface = SurfaceOf(window);
        surface.Apply("", () => surface.Items.Add(new RectDrawable { Bounds = new System.Drawing.RectangleF(10, 10, 80, 60) }));
        long before = new FileInfo(path).Length;
        await window.SaveThenCloseAsync();
        Assert.True(new FileInfo(path).Length > before);
    });

    [Theory]
    [InlineData(956, 17, 766, 44)]      // barra in alto
    [InlineData(1490, 17, 1116, 44)]    // icona nell'angolo: resta dentro il monitor
    [InlineData(956, 985, 766, 318)]    // barra in basso
    [InlineData(15, 500, 44, 180)]      // barra a sinistra
    [InlineData(1489, 500, 1080, 180)]  // barra a destra
    public void The_history_drops_from_the_bar(int x, int y, int left, int top) =>
        Assert.Equal(new System.Drawing.Point(left, top), HistoryWindow.DropDownPosition(new(x, y), new(1504, 1002)));

    [Fact]
    public void Niri_lines_quote_the_program_and_never_repeat_a_key()
    {
        string binds = SettingsWindow.NiriBinds("/opt/a \"b\"/snapeight");
        Assert.Contains("Mod+Print { spawn \"/opt/a \\\"b\\\"/snapeight\" \"--region\"; }", binds);
        var keys = binds.Split('\n').Select(line => line.Split(' ')[0]).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Contains("title=\"^Storico catture - SnapEight$\"", SettingsWindow.NiriRule("Storico catture - SnapEight"));
    }
}
