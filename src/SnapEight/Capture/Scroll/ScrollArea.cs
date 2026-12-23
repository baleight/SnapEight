using System.Collections.Concurrent;
using System.Diagnostics;
using SnapEight.App;
using SnapEight.Native;

namespace SnapEight.Capture.Scroll;

/// <summary>Posizione di un'area in pixel dall'inizio del contenuto e posizione massima raggiungibile.</summary>
internal readonly record struct ScrollPosition(double Top, double Max);

/// <summary>Un'area che scorre in verticale, trovata con UI Automation. <see cref="Bounds"/> è la parte visibile sullo schermo.</summary>
internal sealed class ScrollArea(IntPtr window, Rectangle bounds, int fullHeight, double viewSize, ComHandle element)
{
    /// <summary>Sotto queste misure non è un'area da catturare: testi troncati, elenchi a discesa, campi.</summary>
    private const int MinWidth = 120, MinHeight = 100;
    private const double MaxViewSize = 99.5;

    public IntPtr Window { get; } = window;
    public Rectangle Bounds { get; } = bounds;

    /// <summary>Lunghezza stimata di tutto il contenuto in pixel.</summary>
    public int ContentHeight { get; } = (int)Math.Round(fullHeight * 100 / viewSize);

    /// <summary>L'area della finestra, ritagliata a ciò che si vede; null se è troppo piccola o non ha niente da far scorrere.</summary>
    public static ScrollArea? From(WindowInfo window, UiScrollable found)
    {
        var visible = Rectangle.Intersect(found.Bounds, window.Bounds);
        // Una finestra può finire sotto la barra delle applicazioni, che non deve entrare nell'immagine (a schermo intero invece la copre)
        var screen = Screen.FromRectangle(visible);
        if (screen.Bounds.Contains(visible) && !window.Bounds.Contains(screen.Bounds)) visible.Intersect(screen.WorkingArea);
        if (visible.Width < MinWidth || visible.Height < MinHeight || found.ViewSize is <= 0 or > MaxViewSize) return null;
        return new ScrollArea(window.Handle, visible, found.Bounds.Height, found.ViewSize, found.Element);
    }

    /// <summary>Dov'è adesso; null se il programma non risponde. La lunghezza si rilegge ogni volta: molte pagine si allungano scorrendo.</summary>
    public Task<ScrollPosition?> ReadAsync() => Task.Run(() =>
        UiAutomation.ReadScroll(element) is { } now ? ToPixels(now.Percent, now.ViewSize, fullHeight) : null);

    /// <summary>Scorre fino alla posizione data in pixel; false se il programma non lo permette.</summary>
    public Task<bool> ScrollToAsync(double top) => Task.Run(() =>
        UiAutomation.ReadScroll(element) is { } now && ToPixels(now.Percent, now.ViewSize, fullHeight) is { Max: > 0 } position
        && UiAutomation.SetScroll(element, top * 100 / position.Max));

    internal static ScrollPosition? ToPixels(double percent, double viewSize, int height)
    {
        if (viewSize <= 0) return null;
        double max = Math.Max(0, height * 100 / viewSize - height);
        return new ScrollPosition(Math.Clamp(percent, 0, 100) / 100 * max, max);
    }
}

/// <summary>Cerca le aree che scorrono nelle finestre visibili, senza bloccare l'interfaccia.</summary>
internal static class ScrollAreaFinder
{
    // I browser preparano l'albero di accessibilità solo quando qualcuno lo chiede: la prima lettura è spesso vuota
    private const int FirstPauseMs = 300, MaxPauseMs = 1500, SearchingMs = 6000;

    /// <summary>Ripete la ricerca finché l'overlay è aperto, sempre più di rado; <paramref name="found"/> riceve l'elenco completo quando cambia, sul thread
    /// chiamante, e se vale ancora la pena aspettare.</summary>
    public static async Task SearchAsync(IReadOnlyList<WindowInfo> windows, Action<List<ScrollArea>, bool> found, CancellationToken cancel)
    {
        var timer = Stopwatch.StartNew();
        List<Rectangle>? before = null;
        bool wasSearching = true;
        for (int pause = FirstPauseMs; ; pause = Math.Min(MaxPauseMs, pause * 3 / 2))
        {
            var areas = await Task.Run(() => FindAll(windows), cancel);
            cancel.ThrowIfCancellationRequested();
            var bounds = areas.ConvertAll(a => a.Bounds);
            bool searching = timer.ElapsedMilliseconds < SearchingMs;
            if (before is null || searching != wasSearching || !bounds.SequenceEqual(before))
            {
                Log.Info($"Aree che scorrono: {areas.Count} dopo {timer.ElapsedMilliseconds} ms");
                found(areas, searching);
            }
            (before, wasSearching) = (bounds, searching);
            await Task.Delay(pause, cancel);
        }
    }

    internal static List<ScrollArea> FindAll(IReadOnlyList<WindowInfo> windows)
    {
        var byWindow = new ConcurrentDictionary<IntPtr, List<ScrollArea>>();
        Parallel.ForEach(windows, window =>
        {
            try
            {
                var areas = new List<ScrollArea>();
                foreach (var item in UiAutomation.FindVerticallyScrollable(window.Handle))
                {
                    if (ScrollArea.From(window, item) is not { } area || areas.Exists(a => a.Bounds == area.Bounds)) continue;
                    if (IsVisible(windows, window, area.Bounds)) areas.Add(area);
                }
                byWindow[window.Handle] = areas;
            }
            catch (Exception ex)
            {
                Log.Error("Ricerca delle aree che scorrono fallita", ex);
            }
        });
        return windows.SelectMany(w => byWindow.TryGetValue(w.Handle, out var areas) ? areas : []).ToList();
    }

    /// <summary>Vero se almeno un quarto dei punti di una griglia non è coperto da altre finestre.</summary>
    internal static bool IsVisible(IReadOnlyList<WindowInfo> windows, WindowInfo window, Rectangle bounds)
    {
        const int side = 6;
        int visible = 0;
        for (int i = 0; i < side * side; i++)
        {
            var point = new Point(bounds.X + bounds.Width * (2 * (i % side) + 1) / (2 * side), bounds.Y + bounds.Height * (2 * (i / side) + 1) / (2 * side));
            if (ReferenceEquals(WindowFinder.TopMostAt(windows, point), window)) visible++;
        }
        return visible * 4 >= side * side;
    }

    /// <summary>Le aree sotto il punto, dalla più piccola alla più grande, solo della finestra che si vede lì.</summary>
    public static List<ScrollArea> At(IReadOnlyList<ScrollArea> areas, IReadOnlyList<WindowInfo> windows, Point point)
    {
        if (WindowFinder.TopMostAt(windows, point) is not { } window) return [];
        return areas.Where(a => a.Window == window.Handle && a.Bounds.Contains(point)).OrderBy(a => (long)a.Bounds.Width * a.Bounds.Height).ToList();
    }
}
