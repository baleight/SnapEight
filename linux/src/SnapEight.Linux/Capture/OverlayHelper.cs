using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnapEight.App;
using SnapEight.Capture.Scroll;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Output;

namespace SnapEight.Capture;

internal sealed class HelperRect
{
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
    public Rectangle ToRectangle() => new(X, Y, W, H);
}

internal sealed class HelperImage
{
    [JsonPropertyName("output")] public string Output { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
    [JsonPropertyName("logical")] public HelperRect Logical { get; set; } = new();
}

internal sealed class HelperResult
{
    /// <summary>region | window | cancel | grab</summary>
    [JsonPropertyName("result")] public string Result { get; set; } = "";
    [JsonPropertyName("output")] public string Output { get; set; } = "";
    [JsonPropertyName("region")] public HelperRect Region { get; set; } = new();
    [JsonPropertyName("logical")] public HelperRect Logical { get; set; } = new();
    [JsonPropertyName("scale")] public double Scale { get; set; } = 1;
    [JsonPropertyName("cursor")] public bool Cursor { get; set; }
    [JsonPropertyName("ocr")] public bool Ocr { get; set; }
    [JsonPropertyName("images")] public List<HelperImage> Images { get; set; } = [];
    [JsonPropertyName("grabMs")] public double GrabMs { get; set; }
    [JsonPropertyName("shownMs")] public double ShownMs { get; set; }
}

/// <summary>La risposta a un comando della cattura a scorrimento.</summary>
internal sealed class HelperStep
{
    [JsonPropertyName("stop")] public bool Stop { get; set; }
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
}

[JsonSerializable(typeof(HelperStep))]
[JsonSerializable(typeof(HelperResult))]
internal sealed partial class HelperJson : JsonSerializerContext;

/// <summary>Un monitor fotografato: pixel veri e posizione nel desktop.</summary>
internal sealed record Shot(string Output, Bitmap Image, Rectangle Logical) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

/// <summary>
/// Il programma in Rust che parla con Wayland (cartella <c>overlay/</c>): fotografa i monitor e mostra l'overlay di selezione.
/// Risponde con una riga di JSON; i pixel passano da un file nella cartella privata dell'utente, che sta in memoria.
/// </summary>
internal static class OverlayHelper
{
    public const string Name = "snapeight-overlay";

    /// <summary>Accanto al programma (pacchetto e build), altrimenti nel PATH.</summary>
    public static string Path { get; } = new[]
    {
        System.IO.Path.Combine(AppContext.BaseDirectory, Name),
        "/usr/lib/snapeight/" + Name,
    }.FirstOrDefault(File.Exists) ?? Name;

    internal static string TempPath() => System.IO.Path.Combine(SingleInstance.RuntimeFolder, "shot-" + Guid.NewGuid().ToString("N"));

    private static async Task<HelperResult> RunAsync(IEnumerable<string> args)
    {
        var result = await Tools.RunAsync(Path, args).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new IOException(L.T("capture.helperFailed", result.Error));
        return JsonSerializer.Deserialize(result.Output, HelperJson.Default.HelperResult) ?? throw new IOException("Risposta dell'overlay vuota");
    }

