using System.Runtime.InteropServices;

namespace SnapEight.Native;

/// <summary>Attributi delle finestre di Windows 11: barra del titolo scura, angoli arrotondati, colore del bordo.</summary>
internal static partial class Dwm
{
    private const int UseImmersiveDarkMode = 20, WindowCornerPreference = 33, BorderColor = 34, CaptionColor = 35;
    private const int CornerRound = 2;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmFlush();

    /// <summary>Aspetta il prossimo fotogramma dello schermo (mai dal thread dell'interfaccia: blocca).</summary>
    public static void WaitFrame()
    {
        if (DwmFlush() != 0) Thread.Sleep(8);
    }

    // Su Windows 10 questi attributi non esistono: la chiamata fallisce e non succede nulla
    public static void SetDarkTitleBar(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref value, sizeof(int));
    }

    public static void SetRoundCorners(IntPtr hwnd)
    {
        int value = CornerRound;
        _ = DwmSetWindowAttribute(hwnd, WindowCornerPreference, ref value, sizeof(int));
    }

    public static void SetBorderColor(IntPtr hwnd, Color color)
    {
        int value = color.R | color.G << 8 | color.B << 16;
        _ = DwmSetWindowAttribute(hwnd, BorderColor, ref value, sizeof(int));
    }

    /// <summary>Colore della barra del titolo (Windows 11), per farla continuare nel fondo della finestra.</summary>
    public static void SetCaptionColor(IntPtr hwnd, Color color)
    {
        int value = color.R | color.G << 8 | color.B << 16;
        _ = DwmSetWindowAttribute(hwnd, CaptionColor, ref value, sizeof(int));
    }

    /// <summary>Barre di scorrimento e intestazioni scure (o chiare) per liste e pannelli.</summary>
    public static void SetScrollBarTheme(IntPtr hwnd, bool dark) =>
        _ = SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null);
}
