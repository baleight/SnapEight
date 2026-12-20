using System.Diagnostics;
using SnapEight.App;
using SnapEight.Native;
using SnapEight.Settings;

namespace SnapEight.Ocr;

/// <summary>
/// Il riconoscimento del testo come lo vede il resto del programma: PP-OCRv5 se l'utente l'ha attivato e i modelli ci sono,
/// altrimenti (o se qualcosa va storto) il motore di Windows.
/// </summary>
internal static class TextRecognizer
{
    // Oltre questo lato PP-OCRv5 dovrebbe rimpicciolire troppo l'immagine per trovare il testo (catture a scorrimento):
    // il motore di Windows accetta immagini più grandi
    private const int EnhancedMaxSide = 6000;

    /// <summary>Le righe che si vedono nell'immagine, con ogni parola e il suo rettangolo.</summary>
    public static async Task<List<OcrLineBox>> RecognizeLinesAsync(Bitmap image, AppSettings settings)
    {
        if (settings.OcrEnhanced && Math.Max(image.Width, image.Height) <= EnhancedMaxSide)
        {
            var model = PaddleModels.ForLanguage(settings.OcrLanguage);
            string folder = PaddleModels.Folder(settings);
            if (PaddleModels.IsInstalled(folder, model))
            {
                try
                {
                    var timer = Stopwatch.StartNew();
                    var pixels = PixelImage.From(image);
                    var lines = await Task.Run(() => PaddleOcr.Recognize(pixels, folder, model));
                    Log.Info($"PP-OCRv5 ({model.Id}) {image.Width}x{image.Height}: {timer.ElapsedMilliseconds} ms ({PaddleOcr.LastProfile})");
                    return lines;
                }
                catch (Exception ex) when (ex is OnnxException or AggregateException or IOException or UnauthorizedAccessException
                    or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or OutOfMemoryException)
                {
                    Log.Error("PP-OCRv5 non riuscito: uso il motore di Windows", ex);
                }
            }
            else
            {
                Log.Warn($"Modelli PP-OCRv5 ({model.Id}) non installati: uso il motore di Windows");
            }
        }
        return await WindowsOcr.RecognizeLinesAsync(image, settings.OcrLanguage);
    }

    /// <summary>Il testo dell'immagine, una riga per ogni riga che si vede.</summary>
    public static async Task<string> RecognizeAsync(Bitmap image, AppSettings settings) =>
        OcrLayout.Text(await RecognizeLinesAsync(image, settings));
}
