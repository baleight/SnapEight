using SnapEight.Ocr;

namespace SnapEight.Editor;

/// <summary>
/// Le parole riconosciute dall'OCR sopra l'immagine: si evidenziano tutte e se ne seleziona un intervallo
/// (in ordine di lettura) per copiarlo. Non conosce la finestra: lavora in pixel dell'immagine.
/// </summary>
internal sealed class TextLayer
{
    // Margine di tolleranza (pixel immagine) per colpire una parola anche cliccando appena fuori dal riquadro
    private const float HitSlack = 2f;

    private readonly List<OcrWordBox> _words = [];
    private readonly List<int> _lineOf = [];
    private int _from = -1, _to = -1;

    public TextLayer(IEnumerable<OcrLineBox> lines)
    {
        int line = 0;
        foreach (var l in lines)
        {
            foreach (var word in l.Words)
            {
                _words.Add(word);
                _lineOf.Add(line);
            }
            line++;
        }
    }

    public int Count => _words.Count;
    public bool HasSelection => _from >= 0;
    public bool IsSelected(int index) => _from >= 0 && index >= _from && index <= _to;

    /// <summary>La parola sotto il punto (pixel immagine), o -1.</summary>
    public int HitTest(PointF p)
    {
        for (int i = 0; i < _words.Count; i++)
        {
            if (RectangleF.Inflate(_words[i].Bounds, HitSlack, HitSlack).Contains(p)) return i;
        }
        return -1;
    }

    /// <summary>La parola più vicina al punto: serve al trascinamento, che deve funzionare anche sugli spazi tra le parole.</summary>
    public int Nearest(PointF p)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < _words.Count; i++)
        {
            var b = _words[i].Bounds;
            float dx = Math.Max(Math.Max(b.Left - p.X, p.X - b.Right), 0);
            float dy = Math.Max(Math.Max(b.Top - p.Y, p.Y - b.Bottom), 0);
            float distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }
        return best;
    }

    /// <summary>Seleziona dalla parola a alla b, in qualunque verso.</summary>
    public void SelectRange(int a, int b)
    {
        if (a < 0 || b < 0 || a >= _words.Count || b >= _words.Count) return;
        _from = Math.Min(a, b);
        _to = Math.Max(a, b);
    }

    public void SelectLine(int index)
    {
        if (index < 0 || index >= _words.Count) return;
        int line = _lineOf[index];
        int first = index, last = index;
        while (first > 0 && _lineOf[first - 1] == line) first--;
        while (last < _words.Count - 1 && _lineOf[last + 1] == line) last++;
        SelectRange(first, last);
    }

    public void SelectAll()
    {
        if (_words.Count > 0) SelectRange(0, _words.Count - 1);
    }

    public void ClearSelection() => _from = _to = -1;

    /// <summary>Il testo selezionato: parole separate da spazio, colonne da tabulazione, righe da a capo.</summary>
    public string SelectedText => HasSelection ? Join(_from, _to) : "";

    /// <summary>Tutto il testo riconosciuto.</summary>
    public string AllText => _words.Count == 0 ? "" : Join(0, _words.Count - 1);

    /// <summary>Quello che copia Ctrl+C: la selezione, o tutto se non c'è una selezione.</summary>
    public string TextToCopy => HasSelection ? SelectedText : AllText;

    private string Join(int from, int to)
    {
        var text = new System.Text.StringBuilder();
        for (int i = from; i <= to; i++)
        {
            if (i > from) text.Append(_lineOf[i] != _lineOf[i - 1] ? Environment.NewLine : OcrLayout.Separator(_words[i]));
            text.Append(_words[i].Text);
        }
        return text.ToString();
    }

    /// <summary>Disegna i riquadri in pixel del controllo (si chiama con la trasformazione già azzerata).</summary>
    public void Draw(Graphics g, float zoom)
    {
        using var idleFill = new SolidBrush(Color.FromArgb(70, 255, 213, 0));
        using var idlePen = new Pen(Color.FromArgb(170, 200, 150, 0));
        using var selectedFill = new SolidBrush(Color.FromArgb(110, 0, 120, 215));
        using var selectedPen = new Pen(Color.FromArgb(0, 120, 215));
        for (int i = 0; i < _words.Count; i++)
        {
            var b = _words[i].Bounds;
            var rect = Rectangle.Round(new RectangleF(b.X * zoom, b.Y * zoom, b.Width * zoom, b.Height * zoom));
            bool selected = IsSelected(i);
            g.FillRectangle(selected ? selectedFill : idleFill, rect);
            g.DrawRectangle(selected ? selectedPen : idlePen, rect.X, rect.Y, Math.Max(1, rect.Width - 1), Math.Max(1, rect.Height - 1));
        }
    }
}
