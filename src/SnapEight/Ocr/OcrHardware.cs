using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using SnapEight.Native;

namespace SnapEight.Ocr;

/// <summary>Quanto va veloce il riconoscimento migliorato su questo PC.</summary>
internal enum OcrSpeed { Fast, Slower, VerySlow }

/// <summary>Il risultato della prova fatta dopo l'installazione: i tempi dei due motori sulla stessa immagine.</summary>
internal sealed record OcrBenchmark(long EnhancedMs, long WindowsMs);

/// <summary>
/// Dice all'utente cosa aspettarsi dal riconoscimento migliorato: prima dell'installazione una stima dal processore,
/// dopo una prova vera (un'immagine di testo come una schermata, letta dai due motori).
/// </summary>
internal static class OcrHardware
{
    // Tempi della prova (ms): sotto il primo è veloce quanto basta per non accorgersene, sopra il secondo si aspetta
    private const long FastBelow = 500, VerySlowAbove = 2000;
    internal const string SampleToken = "48213";

    public static int Threads => Environment.ProcessorCount;

    public static bool HasAvx2 => Avx2.IsSupported;

    public static double RamGb => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024d * 1024 * 1024);

    public static string CpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string name && name.Trim().Length > 0) return name.Trim();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Resta il nome generico
        }
        return "CPU";
    }

    /// <summary>Stima prima di installare. Non promette mai "veloce": quello lo dice solo la prova.</summary>
    public static OcrSpeed Estimate() => Estimate(Threads, HasAvx2, RamGb);

    internal static OcrSpeed Estimate(int threads, bool avx2, double ramGb) =>
        !avx2 || threads < 4 || ramGb < 3.5 ? OcrSpeed.VerySlow : OcrSpeed.Slower;

    public static OcrSpeed Classify(long milliseconds) =>
        milliseconds <= FastBelow ? OcrSpeed.Fast : milliseconds <= VerySlowAbove ? OcrSpeed.Slower : OcrSpeed.VerySlow;

    /// <summary>Un'immagine come una schermata: 1280×720, una ventina di righe su due colonne.</summary>
    internal static Bitmap CreateSample()
    {
        var bitmap = new Bitmap(1280, 720);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var font = new Font("Segoe UI", 15f, GraphicsUnit.Pixel);
        for (int row = 0; row < 22; row++)
        {
            int y = 20 + row * 31;
            g.DrawString($"Riga {row + 1:00} Codice cliente {SampleToken} sede di Modena", font, Brushes.Black, 24, y);
            g.DrawString($"Totale {1250 + row},00 EUR", font, Brushes.Black, 900, y);
        }
        return bitmap;
    }

    /// <summary>
    /// Prova i due motori sulla stessa immagine. Lancia <see cref="OnnxException"/> se il riconoscimento migliorato non
    /// funziona su questo PC (runtime mancante o troppo vecchio, modello rifiutato, testo non letto).
    /// </summary>
    public static async Task<OcrBenchmark> BenchmarkAsync(string folder, PaddleModel model, string? languageTag)
    {
        using var sample = CreateSample();
        var pixels = PixelImage.From(sample);
        long enhanced = await Task.Run(() =>
        {
            // La prima volta carica i modelli: si misura la seconda
            PaddleOcr.Recognize(pixels, folder, model);
            var timer = Stopwatch.StartNew();
            var lines = PaddleOcr.Recognize(pixels, folder, model);
            long elapsed = timer.ElapsedMilliseconds;
            if (!OcrLayout.Text(lines).Contains(SampleToken, StringComparison.Ordinal)) throw new OnnxException("il testo di prova non è stato letto");
            return elapsed;
        });

        long windows = 0;
        try
        {
            await WindowsOcr.RecognizeLinesAsync(sample, languageTag);
            var timer = Stopwatch.StartNew();
            await WindowsOcr.RecognizeLinesAsync(sample, languageTag);
            windows = timer.ElapsedMilliseconds;
        }
        catch (OcrUnavailableException)
        {
            // Nessuna lingua di Windows: il confronto non c'è
        }
        return new OcrBenchmark(enhanced, windows);
    }
}
