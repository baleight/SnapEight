using System.Text;

namespace SnapEight.Ocr;

/// <summary>
/// Rimette le righe dell'OCR come si vedono nell'immagine. Il motore di Windows spezza una riga dove c'è molto spazio
/// (un'etichetta a sinistra e il suo valore a destra, le celle di una tabella) e restituisce i pezzi uno dopo l'altro:
/// qui i pezzi alla stessa altezza tornano su una riga sola, da sinistra a destra, separati da una tabulazione.
/// Logica pura: lavora solo sui rettangoli.
/// </summary>
internal static class OcrLayout
{
    // Due pezzi stanno sulla stessa riga se in verticale si sovrappongono per almeno questa parte del più basso dei due
    private const float MinOverlap = 0.5f;

    /// <summary>Le righe visive: i pezzi alla stessa altezza uniti, dall'alto in basso.</summary>
    public static List<OcrLineBox> MergeRows(IEnumerable<OcrLineBox> lines)
    {
        var pieces = lines.Where(line => line.Words.Count > 0)
            .Select(line => (Line: line, Bounds: BoundsOf(line)))
            .OrderBy(piece => piece.Bounds.Top + piece.Bounds.Height / 2)
            .ToList();

        var rows = new List<List<(OcrLineBox Line, RectangleF Bounds)>>();
        foreach (var piece in pieces)
        {
            // Solo le ultime righe possono essere alla stessa altezza: i pezzi arrivano ordinati dall'alto
            List<(OcrLineBox Line, RectangleF Bounds)>? home = null;
            for (int i = rows.Count - 1; i >= 0 && i >= rows.Count - 3 && home is null; i--)
            {
                if (rows[i].All(other => SameRow(other.Bounds, piece.Bounds))) home = rows[i];
            }
            if (home is null) rows.Add(home = []);
            home.Add(piece);
        }

        var result = new List<OcrLineBox>(rows.Count);
        foreach (var row in rows.OrderBy(row => row.Min(piece => piece.Bounds.Top)))
        {
            var words = new List<OcrWordBox>();
            foreach (var piece in row.OrderBy(piece => piece.Bounds.Left))
            {
                for (int i = 0; i < piece.Line.Words.Count; i++)
                {
                    var word = piece.Line.Words[i];
                    // La prima parola di un pezzo che non apre la riga viene dopo uno spazio largo
                    words.Add(word with { AfterGap = i == 0 && words.Count > 0 });
                }
            }
            result.Add(new OcrLineBox(words));
        }
        return result;
    }

    /// <summary>Il testo delle righe: parole separate da spazio, pezzi lontani da tabulazione, righe da a capo.</summary>
    public static string Text(IEnumerable<OcrLineBox> lines)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length > 0) text.Append(Environment.NewLine);
            for (int i = 0; i < line.Words.Count; i++)
            {
                if (i > 0) text.Append(Separator(line.Words[i]));
                text.Append(line.Words[i].Text);
            }
        }
        return text.ToString();
    }

    /// <summary>Quello che va scritto prima di una parola che non apre la riga.</summary>
    public static string Separator(OcrWordBox word) => word.AfterGap ? "\t" : " ";

    private static RectangleF BoundsOf(OcrLineBox line)
    {
        var bounds = line.Words[0].Bounds;
        for (int i = 1; i < line.Words.Count; i++) bounds = RectangleF.Union(bounds, line.Words[i].Bounds);
        return bounds;
    }

    /// <summary>Alla stessa altezza e uno di fianco all'altro: due pezzi sovrapposti in orizzontale sono righe diverse.</summary>
    private static bool SameRow(RectangleF a, RectangleF b)
    {
        float overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        if (overlap < Math.Min(a.Height, b.Height) * MinOverlap) return false;
        // Un titolo alto accanto a testo piccolo su più righe non è una riga sola
        if (Math.Max(a.Height, b.Height) > Math.Min(a.Height, b.Height) * 2) return false;
        return a.Right <= b.Left || b.Right <= a.Left;
    }
}
