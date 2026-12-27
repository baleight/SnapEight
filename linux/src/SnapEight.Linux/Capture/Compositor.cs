using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Output;

namespace SnapEight.Capture;

internal sealed class NiriWindow
{
    [JsonPropertyName("id")] public ulong Id { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("app_id")] public string? AppId { get; set; }
    [JsonPropertyName("is_focused")] public bool Focused { get; set; }
    [JsonPropertyName("pid")] public int? Pid { get; set; }
    [JsonPropertyName("workspace_id")] public ulong? Workspace { get; set; }
    [JsonPropertyName("layout")] public NiriLayout? Layout { get; set; }
}

internal sealed class NiriLayout
{
    /// <summary>Posizione sul monitor delle finestre fluttuanti, in coordinate logiche.</summary>
    [JsonPropertyName("tile_pos_in_workspace_view")] public double[]? Position { get; set; }
}

internal sealed class NiriWorkspace
{
    [JsonPropertyName("id")] public ulong Id { get; set; }
    [JsonPropertyName("is_active")] public bool Active { get; set; }
}

internal sealed class NiriOutput
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("logical")] public NiriLogical? Logical { get; set; }
}

internal sealed class NiriLogical
{
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("width")] public int Width { get; set; }
    [JsonPropertyName("height")] public int Height { get; set; }
    [JsonPropertyName("scale")] public double Scale { get; set; }
}

[JsonSerializable(typeof(NiriWindow))]
[JsonSerializable(typeof(List<NiriWindow>))]
[JsonSerializable(typeof(List<NiriWorkspace>))]
[JsonSerializable(typeof(NiriOutput))]
[JsonSerializable(typeof(Dictionary<string, NiriOutput>))]
internal sealed partial class NiriJson : JsonSerializerContext;

/// <summary>
/// Ciò che Wayland non dice a un'applicazione qualunque (finestre, monitor attivo) si chiede al compositor. Oggi solo niri,
/// col suo comando <c>niri msg</c>; altrove le funzioni sulle finestre non ci sono e il resto continua a funzionare.
/// </summary>
internal static class Compositor
{
    public static bool IsNiri { get; } = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NIRI_SOCKET")) && Tools.Find("niri") is not null;

    private static async Task<T?> AskAsync<T>(string request, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        if (!IsNiri) return null;
        try
        {
            var result = await Tools.RunAsync("niri", ["msg", "--json", request]).ConfigureAwait(false);
            if (result.ExitCode == 0) return JsonSerializer.Deserialize(result.Output, type);
            Log.Warn($"niri msg {request}: {result.Error}");
        }
        catch (JsonException ex)
        {
            Log.Error("Risposta di niri non riconosciuta: " + request, ex);
        }
        return null;
    }

    public static Task<NiriWindow?> FocusedWindowAsync() => AskAsync("focused-window", NiriJson.Default.NiriWindow);

    /// <summary>L'utente sceglie una finestra con un clic; null se annulla con Esc.</summary>
    public static Task<NiriWindow?> PickWindowAsync() => AskAsync("pick-window", NiriJson.Default.NiriWindow);

    public static async Task<List<NiriWindow>> WindowsAsync() => await AskAsync("windows", NiriJson.Default.ListNiriWindow).ConfigureAwait(false) ?? [];

    private static async Task<NiriWindow?> OwnWindowAsync(string title) =>
        (await WindowsAsync().ConfigureAwait(false)).Find(w => w.Pid == Environment.ProcessId && w.Title == title);

    /// <summary>Falso solo se la nostra finestra è su un'area di lavoro che ora non si vede.</summary>
    public static async Task<bool> IsShownAsync(string title)
    {
        if (await OwnWindowAsync(title).ConfigureAwait(false) is not { Workspace: { } workspace }) return true;
        var all = await AskAsync("workspaces", NiriJson.Default.ListNiriWorkspace).ConfigureAwait(false) ?? [];
        return all.Find(w => w.Id == workspace)?.Active ?? true;
    }

    /// <summary>Porta una nostra finestra fluttuante in un punto del monitor. Un'app Wayland da sola non può: lo si chiede a niri.</summary>
    public static async Task MoveOwnWindowAsync(string title, Point target)
    {
        if (!IsNiri) return;
        // La finestra compare a niri poco dopo Show
        for (int i = 0; i < 25; i++)
        {
            if (await OwnWindowAsync(title).ConfigureAwait(false) is { Layout.Position: [var x, var y] } window)
            {
                // Spostamento relativo: le posizioni assolute di niri partono dall'area libera, non dal bordo del monitor
                int dx = (int)Math.Round(target.X - x), dy = (int)Math.Round(target.Y - y);
                if (dx != 0 || dy != 0)
                    await Tools.RunAsync("niri", ["msg", "action", "move-floating-window", "--id", window.Id.ToString(), "-x", dx.ToString("+0;-0;+0"), "-y", dy.ToString("+0;-0;+0")]).ConfigureAwait(false);
                return;
            }
            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    /// <summary>Il nome del monitor attivo (quello del mouse, di norma), o null se non si sa.</summary>
    public static async Task<string?> FocusedOutputAsync() => (await AskAsync("focused-output", NiriJson.Default.NiriOutput).ConfigureAwait(false))?.Name;

    /// <summary>I monitor accesi, da sinistra a destra.</summary>
    public static async Task<List<NiriOutput>> OutputsAsync() =>
        [.. (await AskAsync("outputs", NiriJson.Default.DictionaryStringNiriOutput).ConfigureAwait(false) ?? []).Values
            .Where(o => o.Logical is not null).OrderBy(o => o.Logical!.X).ThenBy(o => o.Logical!.Y)];

    /// <summary>L'immagine di una finestra, intera anche se coperta o fuori dallo schermo.</summary>
    public static async Task<Bitmap> CaptureWindowAsync(ulong id, bool cursor)
    {
        string path = Path.Combine(SingleInstance.RuntimeFolder, $"window-{Guid.NewGuid():N}.png");
        try
        {
            var result = await Tools.RunAsync("niri",
                ["msg", "action", "screenshot-window", "--id", id.ToString(), "--show-pointer", cursor ? "true" : "false", "--path", path]).ConfigureAwait(false);
            if (result.ExitCode != 0) throw new IOException(result.Error);
            // niri risponde subito e scrive il file dopo: si aspetta che ci sia e che sia completo
            for (int i = 0; i < 100; i++)
            {
                await Task.Delay(30).ConfigureAwait(false);
                if (File.Exists(path) && await File.ReadAllBytesAsync(path).ConfigureAwait(false) is { Length: > 12 } png && png.AsSpan(png.Length - 8, 4).SequenceEqual("IEND"u8))
                    return ImageWriter.Load(png);
            }
            throw new IOException(L.T("capture.windowTimeout"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Toglie dal titolo le parti inutili (" - Google Chrome"), secondo le espressioni regolari delle impostazioni.</summary>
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
