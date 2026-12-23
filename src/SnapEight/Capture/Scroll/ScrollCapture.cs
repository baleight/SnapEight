using System.Diagnostics;
using SnapEight.App;
using SnapEight.Native;

namespace SnapEight.Capture.Scroll;

/// <summary>Perché la cattura a scorrimento si è fermata.</summary>
internal enum ScrollStop { End, User, Limit, NoMatch, NoScroll }

/// <summary>Immagine composta, motivo dell'arresto e finestra radice sotto il centro dell'area (per titolo e processo).</summary>
internal sealed record ScrollOutcome(Bitmap Image, ScrollStop Reason, IntPtr Window);

/// <summary>
/// Il ciclo della cattura a scorrimento: cattura l'area, la fa scorrere, aspetta che l'immagine si fermi e passa il
/// fotogramma a <see cref="ScrollStitcher"/>. Se l'area è stata trovata con UI Automation la sposta quella, che dice anche di
/// quanto; altrimenti, o se il programma non lo permette, si usa la rotellina. Si ferma con Esc o con un clic: muovere il mouse
/// non conta. Le eccezioni salgono al chiamante; il cursore e, per la pagina intera, il contenuto tornano al loro posto.
/// </summary>
internal static class ScrollCapture
{
    private const int StartDelayMs = 150, PollMs = 30, StableTimeoutMs = 500, RetryDelayMs = 800, SettleTimeoutMs = 4000, SettledMs = 300, MaxStalled = 4;
    private const int CursorInset = 8, StripAt96Dpi = 24;
    /// <summary>Quanto si scorre a ogni passo: abbastanza sovrapposizione per ritrovare la giunta e il contenuto sotto gli elementi fissi.</summary>
    private const double StepRatio = 0.6;

