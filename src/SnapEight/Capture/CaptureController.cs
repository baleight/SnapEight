using System.Diagnostics;
using System.Media;
using SnapEight.App;
using SnapEight.Capture.Overlay;
using SnapEight.Capture.Scroll;
using SnapEight.Localization;
using SnapEight.Native;

namespace SnapEight.Capture;

internal enum CaptureMode { Region, Window, ActiveWindow, FullScreen, LastRegion, Scroll }

/// <summary>
/// Una cattura dall'inizio alla fine: congela tutti i monitor, fa scegliere la regione (se serve),
/// ritaglia dalla bitmap congelata e restituisce il risultato.
/// </summary>
internal sealed class CaptureController(AppController app)
{
    private bool _busy;

    /// <summary>null se la cattura è stata annullata o un'altra è in corso.</summary>
    public async Task<(CaptureResult Capture, bool Ocr)?> RunAsync(CaptureMode mode, string? argument, bool ocr)
    {
        if (_busy) return null;
        _busy = true;
        try
        {
            var s = app.Settings;
            if (s.CaptureDelayMs > 0 && !await Countdown.WaitAsync(s.CaptureDelayMs)) return null;

            var timer = Stopwatch.StartNew();
            var virtualScreen = SystemInformation.VirtualScreen;
            var monitors = Screen.AllScreens.Select(monitor => monitor.Bounds).ToArray();
            IntPtr titleWindow = User32.GetForegroundWindow();
            bool includeCursor = s.CaptureMousePointer && !ocr;
            Rectangle region;
            ScrollArea? area = null;
            bool wholeContent = false;

            using var screen = ScreenGrabber.CaptureVirtualScreen(virtualScreen);
            using var cursor = ScreenGrabber.CaptureCursor();
            long grabMs = timer.ElapsedMilliseconds;

            if (mode == CaptureMode.LastRegion && s.LastRegion is not { Length: 4 }) mode = CaptureMode.Region;
            switch (mode)
            {
                case CaptureMode.FullScreen:
                    region = FullScreenRegion(argument ?? (s.FullScreenMode == "All" ? "all" : "mouse"), virtualScreen);
                    break;
                case CaptureMode.ActiveWindow:
                    region = titleWindow != IntPtr.Zero ? WindowFinder.GetBounds(titleWindow) : Rectangle.Empty;
                    if (region.IsEmpty) region = Screen.FromPoint(Cursor.Position).Bounds;
                    break;
                case CaptureMode.LastRegion:
                    region = new Rectangle(s.LastRegion![0], s.LastRegion[1], s.LastRegion[2], s.LastRegion[3]);
                    break;
                default:
                    bool scroll = mode == CaptureMode.Scroll;
                    var windows = WindowFinder.Snapshot(virtualScreen);

                    using (var overlay = new SelectionOverlay(screen, virtualScreen, windows, cursor, mode == CaptureMode.Window,
                               includeCursor, s.ShowMagnifier, ocr && !scroll,
                               () => Log.Info($"Overlay visibile in {timer.ElapsedMilliseconds} ms (cattura schermo {grabMs} ms, {windows.Count} finestre)"),
                               scroll: scroll))
                    {
                        overlay.ShowDialog();
                        if (overlay.Result is not { } picked) return null;
                        region = picked.Region;
                        area = picked.Area;
                        wholeContent = picked.WholeContent;
                        ocr = picked.Ocr;
                        includeCursor = picked.IncludeCursor && !ocr;
                        if (picked.Window is not null) titleWindow = picked.Window.Handle;
                        else if (!scroll)
                        {
                            s.LastRegion = [region.X, region.Y, region.Width, region.Height];
                            s.Save();
                        }
                    }
                    break;
            }

            region.Intersect(virtualScreen);
            if (region.Width < 1 || region.Height < 1) return null;
            if (mode == CaptureMode.Scroll) return (await ScrollAsync(region, area, wholeContent), false);

            var image = ScreenGrabber.Crop(screen.Bitmap, virtualScreen, region, monitors, includeCursor ? cursor : null);
            var (title, process) = WindowFinder.Describe(titleWindow);
            if (s.PlayCameraSound) Shutter.Play();
            Log.Info($"Cattura {mode} {region.Width}x{region.Height} da '{title}'");
            return (new CaptureResult(image, WindowFinder.CleanTitle(title, s.TitleCleanupPatterns), process, DateTime.Now), ocr);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Cattura a scorrimento dell'area scelta: avvisa se si è fermata prima della fine del contenuto.</summary>
    private async Task<CaptureResult> ScrollAsync(Rectangle region, ScrollArea? area, bool wholeContent)
    {
        var s = app.Settings;
        var outcome = await ScrollCapture.RunAsync(region, s.ScrollMaxHeight, area, wholeContent);
        string? message = outcome.Reason switch
        {
            ScrollStop.Limit => L.T("scroll.limit", outcome.Image.Height),
            ScrollStop.NoMatch => L.T("scroll.noMatch", outcome.Image.Height),
            ScrollStop.NoScroll => L.T("scroll.noScroll"),
            _ => null,
        };
        if (message is not null) app.Tray.ShowBalloon("SnapEight", message);

        var (title, process) = WindowFinder.Describe(outcome.Window);
        if (s.PlayCameraSound) Shutter.Play();
        Log.Info($"Cattura {CaptureMode.Scroll} {outcome.Image.Width}x{outcome.Image.Height} da '{title}'");
        return new CaptureResult(outcome.Image, WindowFinder.CleanTitle(title, s.TitleCleanupPatterns), process, DateTime.Now);
    }

    private static Rectangle FullScreenRegion(string argument, Rectangle virtualScreen)
    {
        if (argument == "all") return virtualScreen;
        var screens = Screen.AllScreens;
        if (int.TryParse(argument, out int n) && n >= 1 && n <= screens.Length) return screens[n - 1].Bounds;
        return Screen.FromPoint(Cursor.Position).Bounds;
    }
}

/// <summary>Conto alla rovescia prima della cattura; Esc o un clic lo annullano.</summary>
internal static class Countdown
{
    public static async Task<bool> WaitAsync(int milliseconds)
    {
        if (milliseconds < 1000)
        {
            await Task.Delay(milliseconds);
            return true;
        }

        bool cancelled = false;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        using var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            TopMost = true,
            BackColor = Color.FromArgb(32, 32, 32),
            Size = new Size(220, 90),
            KeyPreview = true,
        };
        form.Location = new Point(area.Right - form.Width - 24, area.Bottom - form.Height - 24);
        var label = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 22f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        form.Controls.Add(label);
        label.Click += (_, _) => cancelled = true;
        form.KeyDown += (_, e) => cancelled |= e.KeyCode == Keys.Escape;
        form.Show();

        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!cancelled && DateTime.UtcNow < end)
        {
            label.Text = L.T("capture.countdown", Math.Ceiling((end - DateTime.UtcNow).TotalSeconds));
            await Task.Delay(100);
        }
        form.Hide();
        // La finestra del conto alla rovescia deve sparire dallo schermo prima della cattura
        await Task.Delay(60);
        return !cancelled;
    }
}

/// <summary>Suono breve di scatto, generato in memoria (nessun file audio da distribuire).</summary>
internal static class Shutter
{
    private static SoundPlayer? _player;

    public static void Play()
    {
        try
        {
            _player ??= new SoundPlayer(CreateWave());
            _player.Stream!.Position = 0;
            _player.Play();
        }
        catch (Exception ex)
        {
            Log.Error("Suono di scatto non riprodotto", ex);
        }
    }

    private static MemoryStream CreateWave()
    {
        const int rate = 22050, samples = rate * 90 / 1000;
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        var random = new Random(8);
        for (int i = 0; i < samples; i++)
        {
            // Due colpi di rumore che si spengono in fretta: otturatore che apre e chiude
            double t = (double)i / samples;
            double envelope = Math.Exp(-t * 30) + 0.8 * Math.Exp(-Math.Abs(t - 0.45) * 40);
            writer.Write((short)((random.NextDouble() * 2 - 1) * envelope * 9000));
        }
        writer.Flush();
        stream.Position = 0;
        return stream;
    }
}
