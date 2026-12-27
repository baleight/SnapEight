using SnapEight.Native;

namespace SnapEight.App;

/// <summary>Le notifiche del desktop, al posto dei fumetti del tray di Windows.</summary>
internal static class Notifier
{
    public static void Show(string title, string text, bool error = false) => _ = SendAsync(title, text, error);

    private static async Task SendAsync(string title, string text, bool error)
    {
        if (error) Log.Warn("Notifica: " + title + " - " + text);
        try
        {
            // Il server interpreta un po' di HTML nel testo: si neutralizza
            string body = text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            await Tools.RunAsync("notify-send",
                ["--app-name=SnapEight", "--icon=" + (error ? "dialog-error" : "snapeight"), "--expire-time=5000", "--", title, body]).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Notifica non mostrata", ex);
        }
    }
}