    /// <param name="area">L'area che scorre dentro la regione, se la si conosce.</param>
    /// <param name="wholeContent">Parte dall'inizio del contenuto e alla fine lo rimette dov'era.</param>
    public static async Task<ScrollOutcome> RunAsync(Rectangle region, int maxHeight, ScrollArea? area = null, bool wholeContent = false)
    {
        var timer = Stopwatch.StartNew();
        User32.GetCursorPos(out POINT original);
        using var progress = new ScrollProgress(region);
        ScrollStitcher? stitcher = null;
        double? restore = null;
        int steps = 0;
        try
        {
            if (area is not null) User32.SetForegroundWindow(area.Window);
            // Il cursore va al suo posto prima del primo fotogramma: un'evidenziazione al passaggio del mouse
            // compare già nel primo fotogramma e non viene scambiata per uno scorrimento
            PlaceCursor(region, area is null ? CursorPlace.LeftEdge : CursorPlace.Scrollbar);
            progress.Show();
            await Task.Delay(StartDelayMs);

            var position = area is null ? null : await area.ReadAsync();
            bool drive = position is not null;
            if (wholeContent && position is { } start)
            {
                restore = start.Top;
                if (start.Top >= 1) await ScrollAndSettleAsync(area!, start.Top, 0);
            }
            using (var first = await StableFrameAsync(region))
            {
                if (first is null)
                {
                    using var now = ScreenGrabber.CaptureVirtualScreen(region);
                    return new ScrollOutcome(new Bitmap(now.Bitmap), ScrollStop.User, WindowAt(region));
                }
                stitcher = new ScrollStitcher(first.Bitmap, maxHeight, StripWidth(region));
            }
            if (area is not null) position = await area.ReadAsync();
            progress.Report(stitcher.Height);

            ScrollStop reason;
            int notches = 1, expected = 0, stalled = 0;
            double scale = 1; // Pixel veri per pixel dichiarato: corregge bordi e barre contati nell'altezza dell'area
            while (true)
            {
                if (UserStopped()) { reason = ScrollStop.User; break; }
                if (drive && position is { } from)
                {
                    PlaceCursor(region, CursorPlace.Scrollbar);
                    if (from.Top < from.Max - 1) await ScrollAndSettleAsync(area!, from.Top, Math.Min(from.Max, from.Top + stitcher.CentralHeight * StepRatio));
                }
                else
                {
                    PlaceCursor(region, area is null ? CursorPlace.LeftEdge : CursorPlace.Center);
                    SendWheel(notches);
                }

                var step = await AddAsync();
                if (step == StitchStep.NoChange)
                {
                    // Fine del contenuto o caricamento lento: si aspetta e si riprova una volta
                    if (!await DelayAsync(RetryDelayMs)) { reason = ScrollStop.User; break; }
                    double knownEnd = position?.Max ?? 0;
                    step = await AddAsync();
                    if (step == StitchStep.NoChange)
                    {
                        if (drive && position is { } at)
                        {
                            if (at.Top < at.Max - 2)
                            {
                                // La pagina si è appena allungata: si prosegue. Se il programma ignora la richiesta fin dall'inizio, rotellina
                                if (at.Max > knownEnd + 2) continue;
                                if (steps == 0)
                                {
                                    drive = false;
                                    continue;
                                }
                                // Non è la fine: una pagina pesante dichiara la nuova posizione con molto ritardo. La richiesta si può
                                // ripetere, perché parte dalla posizione dichiarata e quindi chiede lo stesso punto
                                if (++stalled <= MaxStalled) continue;
                            }
                        }
                        reason = steps == 0 ? ScrollStop.NoScroll : ScrollStop.End;
                        break;
                    }
                }
                if (step is null) { reason = ScrollStop.User; break; }
                if (step == StitchStep.NoMatch) { reason = ScrollStop.NoMatch; break; }

                steps++;
                stalled = 0;
                progress.Report(stitcher.Height);
                if (step == StitchStep.LimitReached) { reason = ScrollStop.Limit; break; }

                int perNotch = stitcher.LastShift / notches;
                notches = NextNotches(stitcher.LastShift, notches, stitcher.CentralHeight);
                expected = perNotch * notches;
            }

            Log.Info($"Scorrimento {stitcher.Height} px in {steps} passi, {timer.ElapsedMilliseconds} ms, {(drive ? "UI Automation" : "rotellina")}, arresto {reason}");
            return new ScrollOutcome(stitcher.Compose(), reason, area?.Window ?? WindowAt(region));

            // Aspetta il fotogramma e lo cuce; null se l'utente ha fermato
            async Task<StitchStep?> AddAsync()
            {
                using var frame = await StableFrameAsync(region);
                if (frame is null) return null;
                var now = area is null ? null : await area.ReadAsync();
                double declared = now is { } n && position is { } p ? n.Top - p.Top : 0;
                bool moved = declared >= 1;
                // Fermo secondo il programma: quello che cambia è un video o un'animazione, non lo scorrimento
                var result = drive && !moved ? StitchStep.NoChange
                    : stitcher.Add(frame.Bitmap, moved ? (int)Math.Round(declared * scale) : expected, moved);
                if (now is not null && (result != StitchStep.NoChange || drive)) position = now;
                if (result == StitchStep.Appended && moved && stitcher.LastShiftMeasured && Math.Abs(stitcher.LastShift / declared - 1) < 0.05) scale = stitcher.LastShift / declared;
                return result;
            }
        }
        finally
        {
            User32.SetCursorPos(original.X, original.Y);
            if (restore is { } top) await area!.ScrollToAsync(top);
            progress.Close();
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

    /// <summary>Cattura ogni 30 ms finché due catture consecutive coincidono (al massimo 500 ms) e restituisce l'ultima. null se l'utente ha fermato.</summary>
    private static async Task<DibSurface?> StableFrameAsync(Rectangle region)
    {
        var waited = Stopwatch.StartNew();
        if (!await DelayAsync(PollMs)) return null;
        var previous = ScreenGrabber.CaptureVirtualScreen(region);
        while (waited.ElapsedMilliseconds < StableTimeoutMs)
        {
            if (!await DelayAsync(PollMs))
            {
                previous.Dispose();
                return null;
            }
            var current = ScreenGrabber.CaptureVirtualScreen(region);
            bool stable = ScrollStitcher.Same(previous.Bitmap, current.Bitmap);
            previous.Dispose();
            previous = current;
            if (stable) break;
        }
        return previous;
    }

    /// <summary>
    /// Scorre fino a <paramref name="target"/> e aspetta di esserci: i browser aggiornano la posizione dichiarata in ritardo e
    /// alcune pagine scorrono con un'animazione. Smette se la posizione non cambia più.
    /// </summary>
    private static async Task ScrollAndSettleAsync(ScrollArea area, double from, double target)
    {
        if (!await area.ScrollToAsync(target)) return;
        var waited = Stopwatch.StartNew();
        double last = from;
        long changed = 0;
        while (waited.ElapsedMilliseconds < SettleTimeoutMs)
        {
            if (!await DelayAsync(PollMs) || await area.ReadAsync() is not { } now) return;
            if (Math.Abs(now.Top - last) >= 1) (last, changed) = (now.Top, waited.ElapsedMilliseconds);
            bool moved = Math.Abs(last - from) >= 1;
            if (moved && Math.Abs(last - target) < 2) return;
            if (waited.ElapsedMilliseconds - changed > (moved ? SettledMs : RetryDelayMs)) return;
        }
    }

    /// <summary>Attende controllando Esc e i clic; false se l'utente ha fermato la cattura.</summary>
    private static async Task<bool> DelayAsync(int milliseconds)
    {
        for (int left = milliseconds; left > 0; left -= PollMs)
        {
            await Task.Delay(Math.Min(left, PollMs));
            if (UserStopped()) return false;
        }
        return true;
    }

    private static bool UserStopped() => IsDown(User32.VK_ESCAPE) || IsDown(User32.VK_LBUTTON) || IsDown(User32.VK_RBUTTON);

    private static bool IsDown(int key) => (User32.GetAsyncKeyState(key) & 0x8000) != 0;

    private enum CursorPlace { LeftEdge, Center, Scrollbar }

    /// <summary>
    /// Per la rotellina il cursore sta dentro il contenuto: vicino al bordo sinistro o, in un'area trovata, al centro, lontano da un
    /// menu laterale che scorre per conto suo. Se non serve la rotellina sta sulla barra di scorrimento: lì non passa sopra i
    /// collegamenti, che aprirebbero suggerimenti ed evidenziazioni.
    /// </summary>
    private static void PlaceCursor(Rectangle region, CursorPlace place) => User32.SetCursorPos(place switch
    {
        CursorPlace.LeftEdge => region.Left + CursorInset,
        CursorPlace.Center => region.Left + region.Width / 2,
        _ => region.Right - CursorInset,
    }, region.Top + region.Height / 2);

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
