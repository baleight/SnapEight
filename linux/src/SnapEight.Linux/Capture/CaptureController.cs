using System.Drawing.Drawing2D;
using SnapEight.App;
using SnapEight.Capture.Scroll;
using SnapEight.Localization;
using SnapEight.Native;

namespace SnapEight.Capture;

internal enum CaptureMode { Region, Window, ActiveWindow, FullScreen, LastRegion, Scroll }

/// <summary>Una cattura: l'immagine (di cui è proprietaria) e da dove viene.</summary>
internal sealed class CaptureResult(Bitmap image, string title, string process, DateTime time) : IDisposable
{
    public Bitmap Image { get; } = image;
    public string Title { get; } = title;
    public string Process { get; } = process;
    public DateTime Time { get; } = time;
    /// <summary>Il file da cui viene l'immagine o in cui è stata salvata.</summary>
    public string? FilePath { get; set; }

    public void Dispose() => Image.Dispose();
}

/// <summary>Una cattura dall'inizio alla fine: ritardo, scelta dell'area con l'overlay, immagine e titolo.</summary>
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
            if (s.CaptureDelayMs > 0 && !await OverlayHelper.CountdownAsync(s.CaptureDelayMs, L.T("capture.countdown", "{}"))) return null;

            bool cursor = s.CaptureMousePointer && !ocr;
            // La finestra attiva si chiede in parallelo: l'overlay non deve aspettarla
            var focused = Compositor.FocusedWindowAsync();
            NiriWindow? window = null;
            Bitmap? image = null;
            if (mode == CaptureMode.LastRegion && s.LastRegion is not { Length: 4 }) mode = CaptureMode.Region;
            switch (mode)
            {
                case CaptureMode.FullScreen:
                    image = await FullScreenAsync(argument ?? (s.FullScreenMode == "All" ? "all" : "mouse"), cursor);
                    break;
                case CaptureMode.ActiveWindow:
                    window = argument is null ? await focused : (await Compositor.WindowsAsync()).Find(w => w.Id.ToString() == argument);
                    image = window is not null ? await Compositor.CaptureWindowAsync(window.Id, cursor) : await FullScreenAsync("mouse", cursor);
                    break;
                case CaptureMode.Window:
                    window = await PickWindowAsync();
                    if (window is not null) image = await Compositor.CaptureWindowAsync(window.Id, cursor);
                    break;
                case CaptureMode.LastRegion:
                    image = await LastRegionAsync(cursor);
                    break;
                case CaptureMode.Scroll:
                    image = await ScrollAsync();
                    break;
                default:
                    (image, window, ocr) = await RegionAsync(cursor, ocr);
                    break;
            }
            if (image is null) return null;

            window ??= await focused;
            if (s.PlayCameraSound) Shutter.Play();
            Log.Info($"Cattura {mode} {image.Width}x{image.Height} da '{window?.Title}'");
            return (new CaptureResult(image, Compositor.CleanTitle(window?.Title ?? "", s.TitleCleanupPatterns), window?.AppId ?? "", DateTime.Now), ocr);
        }
        finally
        {
            _busy = false;
        }
    }

    private static Task<NiriWindow?> PickWindowAsync() =>
        Compositor.IsNiri ? Compositor.PickWindowAsync() : throw new NotSupportedException(L.T("capture.windowUnsupported"));

    private async Task<(Bitmap?, NiriWindow?, bool)> RegionAsync(bool cursor, bool ocr)
    {
        var s = app.Settings;
        var (picked, image) = await OverlayHelper.SelectAsync(cursor, s.ShowMagnifier, ocr, regionOnly: false);
        if (picked.Result == "window")
        {
            // Dall'overlay si è passati alla scelta di una finestra
            var window = await PickWindowAsync();
            return (window is null ? null : await Compositor.CaptureWindowAsync(window.Id, cursor), window, ocr);
        }
        if (image is null) return default;
        var r = picked.Region;
        s.LastRegion = [r.X, r.Y, r.W, r.H];
        s.LastRegionOutput = picked.Output;
        s.Save();
        return (image, null, picked.Ocr);
    }

    /// <summary>L'overlay sceglie solo l'area (l'ultima regione non cambia), poi il contenuto scorre fino in fondo.</summary>
    private async Task<Bitmap?> ScrollAsync()
    {
        var s = app.Settings;
        var (picked, still) = await OverlayHelper.SelectAsync(cursor: false, s.ShowMagnifier, ocr: false, regionOnly: true);
        if (still is null) return null;
        still.Dispose();
        using var session = new ScrollSession(picked.Output, picked.Region.ToRectangle(), L.T("scroll.progress", "{}"));
        var outcome = await ScrollCapture.RunAsync(session, s.ScrollMaxHeight, picked.Scale);
        string? message = outcome.Reason switch
        {
            ScrollStop.Limit => L.T("scroll.limit", outcome.Image.Height),
            ScrollStop.NoMatch => L.T("scroll.noMatch", outcome.Image.Height),
            ScrollStop.NoScroll => L.T("scroll.noScroll"),
            _ => null,
        };
        if (message is not null) Notifier.Show("SnapEight", message);
        return outcome.Image;
    }

    private async Task<Bitmap?> LastRegionAsync(bool cursor)
    {
        var s = app.Settings;
        var shots = await OverlayHelper.GrabAsync(null, cursor);
        try
        {
            // Il monitor di allora può non esserci più: si usa il primo
            var shot = shots.Find(o => o.Output == s.LastRegionOutput) ?? shots[0];
            var area = new Rectangle(s.LastRegion![0], s.LastRegion[1], s.LastRegion[2], s.LastRegion[3]);
            area.Intersect(new Rectangle(Point.Empty, shot.Image.Size));
            return area.Width < 1 || area.Height < 1 ? null : Editor.ImageOps.Crop(shot.Image, area);
        }
        finally
        {
            shots.ForEach(o => o.Dispose());
        }
    }

    /// <param name="argument">mouse | all | numero del monitor (da 1) | nome del monitor</param>
    private static async Task<Bitmap> FullScreenAsync(string argument, bool cursor)
    {
        string? name = argument == "all" ? null : argument;
        if (argument == "mouse") name = await Compositor.FocusedOutputAsync();
        var shots = await OverlayHelper.GrabAsync(int.TryParse(argument, out _) ? null : name, cursor);
        try
        {
            if (argument != "all" && shots.Count > 1)
            {
                var ordered = shots.OrderBy(o => o.Logical.X).ThenBy(o => o.Logical.Y).ToList();
                return new Bitmap(ordered[int.TryParse(argument, out int n) ? Math.Clamp(n, 1, ordered.Count) - 1 : 0].Image);
            }
            return shots.Count == 1 ? new Bitmap(shots[0].Image) : Compose(shots);
        }
        finally
        {
            shots.ForEach(o => o.Dispose());
        }
    }

    /// <summary>Tutti i monitor in una sola immagine, disposti come sul desktop, alla scala del più fitto.</summary>
    internal static Bitmap Compose(IReadOnlyList<Shot> shots)
    {
        var all = shots.Select(o => o.Logical).Aggregate(Rectangle.Union);
        float scale = shots.Max(o => o.Image.Width / (float)o.Logical.Width);
        var result = new Bitmap((int)MathF.Round(all.Width * scale), (int)MathF.Round(all.Height * scale));
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        foreach (var o in shots)
        {
            var place = new PointF(MathF.Round((o.Logical.X - all.X) * scale), MathF.Round((o.Logical.Y - all.Y) * scale));
            bool same = Math.Abs(o.Image.Width - o.Logical.Width * scale) < 2;
            g.DrawImage(o.Image, new RectangleF(place, same ? o.Image.Size : new SizeF(MathF.Round(o.Logical.Width * scale), MathF.Round(o.Logical.Height * scale))));
        }
        return result;
    }
}

/// <summary>Il suono di scatto del tema sonoro di sistema.</summary>
internal static class Shutter
{
    private const string Sound = "/usr/share/sounds/freedesktop/stereo/camera-shutter.oga";

    public static void Play()
    {
        string? player = new[] { "pw-play", "paplay" }.FirstOrDefault(p => Tools.Find(p) is not null);
        if (player is not null && File.Exists(Sound)) Tools.Start(player, Sound);
        else Log.Warn("Suono di scatto non disponibile (serve sound-theme-freedesktop)");
    }
}
