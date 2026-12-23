using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnapEight.Capture.Scroll;

/// <summary>Esito dell'aggiunta di un fotogramma alla cattura a scorrimento.</summary>
internal enum StitchStep { Appended, NoChange, NoMatch, LimitReached }

/// <summary>
/// Cuce i fotogrammi di una cattura a scorrimento. Ogni riga è divisa in celle e ogni cella diventa un hash: lo spostamento tra
/// due fotogrammi è quello che fa coincidere più celle, così un video o un pulsante fisso rovinano solo le celle che toccano.
/// Quello che resta fermo sullo schermo mentre la pagina scorre (pulsanti, barre laterali) non si ripete a ogni giunta.
/// Logica pura, senza schermo: si prova con bitmap sintetiche.
/// </summary>
internal sealed class ScrollStitcher : IDisposable
{
    private const int MinOverlap = 32, MinInformative = 8, MinCentral = 64;
    private const int MaxColumns = 16, MinColumnWidth = 16, Block = 8;
    /// <summary>Quota di celle uguali: per accettare uno spostamento da solo, con un vantaggio netto sugli altri, vicino a quello previsto, o fermo.</summary>
    private const double StrictRatio = 0.9, RelaxedRatio = 0.25, NearRatio = 0.15, StillRatio = 0.5;
    private const int RelaxedRows = 24, ShadowRows = 24;
    /// <summary>Un secondo candidato deve avere al massimo questa parte delle celle del primo.</summary>
    private const double RunnerUp = 0.6;
    /// <summary>Quota di blocchi fermi oltre la quale una colonna può far parte di una barra laterale: la voce evidenziata può cambiare.</summary>
    private const double StaticColumn = 0.8;
    /// <summary>Parte dell'altezza che gli elementi fermi devono occupare perché sia una barra laterale e non un margine con un pulsante.</summary>
    private const double SidebarExtent = 0.4;
    /// <summary>Blocchi di sfondo al massimo tra due parti ferme dello stesso elemento (circa 100 px).</summary>
    private const int MaxGap = 12;
    private const ulong FnvOffset = 14695981039346656037, FnvPrime = 1099511628211;

    private sealed record Frame(int[] Pixels, ulong[] Rows, bool[] RowUniform, ulong[] Cells, bool[] CellUniform);
    private readonly record struct Score(int Informative, int Match, int Rows)
    {
        public double Ratio => Informative == 0 ? 0 : (double)Match / Informative;
    }

    private readonly int _width, _height, _maxHeight, _hashWidth, _columns;
    private readonly Frame _first;
    private Frame _previous;
    // Le righe della zona che scorre, dalla prima all'ultima; vuoto finché non si trova il primo spostamento
    private readonly List<int[]> _rows = [];
    // Blocchi dell'immagine coperti da un elemento fisso: si riempiono quando il contenuto sotto si vede altrove
    private List<Point> _holes = [];
    // Prima riga del fotogramma precedente finita nell'immagine
    private int _chunkStart;
    private int _accumulated;
    // Fasce fisse in alto e in basso: misurate alla prima coppia di fotogrammi diversi, poi non cambiano più
    private int _top, _bottom;
    private bool _bandsMeasured, _stripChecked, _cutStrip;

    /// <param name="scrollbarStrip">Colonne a destra escluse dal confronto, dove sta la barra di scorrimento.</param>
    public ScrollStitcher(Bitmap first, int maxHeight, int scrollbarStrip)
    {
        _width = first.Width;
        _height = first.Height;
        _maxHeight = maxHeight;
        _hashWidth = Math.Max(1, _width - Math.Max(0, scrollbarStrip));
        _columns = Math.Clamp(_hashWidth / MinColumnWidth, 1, MaxColumns);
        _first = _previous = ReadFrame(first);
    }

    /// <summary>Altezza attuale dell'immagine composta.</summary>
    public int Height => _height + _accumulated;

    /// <summary>Altezza della zona che scorre, tra le fasce fisse.</summary>
    public int CentralHeight => _height - _top - _bottom;

