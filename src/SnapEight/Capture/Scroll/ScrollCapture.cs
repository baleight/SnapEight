using System.Diagnostics;
using SnapEight.App;
using SnapEight.Native;

namespace SnapEight.Capture.Scroll;

/// <summary>Perché la cattura a scorrimento si è fermata.</summary>
internal enum ScrollStop { End, User, Limit, NoMatch, NoScroll }

/// <summary>Immagine composta, motivo dell'arresto e finestra radice sotto il centro dell'area (per titolo e processo).</summary>
internal sealed record ScrollOutcome(Bitmap Image, ScrollStop Reason, IntPtr Window);

/// <summary>
/// Il ciclo della cattura a scorrimento: cattura l'area, invia la rotellina, aspetta che l'immagine si fermi e passa il
/// fotogramma a <see cref="ScrollStitcher"/>. Le eccezioni salgono al chiamante; il cursore torna sempre al suo posto.
/// </summary>
internal static class ScrollCapture
{
    private const int StartDelayMs = 100, PollMs = 30, StableTimeoutMs = 600, RetryDelayMs = 800;
    private const int CursorInset = 8, MoveTolerance = 4, StripAt96Dpi = 24;

    public static async Task<ScrollOutcome> RunAsync(Rectangle region, int maxHeight)
    {
        var timer = Stopwatch.StartNew();
        User32.GetCursorPos(out POINT original);
        var placed = new Point(region.Left + CursorInset, region.Top + region.Height / 2);
        var progress = new ScrollProgress(region);
        ScrollStitcher? stitcher = null;
        int steps = 0;
        try
        {
            // Il cursore va al suo posto prima del primo fotogramma: un'evidenziazione al passaggio del mouse
            // compare già nel primo fotogramma e non viene scambiata per uno scorrimento
            User32.SetCursorPos(placed.X, placed.Y);
            progress.Show();
            await Task.Delay(StartDelayMs);
            using (var first = ScreenGrabber.CaptureVirtualScreen(region))
            {
                stitcher = new ScrollStitcher(first.Bitmap, maxHeight, StripWidth(region));
            }
            progress.Report(stitcher.Height);

            ScrollStop reason;
            int notches = 1, expected = 0;
            while (true)
            {
                if (UserStopped(placed)) { reason = ScrollStop.User; break; }
                SendWheel(notches);

                var step = await AddStableFrameAsync(stitcher, region, placed, expected);
                if (step is null) { reason = ScrollStop.User; break; }
                if (step == StitchStep.NoChange)
                {
                    // Fine del contenuto o caricamento lento: si aspetta e si riprova una volta
                    if (!await DelayAsync(RetryDelayMs, placed)) { reason = ScrollStop.User; break; }
                    using var again = ScreenGrabber.CaptureVirtualScreen(region);
                    step = stitcher.Add(again.Bitmap, expected);
                    if (step == StitchStep.NoChange) { reason = steps == 0 ? ScrollStop.NoScroll : ScrollStop.End; break; }
                }
                if (step == StitchStep.NoMatch) { reason = ScrollStop.NoMatch; break; }

                steps++;
                progress.Report(stitcher.Height);
                if (step == StitchStep.LimitReached) { reason = ScrollStop.Limit; break; }

                int perNotch = stitcher.LastShift / notches;
                notches = NextNotches(stitcher.LastShift, notches, stitcher.CentralHeight);
                expected = perNotch * notches;
            }

            Log.Info($"Scorrimento {stitcher.Height} px in {steps} passi, {timer.ElapsedMilliseconds} ms, arresto {reason}");
            return new ScrollOutcome(stitcher.Compose(), reason, WindowAt(region));
        }
        finally
        {
            User32.SetCursorPos(original.X, original.Y);
            progress.Close();
            progress.Dispose();
            stitcher?.Dispose();
        }
    }

    /// <summary>Scatti di rotellina per scorrere circa 2/3 della zona centrale; almeno 1, anche se il passo è ignoto.</summary>
    internal static int NotchesFor(int pixelsPerNotch, int centralHeight) =>
        pixelsPerNotch <= 0 ? 1 : Math.Max(1, centralHeight * 2 / 3 / pixelsPerNotch);

