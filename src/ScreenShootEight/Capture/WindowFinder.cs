using System.Diagnostics;
using System.Text.RegularExpressions;
using ScreenShootEight.Native;

namespace ScreenShootEight.Capture;

/// <summary>Una finestra di primo livello vista al momento della cattura.</summary>
internal sealed class WindowInfo(IntPtr handle, Rectangle bounds, string title)
{
    private List<Rectangle>? _children;

    public IntPtr Handle { get; } = handle;
    public Rectangle Bounds { get; } = bounds;
    public string Title { get; } = title;

    /// <summary>Rettangoli delle finestre figlie visibili, letti solo quando servono.</summary>
    public IReadOnlyList<Rectangle> Children => _children ??= WindowFinder.ChildRectangles(Handle, Bounds);

    /// <summary>Le aree selezionabili sotto il punto: prima la finestra intera, poi le figlie dalla più grande alla più piccola.</summary>
    public List<Rectangle> CandidatesAt(Point screenPoint)
    {
        var result = new List<Rectangle> { Bounds };
        foreach (var child in Children.Where(c => c.Contains(screenPoint)).OrderByDescending(c => (long)c.Width * c.Height))
        {
            if (!result.Contains(child)) result.Add(child);
        }
        return result;
    }
}

internal static class WindowFinder
{
    private const int DwmwaExtendedFrameBounds = 9, DwmwaCloaked = 14;
    private const int MaxChildren = 2000;

    /// <summary>Le finestre visibili in ordine Z (la prima è quella più in alto), escluse quelle di questo processo.</summary>
    public static List<WindowInfo> Snapshot(Rectangle virtualScreen)
    {
        var result = new List<WindowInfo>(64);
        uint ownProcess = (uint)Environment.ProcessId;
        for (IntPtr h = User32.GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = User32.GetWindow(h, User32.GW_HWNDNEXT))
        {
            if (!User32.IsWindowVisible(h) || User32.IsIconic(h)) continue;
            if (User32.DwmGetWindowInt(h, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;
            if ((User32.GetWindowLongPtr(h, User32.GWL_EXSTYLE) & User32.WS_EX_TRANSPARENT) != 0) continue;
            User32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == ownProcess) continue;

            var bounds = Rectangle.Intersect(GetBounds(h), virtualScreen);
            if (bounds.Width < 2 || bounds.Height < 2) continue;
            result.Add(new WindowInfo(h, bounds, User32.GetWindowTitle(h)));
        }
        return result;
    }

    /// <summary>I bordi visibili della finestra (senza l'ombra invisibile di Windows 10/11).</summary>
    public static Rectangle GetBounds(IntPtr handle)
    {
        if (User32.DwmGetWindowRect(handle, DwmwaExtendedFrameBounds, out RECT frame, 16) == 0)
        {
            var rect = frame.ToRectangle();
            if (!rect.IsEmpty) return rect;
        }
        return User32.GetWindowRect(handle, out RECT window) ? window.ToRectangle() : Rectangle.Empty;
    }

    public static WindowInfo? TopMostAt(IReadOnlyList<WindowInfo> windows, Point screenPoint)
    {
        foreach (var window in windows)
        {
            if (window.Bounds.Contains(screenPoint)) return window;
        }
        return null;
    }

    internal static List<Rectangle> ChildRectangles(IntPtr parent, Rectangle clip)
    {
        var result = new List<Rectangle>();
        Collect(parent, clip, result);
        return result;
    }

    private static void Collect(IntPtr parent, Rectangle clip, List<Rectangle> result)
    {
        for (IntPtr h = User32.GetWindow(parent, User32.GW_CHILD); h != IntPtr.Zero && result.Count < MaxChildren; h = User32.GetWindow(h, User32.GW_HWNDNEXT))
        {
            if (!User32.IsWindowVisible(h) || !User32.GetWindowRect(h, out RECT rect)) continue;
            var bounds = Rectangle.Intersect(rect.ToRectangle(), clip);
            if (bounds.Width >= 16 && bounds.Height >= 16) result.Add(bounds);
            Collect(h, clip, result);
        }
    }

    /// <summary>Titolo e nome del processo di una finestra, per il nome del file.</summary>
    public static (string Title, string Process) Describe(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return ("", "");
        string process = "";
        try
        {
            User32.GetWindowThreadProcessId(handle, out uint pid);
            if (pid != 0)
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                process = p.ProcessName;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Debug.WriteLine(ex.Message);
        }
        return (User32.GetWindowTitle(handle), process);
    }

    /// <summary>Toglie dal titolo le parti inutili nel nome del file, per esempio " - Google Chrome".</summary>
    public static string CleanTitle(string title, IEnumerable<string> patterns)
    {
        foreach (string pattern in patterns)
        {
            try
            {
                title = Regex.Replace(title, pattern, "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                // Un modello sbagliato nelle impostazioni non deve bloccare la cattura
            }
        }
        return title.Trim();
    }
}
