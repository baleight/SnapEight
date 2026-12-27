using System.Text;
using SnapEight.App;
using SnapEight.Native;

namespace SnapEight.Output;

/// <summary>
/// Appunti con wl-copy e wl-paste: funzionano anche quando il programma è solo nel tray (Wayland darebbe gli appunti solo
/// alla finestra attiva) e il contenuto resta disponibile dopo la chiusura.
/// </summary>
internal static class Clipboard
{
    private static async Task CopyAsync(byte[] data, string type)
    {
        // wl-copy resta attivo in background e terrebbe aperto lo standard output: non si legge
        string path = Tools.Find("wl-copy") ?? throw new FileNotFoundException(Localization.L.T("tool.missing", "wl-copy (wl-clipboard)"));
        var info = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardInput = true };
        info.ArgumentList.Add("--type");
        info.ArgumentList.Add(type);
        using var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("wl-copy non avviato");
        await process.StandardInput.BaseStream.WriteAsync(data).ConfigureAwait(false);
        process.StandardInput.Close();
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0) throw new IOException("wl-copy: codice " + process.ExitCode);
    }

    public static Task SetTextAsync(string text) => CopyAsync(Encoding.UTF8.GetBytes(text), "text/plain;charset=utf-8");

    public static Task SetPngAsync(byte[] png) => CopyAsync(png, "image/png");

    /// <summary>Segnala che gli oggetti dell'editor sono stati copiati (gli oggetti restano in memoria).</summary>
    public static Task SetMarkerAsync(string marker) => CopyAsync(Encoding.UTF8.GetBytes(marker), marker);

    public static async Task<string[]> TypesAsync()
    {
        var result = await Tools.RunAsync("wl-paste", ["--list-types"]).ConfigureAwait(false);
        return result.ExitCode == 0 ? result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
    }

    public static async Task<byte[]?> ReadAsync(string type)
    {
        var result = await Tools.RunAsync("wl-paste", ["--no-newline", "--type", type]).ConfigureAwait(false);
        return result.ExitCode == 0 ? result.Output : null;
    }

    public static async Task<string?> GetTextAsync(string[] types)
    {
        string? type = types.FirstOrDefault(t => t.StartsWith("text/plain;charset=utf-8", StringComparison.OrdinalIgnoreCase))
            ?? types.FirstOrDefault(t => t is "UTF8_STRING" or "text/plain" or "STRING" or "TEXT");
        return type is null || await ReadAsync(type).ConfigureAwait(false) is not { } data ? null : Encoding.UTF8.GetString(data);
    }

    /// <summary>L'immagine negli appunti: dati PNG (o altro formato leggibile) oppure un file immagine copiato dal gestore dei file.</summary>
    public static async Task<Bitmap?> GetImageAsync(string[]? types = null)
    {
        try
        {
            types ??= await TypesAsync().ConfigureAwait(false);
            foreach (string type in (string[])["image/png", "image/webp", "image/jpeg", "image/bmp", "image/gif"])
            {
                if (!types.Contains(type)) continue;
                if (await ReadAsync(type).ConfigureAwait(false) is { Length: > 0 } data)
                {
                    if (data.Length > ImageWriter.MaxStreamBytes) throw new InvalidDataException("Immagine negli appunti troppo grande");
                    return ImageWriter.Load(data);
                }
            }
            if ((await GetFilesAsync(types).ConfigureAwait(false)).FirstOrDefault() is { } file) return ImageWriter.Load(file);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException)
        {
            Log.Error("Lettura dell'immagine dagli appunti fallita", ex);
        }
        return null;
    }

    /// <summary>I file immagine copiati dal gestore dei file.</summary>
    public static async Task<string[]> GetFilesAsync(string[] types)
    {
        if (!types.Contains("text/uri-list") || await ReadAsync("text/uri-list").ConfigureAwait(false) is not { } list) return [];
        return ParseUriList(Encoding.UTF8.GetString(list));
    }

    internal static string[] ParseUriList(string list) =>
    [
        .. list.Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith("file://", StringComparison.Ordinal))
            .Select(line => Uri.TryCreate(line, UriKind.Absolute, out var uri) ? uri.LocalPath : "")
            .Where(path => ImageWriter.IsImageFile(path) && File.Exists(path)),
    ];
}