    /// <summary>
    /// Scatti per il prossimo passo, dallo spostamento appena misurato. Al massimo il doppio dei precedenti: un passo parziale
    /// (fine pagina, scorrimento animato interrotto) non deve far partire centinaia di scatti che supererebbero la sovrapposizione.
    /// </summary>
    internal static int NextNotches(int lastShift, int sentNotches, int centralHeight)
    {
        int sent = Math.Max(1, sentNotches);
        return Math.Min(NotchesFor(lastShift / sent, centralHeight), 2 * sent);
    }

    /// <summary>Vero se il cursore si è allontanato di più di 4 px da dove l'abbiamo messo: l'utente ha preso il controllo.</summary>
    internal static bool MouseMoved(Point placed, Point now)
    {
        int dx = now.X - placed.X, dy = now.Y - placed.Y;
        return dx * dx + dy * dy > MoveTolerance * MoveTolerance;
    }

    /// <summary>Cattura ogni 30 ms finché due catture consecutive coincidono (al massimo 600 ms), poi passa l'ultima allo stitcher. null se l'utente ha fermato.</summary>
    private static async Task<StitchStep?> AddStableFrameAsync(ScrollStitcher stitcher, Rectangle region, Point placed, int expected)
    {
        var waited = Stopwatch.StartNew();
        if (!await DelayAsync(PollMs, placed)) return null;
        var previous = ScreenGrabber.CaptureVirtualScreen(region);
        try
        {
            while (waited.ElapsedMilliseconds < StableTimeoutMs)
            {
                if (!await DelayAsync(PollMs, placed)) return null;
                var current = ScreenGrabber.CaptureVirtualScreen(region);
                bool stable = ScrollStitcher.Same(previous.Bitmap, current.Bitmap);
                previous.Dispose();
                previous = current;
                if (stable) break;
            }
            return stitcher.Add(previous.Bitmap, expected);
        }
        finally
        {
            previous.Dispose();
        }
    }

    /// <summary>Attende controllando Esc e il mouse; false se l'utente ha fermato la cattura.</summary>
    private static async Task<bool> DelayAsync(int milliseconds, Point placed)
    {
        await Task.Delay(milliseconds);
        return !UserStopped(placed);
    }

    private static bool UserStopped(Point placed)
    {
        if ((User32.GetAsyncKeyState(User32.VK_ESCAPE) & 0x8000) != 0) return true;
        return User32.GetCursorPos(out POINT now) && MouseMoved(placed, new Point(now.X, now.Y));
    }

    private static unsafe void SendWheel(int notches)
    {
        var input = new INPUT
        {
            type = User32.INPUT_MOUSE,
            mi = new MOUSEINPUT { dwFlags = User32.MOUSEEVENTF_WHEEL, mouseData = -User32.WHEEL_DELTA },
        };
        for (int i = 0; i < notches; i++)
        {
            if (User32.SendInput(1, &input, sizeof(INPUT)) != 1) Log.Warn("SendInput della rotellina non riuscito");
        }
    }

    /// <summary>Larghezza della striscia della barra di scorrimento: 24 px a 96 DPI, scalata col DPI del monitor dell'area.</summary>
    private static int StripWidth(Rectangle region)
    {
        var center = new POINT { X = region.Left + region.Width / 2, Y = region.Top + region.Height / 2 };
        IntPtr monitor = User32.MonitorFromPoint(center, User32.MONITOR_DEFAULTTONEAREST);
        uint dpi = 96;
        if (monitor == IntPtr.Zero || User32.GetDpiForMonitor(monitor, User32.MDT_EFFECTIVE_DPI, out dpi, out _) < 0) dpi = 96;
        return (int)Math.Round(StripAt96Dpi * dpi / 96.0);
    }

    private static IntPtr WindowAt(Rectangle region)
    {
        var center = new POINT { X = region.Left + region.Width / 2, Y = region.Top + region.Height / 2 };
        return User32.GetAncestor(User32.WindowFromPoint(center), User32.GA_ROOT);
    }
}
