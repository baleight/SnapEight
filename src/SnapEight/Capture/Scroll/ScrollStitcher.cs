using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnapEight.Capture.Scroll;

/// <summary>Esito dell'aggiunta di un fotogramma alla cattura a scorrimento.</summary>
internal enum StitchStep { Appended, NoChange, NoMatch, LimitReached }

/// <summary>
/// Cuce i fotogrammi di una cattura a scorrimento. Ogni riga di pixel diventa un hash: lo spostamento tra due fotogrammi
/// è quello che fa coincidere più righe. Logica pura, senza schermo: si prova con bitmap sintetiche.
/// </summary>
internal sealed class ScrollStitcher : IDisposable
{
    private const int MinOverlap = 32, MinInformative = 8, MinCentral = 64;
    private const double MinRatio = 0.9;
    private const ulong FnvOffset = 14695981039346656037, FnvPrime = 1099511628211;

    private readonly int _width, _height, _maxHeight, _hashWidth;
    private readonly int[] _firstPixels;
    private readonly List<int[]> _chunks = [];
    private int[] _previous;
    private ulong[] _previousHash;
    private bool[] _previousUniform;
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
        _firstPixels = ReadPixels(first);
        _previous = _firstPixels;
        (_previousHash, _previousUniform) = HashRows(_firstPixels);
    }

    /// <summary>Altezza attuale dell'immagine composta.</summary>
    public int Height => _height + _accumulated;

    /// <summary>Altezza della zona che scorre, tra le fasce fisse.</summary>
    public int CentralHeight => _height - _top - _bottom;

    /// <summary>Righe aggiunte dall'ultimo Add riuscito.</summary>
    public int LastShift { get; private set; }

    /// <param name="expectedShift">Spostamento previsto in righe, 0 se non è ancora noto: decide tra candidati alla pari.</param>
    public StitchStep Add(Bitmap frame, int expectedShift)
    {
        if (frame.Width != _width || frame.Height != _height) throw new ArgumentException("Fotogramma di dimensioni diverse", nameof(frame));

        var pixels = ReadPixels(frame);
        var (hash, uniform) = HashRows(pixels);

        if (IsUnchanged(hash)) return StitchStep.NoChange;
        // Le fasce si fissano solo con una coppia che ha davvero scorso: un cambiamento senza scorrimento
        // (evidenziazione al passaggio del mouse, cursore di testo) non deve bloccarle
        if (!_bandsMeasured) MeasureBands(hash);
        int shift = FindShift(hash, uniform, expectedShift);
        if (shift <= 0)
        {
            if (!_bandsMeasured) _top = _bottom = 0;
            return StitchStep.NoMatch;
        }
        _bandsMeasured = true;
        if (!_stripChecked) CheckStrip(pixels, shift);

        int allowed = Math.Clamp(_maxHeight - Height, 0, shift);
        if (allowed > 0)
        {
            int start = _height - _bottom - shift;
            var chunk = new int[allowed * _width];
            Array.Copy(pixels, start * _width, chunk, 0, chunk.Length);
            _chunks.Add(chunk);
            _accumulated += allowed;
        }

        _previous = pixels;
        _previousHash = hash;
        _previousUniform = uniform;
        LastShift = allowed;
        return allowed < shift ? StitchStep.LimitReached : StitchStep.Appended;
    }

    /// <summary>
    /// L'immagine lunga: fascia alta e zona centrale del primo fotogramma, righe aggiunte, fascia bassa dell'ultimo.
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
            WriteRows(data, ref row, _firstPixels, 0, _height - _bottom, width);
            foreach (var chunk in _chunks) WriteRows(data, ref row, chunk, 0, chunk.Length / _width, width);
            WriteRows(data, ref row, _previous, _height - _bottom, _bottom, width);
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

    public void Dispose() => _chunks.Clear();

    private bool IsUnchanged(ulong[] hash)
    {
        for (int y = _top; y < _height - _bottom; y++) if (hash[y] != _previousHash[y]) return false;
        return true;
    }

    /// <summary>
    /// Il miglior spostamento d con N[y] = P[y + d] sulle righe informative; 0 se nessuno è valido. Senza uno spostamento
    /// previsto, più candidati alla pari (contenuto che si ripete) sono ambigui: meglio fermarsi che cucire male.
    /// </summary>
    private int FindShift(ulong[] hash, bool[] uniform, int expectedShift)
    {
        int end = _height - _bottom;
        int best = 0;
        double bestScore = 0;
        bool tied = false;
        for (int d = 1; d <= CentralHeight - MinOverlap; d++)
        {
            int informative = 0, match = 0;
            for (int y = _top; y < end - d; y++)
            {
                if (uniform[y] && _previousUniform[y + d]) continue;
                informative++;
                if (hash[y] == _previousHash[y + d]) match++;
            }
            if (informative < MinInformative || match < MinRatio * informative) continue;

            double score = (double)match / informative;
            if (best == 0 || score > bestScore)
            {
                best = d;
                bestScore = score;
                tied = false;
            }
            else if (score == bestScore)
            {
                tied = true;
                if (Math.Abs(d - expectedShift) < Math.Abs(best - expectedShift)) best = d;
            }
        }
        return tied && expectedShift <= 0 ? 0 : best;
    }

    private (ulong[] Hash, bool[] Uniform) HashRows(int[] pixels)
    {
        var hash = new ulong[_height];
        var uniform = new bool[_height];
        for (int y = 0; y < _height; y++)
        {
            int start = y * _width;
            int firstPixel = pixels[start];
            bool same = true;
            ulong h = FnvOffset;
            for (int x = 0; x < _hashWidth; x++)
            {
                int p = pixels[start + x];
                same &= p == firstPixel;
                h = (h ^ (uint)p) * FnvPrime;
            }
            hash[y] = h;
            uniform[y] = same;
        }
        return (hash, uniform);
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

    private void WriteRows(BitmapData data, ref int row, int[] pixels, int from, int rows, int width)
    {
        for (int y = from; y < from + rows; y++, row++) Marshal.Copy(pixels, y * _width, data.Scan0 + row * data.Stride, width);
    }

    /// <summary>
    /// Righe uguali nella stessa posizione in alto e in basso: intestazioni e barre fisse. Ogni fascia finisce, verso il centro,
    /// con una riga non uniforme: le righe bianche che coincidono per caso restano nella zona che scorre.
    /// </summary>
    private void MeasureBands(ulong[] hash)
    {
        int top = 0;
        while (top < _height && hash[top] == _previousHash[top]) top++;
        int bottom = 0;
        while (bottom < _height - top && hash[_height - 1 - bottom] == _previousHash[_height - 1 - bottom]) bottom++;

        while (top > 0 && _previousUniform[top - 1]) top--;
        while (bottom > 0 && _previousUniform[_height - bottom]) bottom--;

        if (_height - top - bottom < MinCentral) top = bottom = 0;
        _top = top;
        _bottom = bottom;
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
                if (pixels[n + x] != _previous[p + x])
                {
                    _cutStrip = true;
                    break;
                }
            }
        }
    }
}