    /// <summary>L'overlay di selezione. L'immagine c'è solo se l'utente ha scelto una regione.</summary>
    public static async Task<(HelperResult Result, Bitmap? Image)> SelectAsync(bool cursor, bool magnifier, bool ocr, bool regionOnly)
    {
        string path = TempPath();
        var accent = Theme.Current.Accent;
        List<string> args = ["select", "--out", path, "--accent", $"{accent.R:X2}{accent.G:X2}{accent.B:X2}"];
        if (cursor) args.Add("--cursor");
        if (!magnifier) args.Add("--no-magnifier");
        if (ocr) args.Add("--ocr");
        if (regionOnly) args.Add("--region-only");
        try
        {
            var result = await RunAsync(args).ConfigureAwait(false);
            Log.Info($"Overlay visibile in {result.ShownMs:0} ms (cattura schermo {result.GrabMs:0} ms): {result.Result}");
            return (result, result.Result == "region" ? await ReadAsync(path, result.Region.W, result.Region.H).ConfigureAwait(false) : null);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Fotografa un monitor, o tutti con <paramref name="output"/> null.</summary>
    public static async Task<List<Shot>> GrabAsync(string? output, bool cursor)
    {
        string path = TempPath();
        List<string> args = ["grab", "--out", path];
        if (output is not null) args.AddRange(["--output", output]);
        if (cursor) args.Add("--cursor");
        var shots = new List<Shot>();
        try
        {
            foreach (var image in (await RunAsync(args).ConfigureAwait(false)).Images)
                shots.Add(new Shot(image.Output, await ReadAsync(image.Path, image.W, image.H).ConfigureAwait(false), image.Logical.ToRectangle()));
            return shots;
        }
        catch
        {
            shots.ForEach(s => s.Dispose());
            throw;
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(SingleInstance.RuntimeFolder, System.IO.Path.GetFileName(path) + ".*")) File.Delete(file);
        }
    }

    /// <summary>Il puntatore e il monitor che lo contiene, in coordinate logiche del monitor; null se non si trova.</summary>
    public static async Task<(Point Pointer, Size Screen)?> PointerAsync()
    {
        try
        {
            var r = await RunAsync(["pointer"]).ConfigureAwait(false);
            return (new Point(r.Region.X, r.Region.Y), new Size(r.Logical.W, r.Logical.H));
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            Log.Warn("Posizione del puntatore non trovata: " + ex.Message);
            return null;
        }
    }

    /// <summary>Conto alla rovescia sul monitor attivo; falso se l'utente lo annulla con un clic.</summary>
    public static async Task<bool> CountdownAsync(int milliseconds, string text)
    {
        List<string> args = ["countdown", "--ms", milliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "--text", text];
        if (await Compositor.FocusedOutputAsync().ConfigureAwait(false) is { } output) args.AddRange(["--output", output]);
        return (await RunAsync(args).ConfigureAwait(false)).Result != "cancel";
    }

    /// <summary>I pixel B, G, R, A di un file, senza passare da una codifica.</summary>
    internal static async Task<Bitmap> ReadAsync(string path, int width, int height)
    {
        ImageWriter.CheckSize(width, height);
        byte[] bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        if (bytes.Length != (long)width * height * 4) throw new InvalidDataException("Immagine dell'overlay incompleta");
        var bitmap = new Bitmap(width, height);
        var pixels = bitmap.Writable();
        for (int y = 0; y < height; y++) Marshal.Copy(bytes, y * width * 4, pixels.GetPixels() + (nint)y * pixels.RowBytes, width * 4);
        return bitmap;
    }
}

/// <summary>L'helper che resta aperto durante la cattura a scorrimento: un comando per riga, una risposta per comando.</summary>
internal sealed class ScrollSession : IScrollSource, IDisposable
{
    private readonly Process _process;
    private readonly string _path = OverlayHelper.TempPath();

    public ScrollSession(string output, Rectangle region, string text)
    {
        var info = new ProcessStartInfo(OverlayHelper.Path) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in (string[])["scroll", "--out", _path, "--output", output, "--region", $"{region.X},{region.Y},{region.Width},{region.Height}", "--text", text])
            info.ArgumentList.Add(arg);
        _process = Process.Start(info) ?? throw new InvalidOperationException("Overlay non avviato");
    }

    public bool Stopped { get; private set; }

    private async Task<HelperStep> SendAsync(string command)
    {
        try
        {
            await _process.StandardInput.WriteLineAsync(command);
            await _process.StandardInput.FlushAsync();
        }
        catch (IOException)
        {
            // L'helper si è chiuso: il motivo è nello standard error, letto qui sotto
        }
        if (await _process.StandardOutput.ReadLineAsync() is not { } line)
            throw new IOException(L.T("capture.helperFailed", (await _process.StandardError.ReadToEndAsync()).Trim()));
        var step = JsonSerializer.Deserialize(line, HelperJson.Default.HelperStep)!;
        Stopped |= step.Stop;
        return step;
    }

    public async Task<Bitmap> GrabAsync()
    {
        var step = await SendAsync("grab");
        return await OverlayHelper.ReadAsync(_path, step.W, step.H);
    }

    public Task WheelAsync(int notches) => SendAsync("wheel " + notches);
    public Task ReportAsync(int height) => SendAsync("height " + height);

    public void Dispose()
    {
        try
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(1000)) _process.Kill();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Già finito
        }
        _process.Dispose();
        File.Delete(_path);
    }
}