    /// <summary>Righe aggiunte dall'ultimo Add riuscito.</summary>
    public int LastShift { get; private set; }

    /// <summary>Vero se l'ultimo spostamento viene dal confronto dei pixel e non solo dalla previsione.</summary>
    public bool LastShiftMeasured { get; private set; }

    /// <param name="expectedShift">Spostamento previsto in righe, 0 se non è ancora noto: decide tra candidati alla pari.</param>
    /// <param name="reliable">Lo spostamento previsto l'ha dichiarato il programma: si cerca lì vicino e vale anche se i pixel non dicono nulla.</param>
    public StitchStep Add(Bitmap bitmap, int expectedShift, bool reliable = false)
    {
        if (bitmap.Width != _width || bitmap.Height != _height) throw new ArgumentException("Fotogramma di dimensioni diverse", nameof(bitmap));

        var frame = ReadFrame(bitmap);
        bool trusted = reliable && expectedShift > 0;
        if (!trusted && IsUnchanged(frame)) return StitchStep.NoChange;
        // Le fasce si fissano solo con una coppia che ha davvero scorso: un cambiamento senza scorrimento
        // (evidenziazione al passaggio del mouse, cursore di testo) non deve bloccarle
        if (!_bandsMeasured) MeasureBands(frame);
        if (FindShift(frame, expectedShift, trusted) is not { } shift)
        {
            if (!_bandsMeasured) _top = _bottom = 0;
            // Contato su tutta l'altezza: con le fasce provvisorie resterebbero solo le righe cambiate
            return Compare(frame, 0).Ratio < StillRatio ? StitchStep.NoMatch : StitchStep.NoChange;
        }
        if (!_bandsMeasured) for (int y = _top; y < _height - _bottom; y++) _rows.Add(Row(_first.Pixels, y));
        _bandsMeasured = true;
        if (!_stripChecked) CheckStrip(frame.Pixels, shift);

        int allowed = Math.Clamp(_maxHeight - Height, 0, shift);
        int start = _height - _bottom - shift;
        for (int y = start; y < start + allowed; y++) _rows.Add(Row(frame.Pixels, y));
        if (_bottom > 0)
        {
            // L'ombra di una barra fissa in basso cade sulle righe subito sopra: ora le stesse righe si vedono pulite, più in alto
            for (int y = Math.Max(_top + CentralHeight / 10, start - ShadowRows); y < start; y++) _rows[_accumulated + shift + y - _top] = Row(frame.Pixels, y);
        }
        RemoveFixedElements(frame.Pixels, shift, start);
        _accumulated += allowed;

        _previous = frame;
        LastShift = allowed;
        return allowed < shift ? StitchStep.LimitReached : StitchStep.Appended;
    }

