using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using ScreenShootEight.Localization;

namespace ScreenShootEight.Ocr;

/// <summary>Il motore OCR non ha una lingua installata con cui lavorare.</summary>
internal sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>Una parola riconosciuta e il suo rettangolo in pixel dell'immagine originale.</summary>
internal sealed record OcrWordBox(string Text, RectangleF Bounds);

/// <summary>Una riga riconosciuta: le sue parole in ordine di lettura.</summary>
internal sealed record OcrLineBox(List<OcrWordBox> Words);

/// <summary>
/// Riconoscimento del testo con il motore integrato in Windows (Windows.Media.Ocr): offline e senza dipendenze.
/// Il motore viene caricato solo al primo uso.
/// </summary>
internal static class WindowsOcr
{
    // Sotto questa dimensione il motore spesso non trova nulla: le immagini piccole vengono circondate da un margine
    private const int MinSide = 160;
    // Il testo a schermo è piccolo (10–14 px): ingrandito viene letto meglio
    private const int UpscaleBelow = 1600;

    /// <summary>Le lingue OCR installate in Windows: tag (it-IT) e nome da mostrare.</summary>
    public static List<(string Tag, string Name)> AvailableLanguages()
    {
        try
        {
            return [.. OcrEngine.AvailableRecognizerLanguages.Select(language => (language.LanguageTag, language.DisplayName))];
        }
        catch (Exception ex)
        {
            App.Log.Error("Elenco delle lingue OCR non disponibile", ex);
            return [];
        }
    }

    /// <summary>Il testo dell'immagine, una riga per ogni riga riconosciuta.</summary>
    public static async Task<string> RecognizeAsync(Bitmap image, string? languageTag)
    {
        var lines = await RecognizeLinesAsync(image, languageTag);
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length > 0) text.Append(Environment.NewLine);
            text.Append(string.Join(' ', line.Words.Select(word => word.Text)));
        }
        return text.ToString();
    }

    /// <summary>Le righe riconosciute, con ogni parola e il suo rettangolo in pixel dell'immagine originale.</summary>
    public static async Task<List<OcrLineBox>> RecognizeLinesAsync(Bitmap image, string? languageTag)
    {
        var engine = CreateEngine(languageTag) ?? throw new OcrUnavailableException(L.T("ocr.noLanguage"));
        using var prepared = Prepare(image, (int)OcrEngine.MaxImageDimension, out double scale, out int padX, out int padY);
        using var software = ToSoftwareBitmap(prepared);
        var result = await engine.RecognizeAsync(software);

        var lines = new List<OcrLineBox>();
        foreach (var line in result.Lines)
        {
            var words = new List<OcrWordBox>();
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                var bounds = RectangleF.FromLTRB(
                    (float)((r.Left - padX) / scale), (float)((r.Top - padY) / scale),
                    (float)((r.Right - padX) / scale), (float)((r.Bottom - padY) / scale));
                bounds.Intersect(new RectangleF(0, 0, image.Width, image.Height));
                if (bounds.Width > 0 && bounds.Height > 0) words.Add(new OcrWordBox(word.Text, bounds));
            }
            if (words.Count > 0) lines.Add(new OcrLineBox(words));
        }
        return lines;
    }

    private static OcrEngine? CreateEngine(string? languageTag)
    {
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            try
            {
                var language = new Language(languageTag.Trim());
                if (OcrEngine.IsLanguageSupported(language) && OcrEngine.TryCreateFromLanguage(language) is { } engine) return engine;
                App.Log.Warn($"Lingua OCR '{languageTag}' non installata in Windows: uso le lingue del profilo utente");
            }
            catch (Exception ex)
            {
                App.Log.Error($"Lingua OCR '{languageTag}' non valida", ex);
            }
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    /// <summary>Copia dell'immagine adatta al motore: ingrandita se piccola, ridotta se oltre il massimo, con margine se minuscola.</summary>
    internal static Bitmap Prepare(Bitmap image, int maxDimension) => Prepare(image, maxDimension, out _, out _, out _);

    /// <summary>Come sopra; restituisce anche scala e margine, per riportare i rettangoli del motore sull'immagine originale.</summary>
    internal static Bitmap Prepare(Bitmap image, int maxDimension, out double scale, out int padX, out int padY)
    {
        int longest = Math.Max(image.Width, image.Height);
        scale = longest <= UpscaleBelow ? 2d : 1d;
        if (longest * scale > maxDimension) scale = maxDimension / (double)longest;

        int width = Math.Max(1, (int)(image.Width * scale)), height = Math.Max(1, (int)(image.Height * scale));
        padX = Math.Max(0, (MinSide - width + 1) / 2);
        padY = Math.Max(0, (MinSide - height + 1) / 2);

        var result = new Bitmap(width + padX * 2, height + padY * 2, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(result);
        // Il margine ha il colore dell'angolo dell'immagine: un bordo di colore diverso verrebbe letto come un carattere
        g.Clear(Color.FromArgb(255, image.GetPixel(0, 0)));
        g.InterpolationMode = scale == 1d ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(image, new Rectangle(padX, padY, width, height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
        return result;
    }

    private static SoftwareBitmap ToSoftwareBitmap(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var pixels = new byte[data.Width * data.Height * 4];
            int rowBytes = data.Width * 4;
            for (int y = 0; y < data.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * rowBytes, rowBytes);
            }
            return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, data.Width, data.Height, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
