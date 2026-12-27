using System.Diagnostics;
using SnapEight.App;

namespace SnapEight.Capture.Scroll;

/// <summary>Perché la cattura a scorrimento si è fermata.</summary>
internal enum ScrollStop { End, User, Limit, NoMatch, NoScroll }

/// <summary>Immagine composta e motivo dell'arresto.</summary>
internal sealed record ScrollOutcome(Bitmap Image, ScrollStop Reason);

/// <summary>L'area che scorre: si fotografa, si fa scorrere e mostra l'altezza raggiunta.</summary>
internal interface IScrollSource
{
    /// <summary>Vero quando l'utente ha chiesto di fermarsi.</summary>
    bool Stopped { get; }
    Task<Bitmap> GrabAsync();
    Task WheelAsync(int notches);
    Task ReportAsync(int height);
}

/// <summary>
/// Il ciclo della cattura a scorrimento: fotografa l'area, gira la rotellina, aspetta che l'immagine si fermi e passa il
/// fotogramma a <see cref="ScrollStitcher"/>. Le eccezioni salgono al chiamante.
/// </summary>
internal static class ScrollCapture
{
    private const int StartDelayMs = 100, PollMs = 30, StableTimeoutMs = 600, RetryDelayMs = 800;
    /// <summary>Larghezza della striscia della barra di scorrimento a scala 1.</summary>
    private const int StripWidth = 24;

    public static async Task<ScrollOutcome> RunAsync(IScrollSource source, int maxHeight, double scale, Func<int, Task>? delay = null)
    {
        delay ??= Task.Delay;
        var timer = Stopwatch.StartNew();
        await delay(StartDelayMs);
        ScrollStitcher stitcher;
        using (var first = await source.GrabAsync()) stitcher = new ScrollStitcher(first, maxHeight, (int)Math.Round(StripWidth * scale));
        using (stitcher)
        {
            int steps = 0, notches = 1, expected = 0;
            ScrollStop reason;
            while (true)
            {
                if (source.Stopped) { reason = ScrollStop.User; break; }
                await source.WheelAsync(notches);

                var step = await AddStableFrameAsync(source, stitcher, expected, delay);
                if (step == StitchStep.NoChange)
                {
                    // Fine del contenuto o caricamento lento: si aspetta e si riprova una volta
                    await delay(RetryDelayMs);
                    using var again = await source.GrabAsync();
                    step = source.Stopped ? null : stitcher.Add(again, expected);
                    if (step == StitchStep.NoChange) { reason = steps == 0 ? ScrollStop.NoScroll : ScrollStop.End; break; }
                }
                if (step is null) { reason = ScrollStop.User; break; }
                if (step == StitchStep.NoMatch) { reason = ScrollStop.NoMatch; break; }

                steps++;
                await source.ReportAsync(stitcher.Height);
                if (step == StitchStep.LimitReached) { reason = ScrollStop.Limit; break; }

                int perNotch = stitcher.LastShift / notches;
                notches = NextNotches(stitcher.LastShift, notches, stitcher.CentralHeight);
                expected = perNotch * notches;
            }
            Log.Info($"Scorrimento {stitcher.Height} px in {steps} passi, {timer.ElapsedMilliseconds} ms, arresto {reason}");
            return new ScrollOutcome(stitcher.Compose(), reason);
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

    /// <summary>Fotografa ogni 30 ms finché due immagini consecutive coincidono (al massimo 600 ms), poi passa l'ultima allo stitcher. null se l'utente ha fermato.</summary>
    private static async Task<StitchStep?> AddStableFrameAsync(IScrollSource source, ScrollStitcher stitcher, int expected, Func<int, Task> delay)
    {
        var waited = Stopwatch.StartNew();
        await delay(PollMs);
        var previous = await source.GrabAsync();
        try
        {
            while (waited.ElapsedMilliseconds < StableTimeoutMs)
            {
                if (source.Stopped) return null;
                await delay(PollMs);
                var current = await source.GrabAsync();
                bool stable = ScrollStitcher.Same(previous, current);
                previous.Dispose();
                previous = current;
                if (stable) break;
            }
            return source.Stopped ? null : stitcher.Add(previous, expected);
        }
        finally
        {
            previous.Dispose();
        }
    }
}
