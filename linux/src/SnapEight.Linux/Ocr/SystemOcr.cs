using System.Drawing.Drawing2D;
using System.Globalization;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Output;

namespace SnapEight.Ocr;

/// <summary>Il motore OCR manca o non ha una lingua installata con cui lavorare.</summary>
internal sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>Una parola riconosciuta e il suo rettangolo in pixel dell'immagine originale.
/// <c>AfterGap</c>: sulla stessa riga della parola prima, ma dopo uno spazio largo (un'altra colonna).</summary>
internal sealed record OcrWordBox(string Text, RectangleF Bounds, bool AfterGap = false);

/// <summary>Una riga come si vede nell'immagine: le sue parole da sinistra a destra.</summary>
internal sealed record OcrLineBox(List<OcrWordBox> Words);

/// <summary>Riconoscimento del testo con Tesseract installato nel sistema: è il motore di base, al posto di quello di Windows.</summary>
internal static class SystemOcr
{
    // Tesseract è fatto per le scansioni a 300 DPI: il testo a schermo va ingrandito
    private const int UpscaleBelow = 2600;
    private const int Margin = 16;

    /// <summary>Le lingue a tre lettere di Tesseract per i tag delle impostazioni.</summary>
    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zh-Hans"] = "chi_sim", ["zh-CN"] = "chi_sim", ["zh-Hant"] = "chi_tra", ["zh-TW"] = "chi_tra", ["zh"] = "chi_sim",
        ["de"] = "deu", ["fr"] = "fra", ["el"] = "ell", ["nl"] = "nld", ["cs"] = "ces", ["sk"] = "slk", ["ro"] = "ron", ["sq"] = "sqi",
    };

    private static List<string>? _installed;

    public static bool IsPresent => Tools.Find("tesseract") is not null;

    /// <summary>Le lingue installate, come codici di Tesseract (ita, eng…).</summary>
    public static async Task<List<string>> InstalledAsync()
    {
        if (_installed is not null) return _installed;
        if (!IsPresent) return [];
        var result = await Tools.RunAsync("tesseract", ["--list-langs"]).ConfigureAwait(false);
        string text = result.Text.Contains('\n') ? result.Text : result.Error;
        return _installed = [.. text.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0 && l != "osd")];
    }

    /// <summary>Le lingue installate: tag da salvare nelle impostazioni e nome da mostrare.</summary>
    public static async Task<List<(string Tag, string Name)>> AvailableLanguagesAsync() =>
        [.. (await InstalledAsync().ConfigureAwait(false)).Select(code => (Tag(code), Name(code)))];

    private static string Tag(string code) =>
        Codes.FirstOrDefault(p => p.Value == code).Key ?? CultureFor(code)?.TwoLetterISOLanguageName ?? code;

    private static string Name(string code) => CultureFor(code)?.NativeName ?? code;

    private static CultureInfo? CultureFor(string code) => Codes.FirstOrDefault(p => p.Value == code).Key is { } tag
        ? CultureInfo.GetCultureInfo(tag)
        : CultureInfo.GetCultures(CultureTypes.NeutralCultures).FirstOrDefault(c => c.ThreeLetterISOLanguageName == code);

    /// <summary>Il codice di Tesseract per un tag (it-IT, it, ita).</summary>
    internal static string CodeFor(string tag)
    {
        tag = tag.Trim();
        if (Codes.TryGetValue(tag, out var code)) return code;
        string two = tag.Split('-', '_')[0];
        if (Codes.TryGetValue(two, out code)) return code;
        try { return CultureInfo.GetCultureInfo(two).ThreeLetterISOLanguageName; }
        catch (CultureNotFoundException) { return tag; }
    }

    /// <summary>La lingua scelta (o quella del sistema) e l'inglese, tra quelle installate.</summary>
    internal static string LanguageArgument(string? languageTag, IReadOnlyCollection<string> installed)
    {
        string wanted = CodeFor(string.IsNullOrWhiteSpace(languageTag) ? CultureInfo.CurrentUICulture.Name is { Length: > 0 } ui ? ui : L.Language : languageTag);
        string[] list = [.. new[] { wanted, "eng" }.Where(installed.Contains).Distinct()];
        return list.Length > 0 ? string.Join('+', list) : installed.First();
    }

    /// <summary>Le righe che si vedono nell'immagine, con ogni parola e il suo rettangolo in pixel dell'immagine originale.</summary>
    public static async Task<List<OcrLineBox>> RecognizeLinesAsync(Bitmap image, string? languageTag)
    {
        if (!IsPresent) throw new OcrUnavailableException(L.T("ocr.noEngine"));
        var installed = await InstalledAsync().ConfigureAwait(false);
        if (installed.Count == 0) throw new OcrUnavailableException(L.T("ocr.noLanguage"));

        int scale = Math.Max(image.Width, image.Height) <= UpscaleBelow ? 2 : 1;
        byte[] png;
        using (var prepared = Prepare(image, scale)) png = ImageWriter.ToPng(prepared);
        // --psm 11 trova anche testo sparso, come quello di una schermata; le righe le rimette insieme OcrLayout
        var result = await Tools.RunAsync("tesseract",
            ["stdin", "stdout", "-l", LanguageArgument(languageTag, installed), "--dpi", "150", "--psm", "11", "tsv"], png).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new IOException("tesseract: " + result.Error);
        return OcrLayout.MergeRows(ParseTsv(result.Text, scale, new Size(image.Width, image.Height)));
    }

    private static Bitmap Prepare(Bitmap image, int scale)
    {
        var result = new Bitmap(image.Width * scale + Margin * 2, image.Height * scale + Margin * 2);
        using var g = Graphics.FromImage(result);
        // Il margine ha il colore dell'angolo: un bordo di colore diverso verrebbe letto come un carattere
        g.Clear(Color.FromArgb(255, image.GetPixel(0, 0)));
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(image, new Rectangle(Margin, Margin, image.Width * scale, image.Height * scale));
        return result;
    }

    /// <summary>Il formato TSV di Tesseract: livello 5 = parola, con blocco, paragrafo e riga a cui appartiene.</summary>
    internal static List<OcrLineBox> ParseTsv(string tsv, int scale, Size image)
    {
        var lines = new Dictionary<(string, string, string), OcrLineBox>();
        foreach (string row in tsv.Split('\n').Skip(1))
        {
            string[] f = row.TrimEnd('\r').Split('\t');
            if (f.Length < 12 || f[0] != "5" || string.IsNullOrWhiteSpace(f[11])) continue;
            if (!float.TryParse(f[10], CultureInfo.InvariantCulture, out float confidence) || confidence < 30) continue;
            float N(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
            var bounds = new RectangleF((N(6) - Margin) / scale, (N(7) - Margin) / scale, N(8) / scale, N(9) / scale);
            bounds.Intersect(new RectangleF(PointF.Empty, image));
            if (bounds.Width <= 0 || bounds.Height <= 0) continue;
            var key = (f[2], f[3], f[4]);
            if (!lines.TryGetValue(key, out var line)) lines[key] = line = new OcrLineBox([]);
            line.Words.Add(new OcrWordBox(f[11].Trim(), bounds));
        }
        return [.. lines.Values];
    }
}
