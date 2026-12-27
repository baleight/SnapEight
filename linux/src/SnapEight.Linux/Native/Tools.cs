using System.Diagnostics;
using System.Text;
using SnapEight.App;

namespace SnapEight.Native;

/// <summary>Il risultato di un programma esterno.</summary>
internal sealed record ToolResult(int ExitCode, byte[] Output, string Error)
{
    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>
/// Programmi di sistema usati dall'app (wl-copy, gio, niri, tesseract…). Gli argomenti passano sempre come elenco, mai
/// attraverso una shell, e il programma si cerca solo nel PATH.
/// </summary>
internal static class Tools
{
    /// <summary>Il percorso completo di un programma del PATH, o null.</summary>
    public static string? Find(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin").Split(':')
            .Where(folder => folder.StartsWith('/'))
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);

    private static ProcessStartInfo Prepare(string name, IEnumerable<string> args)
    {
        string path = name.StartsWith('/') ? name : Find(name) ?? throw new FileNotFoundException(Localization.L.T("tool.missing", name));
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    /// <summary>Esegue un programma e ne aspetta la fine, passandogli <paramref name="input"/> sullo standard input.</summary>
    public static async Task<ToolResult> RunAsync(string name, IEnumerable<string> args, byte[]? input = null, CancellationToken cancel = default)
    {
        var info = Prepare(name, args);
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.RedirectStandardInput = true;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Avvio non riuscito: " + name);
        using var stop = cancel.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        using var output = new MemoryStream();
        var reading = process.StandardOutput.BaseStream.CopyToAsync(output, CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            if (input is not null) await process.StandardInput.BaseStream.WriteAsync(input, CancellationToken.None).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Il programma è già finito senza leggere tutto: lo dice il codice di uscita
        }
        await reading.ConfigureAwait(false);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return new ToolResult(process.ExitCode, output.ToArray(), (await error.ConfigureAwait(false)).Trim());
    }

    /// <summary>Avvia un programma e non lo aspetta (gestore dei file, suono).</summary>
    public static void Start(string name, params string[] args)
    {
        try
        {
            using var process = Process.Start(Prepare(name, args));
        }
        catch (Exception ex) when (ex is FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Programma non avviato: " + name, ex);
        }
    }
}