    /// <summary>
    /// L'immagine lunga: fascia alta del primo fotogramma, righe della zona che scorre, fascia bassa dell'ultimo.
    /// Senza la striscia della barra, se la barra è stata vista. Il chiamante possiede la bitmap.
    /// </summary>
    public Bitmap Compose()
    {
        int width = _cutStrip ? _hashWidth : _width;
        var result = new Bitmap(width, Height, PixelFormat.Format32bppArgb);
        var data = result.LockBits(new Rectangle(0, 0, width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int row = 0;
            void Write(int[] pixels, int y) => Marshal.Copy(pixels, y * _width, data.Scan0 + row++ * data.Stride, width);
            for (int y = 0; y < (_bandsMeasured ? _top : _height); y++) Write(_first.Pixels, y);
            foreach (var pixels in _rows) Write(pixels, 0);
            for (int y = _height - _bottom; y < _height; y++) Write(_previous.Pixels, y);
        }
        finally
        {
            result.UnlockBits(data);
        }
        return result;
    }

    /// <summary>Vero se le due bitmap hanno le stesse dimensioni e gli stessi pixel.</summary>
    public static unsafe bool Same(Bitmap a, Bitmap b)
    {
        if (a.Size != b.Size) return false;
        var rect = new Rectangle(Point.Empty, a.Size);
        var da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < rect.Height; y++)
            {
                var ra = new ReadOnlySpan<int>((byte*)da.Scan0 + (long)y * da.Stride, rect.Width);
                var rb = new ReadOnlySpan<int>((byte*)db.Scan0 + (long)y * db.Stride, rect.Width);
                if (!ra.SequenceEqual(rb)) return false;
            }
            return true;
        }
        finally
        {
            a.UnlockBits(da);
            b.UnlockBits(db);
        }
    }

    public void Dispose()
    {
        _rows.Clear();
        _holes.Clear();
    }

    private int[] Row(int[] pixels, int y) => pixels.AsSpan(y * _width, _width).ToArray();

    private bool IsUnchanged(Frame frame) =>
        frame.Rows.AsSpan(_top, CentralHeight).SequenceEqual(_previous.Rows.AsSpan(_top, CentralHeight));

    /// <summary>
    /// Lo spostamento d con N[y] = P[y + d]; null se non si trova. Senza uno spostamento previsto,
    /// più candidati alla pari (contenuto che si ripete) sono ambigui: meglio fermarsi che cucire male.
    /// </summary>
    private int? FindShift(Frame frame, int expected, bool trusted)
    {
        LastShiftMeasured = true;
        int last = CentralHeight - MinOverlap;
        if (trusted)
        {
            // La previsione può sbagliare di poco: bordi e barre orizzontali contano nell'altezza dichiarata
            int tolerance = Math.Max(4, expected / 25), near = 0;
            Score nearScore = default;
            for (int d = Math.Max(1, expected - tolerance); d <= Math.Min(last, expected + tolerance); d++)
            {
                var score = Compare(frame, d);
                if (score.Match > nearScore.Match || (score.Match == nearScore.Match && Math.Abs(d - expected) < Math.Abs(near - expected))) (near, nearScore) = (d, score);
            }
            // Ci si scosta dalla previsione solo se i pixel sono nettamente a favore: con pochi dettagli vincerebbe una somiglianza casuale
            if (expected <= last && Compare(frame, expected) is var declared && declared.Match >= RunnerUp * nearScore.Match) (near, nearScore) = (expected, declared);
            if (nearScore.Rows >= MinInformative && nearScore.Ratio >= NearRatio) return near;
        }

        var scores = new Score[Math.Max(0, last) + 1];
        Parallel.For(0, scores.Length, d => scores[d] = Compare(frame, d));

        int best = 0;
        bool tied = false;
        for (int d = 1; d <= last; d++)
        {
            if (scores[d].Rows < MinInformative || scores[d].Ratio < StrictRatio) continue;
            if (best == 0 || scores[d].Ratio > scores[best].Ratio) (best, tied) = (d, false);
            else if (scores[d].Ratio == scores[best].Ratio)
            {
                tied = true;
                if (Math.Abs(d - expected) < Math.Abs(best - expected)) best = d;
            }
        }
        if (best > 0) return tied && expected <= 0 ? null : best;

        // Parte dell'immagine cambia da sola (video, animazioni): basta che uno spostamento spieghi il resto molto meglio degli altri
        for (int d = 1; d <= last; d++) if (best == 0 || scores[d].Match > scores[best].Match) best = d;
        if (best > 0 && scores[best].Rows >= RelaxedRows && scores[best].Ratio >= RelaxedRatio && scores[best].Match > scores[0].Match)
        {
            bool clear = true;
            for (int d = 1; d <= last && clear; d++) clear = Math.Abs(d - best) <= 1 || scores[d].Match <= RunnerUp * scores[best].Match;
            if (clear) return best;
        }

        if (trusted && expected <= CentralHeight)
        {
            LastShiftMeasured = false;
            return expected;
        }
        return null;
    }

    /// <summary>Quante celle non uniformi coincidono se il contenuto è salito di <paramref name="d"/> righe.</summary>
    private Score Compare(Frame frame, int d)
    {
        int end = _height - _bottom, informative = 0, match = 0, rows = 0;
        for (int y = _top; y < end - d; y++)
        {
            int n = y * _columns, p = (y + d) * _columns, before = informative;
            for (int c = 0; c < _columns; c++)
            {
                if (frame.CellUniform[n + c] && _previous.CellUniform[p + c]) continue;
                informative++;
                if (frame.Cells[n + c] == _previous.Cells[p + c]) match++;
            }
            if (informative > before) rows++;
        }
        return new Score(informative, match, rows);
    }

    private Frame ReadFrame(Bitmap bitmap)
    {
        var pixels = ReadPixels(bitmap);
        var rows = new ulong[_height];
        var rowUniform = new bool[_height];
        var cells = new ulong[_height * _columns];
        var cellUniform = new bool[_height * _columns];
        Parallel.For(0, _height, y =>
        {
            int start = y * _width, first = pixels[start];
            bool rowSame = true;
            ulong row = FnvOffset;
            for (int c = 0; c < _columns; c++)
            {
                int from = start + c * _hashWidth / _columns, to = start + (c + 1) * _hashWidth / _columns, cellFirst = pixels[from];
                bool same = true;
                ulong hash = FnvOffset;
                for (int i = from; i < to; i++)
                {
                    same &= pixels[i] == cellFirst;
                    hash = (hash ^ (uint)pixels[i]) * FnvPrime;
                }
                cells[y * _columns + c] = hash;
                cellUniform[y * _columns + c] = same;
                rowSame &= same && cellFirst == first;
                row = (row ^ hash) * FnvPrime;
            }
            rows[y] = row;
            rowUniform[y] = rowSame;
        });
        return new Frame(pixels, rows, rowUniform, cells, cellUniform);
    }

    private static int[] ReadPixels(Bitmap bitmap)
    {
        int width = bitmap.Width, height = bitmap.Height;
        var pixels = new int[width * height];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return pixels;
    }

    /// <summary>
    /// Righe uguali nella stessa posizione in alto e in basso: intestazioni e barre fisse. Ogni fascia finisce, verso il centro,
    /// con una riga non uniforme: le righe bianche che coincidono per caso restano nella zona che scorre.
    /// </summary>
    private void MeasureBands(Frame frame)
    {
        int top = 0;
        while (top < _height && frame.Rows[top] == _previous.Rows[top]) top++;
        int bottom = 0;
        while (bottom < _height - top && frame.Rows[_height - 1 - bottom] == _previous.Rows[_height - 1 - bottom]) bottom++;

        while (top > 0 && _previous.RowUniform[top - 1]) top--;
        while (bottom > 0 && _previous.RowUniform[_height - bottom]) bottom--;

        if (_height - top - bottom < MinCentral) top = bottom = 0;
        _top = top;
        _bottom = bottom;
    }

    // ---- elementi fissi --------------------------------------------------------------------

    /// <summary>
    /// Toglie dall'immagine ciò che è rimasto fermo mentre il contenuto scorreva. Un elemento piccolo (pulsante, fumetto) lascia
    /// un vuoto riempito col contenuto vero, visto in un altro fotogramma; una colonna tutta ferma (barra laterale) resta
    /// solo nel primo fotogramma e nell'ultimo; in mezzo prende il suo colore di fondo.
    /// </summary>
    private void RemoveFixedElements(int[] now, int shift, int chunkStart)
    {
        var (mask, changed, columns) = FixedBlocks(now, shift);
        int across = mask.GetLength(1), down = mask.GetLength(0), end = _height - _bottom;

        for (int bx = 0; bx < across; bx++)
        {
            if (!columns[bx]) continue;
            int color = MostCommon(now, bx);
            // Solo le righe del fotogramma precedente: quelle appena arrivate non hanno ancora un secondo fotogramma che confermi
            // la barra, e potrebbero avere contenuto. Il primo fotogramma resta intero
            int from = _accumulated == 0 ? CentralHeight : _accumulated + _chunkStart - _top;
            for (int r = from; r < _accumulated + CentralHeight; r++)
            {
                int by = Math.Min((r - _accumulated) / Block, down - 1);
                // Un blocco cambiato può essere contenuto che nell'altro fotogramma è finito fuori o sotto un'intestazione: nel dubbio resta
                if (changed[by, bx] && (by * Block < shift || mask[(by * Block - shift) / Block, bx])) continue;
                _rows[r].AsSpan(bx * Block, Block).Fill(color);
            }
        }

        // Ciò che è fermo in entrambi copre le righe prese dal fotogramma precedente. Quelle di adesso si guardano al prossimo:
        // così vale anche per un pulsante comparso solo ora
        for (int by = Math.Max(0, _chunkStart - _top) / Block; by < down; by++)
        {
            for (int bx = 0; bx < across; bx++) if (mask[by, bx] && !columns[bx]) _holes.Add(new Point(bx, _accumulated + by * Block));
        }
        _chunkStart = chunkStart;

        // Il fotogramma nuovo parte dalla riga _accumulated + shift dell'immagine
        int offset = _accumulated + shift, safeTop = _top + CentralHeight / 10;
        var left = new List<Point>(_holes.Count);
        foreach (var hole in _holes)
        {
            int y = hole.Y - offset + _top;
            if (y < safeTop) continue; // Ormai fuori dallo schermo: resta com'era
            int by = (y - _top) / Block;
            bool hidden = y + Block > end || mask[by, hole.X] || (by + 1 < down && mask[by + 1, hole.X]);
            if (hidden)
            {
                left.Add(hole);
                continue;
            }
            for (int i = 0; i < Block && hole.Y + i < _rows.Count; i++) now.AsSpan((y + i) * _width + hole.X * Block, Block).CopyTo(_rows[hole.Y + i].AsSpan(hole.X * Block));
        }
        _holes = left;
    }

    /// <summary>
    /// I blocchi fermi: uguali nella stessa posizione ma non dove il contenuto è andato. Si uniscono quelli tra il primo e l'ultimo
    /// di un tratto uguale (l'interno a tinta unita di un pannello, ma non il margine bianco intorno) e si allargano di uno per lato (bordi e ombre). Più i blocchi cambiati e le colonne delle barre laterali.
    /// </summary>
    private (bool[,] Mask, bool[,] Changed, bool[] Columns) FixedBlocks(int[] now, int shift)
    {
        int end = _height - _bottom, across = _hashWidth / Block, down = CentralHeight / Block;
        var before = _previous.Pixels;
        var core = new bool[down, across];
        var changed = new bool[down, across];
        var still = new bool[across];
        var hasCore = new bool[across];
        Parallel.For(0, across, bx =>
        {
            int x = bx * Block, same = 0, firstFixed = -1, lastFixed = -1, gap = 0, background = MostCommon(now, bx);
            bool scrolled = false;
            for (int by = 0; by <= down; by++)
            {
                int y = _top + by * Block;
                if (by < down && Equal(now, y, before, y, x))
                {
                    same++;
                    int other = y - shift >= _top ? y - shift : y + shift;
                    if (other + Block > end) continue; // Con un passo lungo la fascia centrale non ha un punto di confronto
                    bool moved = !(other < y ? Equal(now, other, before, y, x) : Equal(now, y, before, other, x));
                    // Un tratto di sfondo può restare uguale per caso proprio dove il contenuto coperto torna visibile: non è un elemento fisso
                    moved = moved && !IsUniform(now, y, x, background);
                    if (moved)
                    {
                        // Un'intestazione in alto e un pulsante in basso sono due elementi, anche se in mezzo c'è solo sfondo
                        if (gap > MaxGap) CloseRun();
                        gap = 0;
                        if (firstFixed < 0) firstFixed = by;
                        lastFixed = by;
                    }
                    else
                    {
                        gap++;
                    }
                    continue;
                }
                CloseRun();
                if (by < down) changed[by, bx] = true;
                // Contenuto che si è spostato con la pagina: la colonna non è una barra laterale, e colorarla lo cancellerebbe
                scrolled |= by < down && y - shift >= _top && Equal(now, y - shift, before, y, x) && !IsUniform(before, y, x, background);
            }
            still[bx] = !scrolled && same >= StaticColumn * down;

            void CloseRun()
            {
                if (firstFixed < 0) return;
                for (int i = firstFixed; i <= lastFixed; i++) core[i, bx] = true;
                hasCore[bx] = true;
                firstFixed = lastFixed = -1;
            }
        });

        var mask = new bool[down, across];
        for (int by = 0; by < down; by++)
        {
            for (int bx = 0; bx < across; bx++)
            {
                if (!core[by, bx]) continue;
                for (int j = Math.Max(0, by - 1); j <= Math.Min(down - 1, by + 1); j++)
                {
                    for (int i = Math.Max(0, bx - 1); i <= Math.Min(across - 1, bx + 1); i++) mask[j, i] = true;
                }
            }
        }
        return (mask, changed, Sidebars(core, changed, still, hasCore, shift));
    }

    /// <summary>
    /// Le colonne delle barre laterali: colonne ferme vicine che insieme hanno elementi fermi per buona parte dell'altezza.
    /// Si guarda tutta la barra e non la singola colonna, che può toccare solo qualche parola.
    /// </summary>
    private bool[] Sidebars(bool[,] core, bool[,] changed, bool[] still, bool[] hasCore, int shift)
    {
        int down = core.GetLength(0), across = core.GetLength(1);
        var columns = new bool[across];
        for (int start = 0; start < across; start++)
        {
            if (!still[start]) continue;
            int end = start;
            while (end + 1 < across && still[end + 1]) end++;
            int next = end;

            int longest = 0, first = -1, last = -1, gap = 0;
            for (int by = 0; by < down; by++)
            {
                bool any = false, highlighted = false;
                for (int bx = start; bx <= end && !any; bx++)
                {
                    any = core[by, bx];
                    highlighted |= changed[by, bx];
                }
                if (!any)
                {
                    // Una voce appena evidenziata fa parte della barra; la fascia centrale, senza un punto di confronto, non conta
                    if (highlighted) gap = 0;
                    else if (by * Block >= shift || (by + 1) * Block + shift <= CentralHeight) gap++;
                    continue;
                }
                if (first < 0 || gap > MaxGap) first = by;
                gap = 0;
                last = by;
                longest = Math.Max(longest, last - first + 1);
            }
            if (longest >= SidebarExtent * down)
            {
                // Il margine vuoto intorno non fa parte della barra: lì può passare del contenuto
                while (!hasCore[start]) start++;
                while (!hasCore[end]) end--;
                for (int bx = Math.Max(0, start - 1); bx <= Math.Min(across - 1, end + 1); bx++) columns[bx] = still[bx];
            }
            start = next;
        }
        return columns;
    }

    private bool Equal(int[] a, int ya, int[] b, int yb, int x)
    {
        for (int i = 0; i < Block; i++)
        {
            if (!a.AsSpan((ya + i) * _width + x, Block).SequenceEqual(b.AsSpan((yb + i) * _width + x, Block))) return false;
        }
        return true;
    }

    private bool IsUniform(int[] pixels, int y, int x, int color)
    {
        for (int i = 0; i < Block; i++) if (pixels.AsSpan((y + i) * _width + x, Block).ContainsAnyExcept(color)) return false;
        return true;
    }

    private int MostCommon(int[] pixels, int bx)
    {
        var counts = new Dictionary<int, int>();
        int best = 0, bestCount = 0;
        for (int y = _top; y < _height - _bottom; y++)
        {
            foreach (int color in pixels.AsSpan(y * _width + bx * Block, Block))
            {
                int count = counts[color] = counts.GetValueOrDefault(color) + 1;
                if (count > bestCount) (best, bestCount) = (color, count);
            }
        }
        return best;
    }

    /// <summary>Al primo allineamento: se le colonne escluse dal confronto non coincidono, sono la barra e vanno tagliate.</summary>
    private void CheckStrip(int[] pixels, int shift)
    {
        _stripChecked = true;
        if (_hashWidth >= _width) return;
        for (int y = _top; y < _height - _bottom - shift && !_cutStrip; y++)
        {
            int n = y * _width, p = (y + shift) * _width;
            for (int x = _hashWidth; x < _width; x++)
            {
                if (pixels[n + x] != _previous.Pixels[p + x])
                {
                    _cutStrip = true;
                    break;
                }
            }
        }
    }
}
