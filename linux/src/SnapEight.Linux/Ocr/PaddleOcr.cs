using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SnapEight.Native;

namespace SnapEight.Ocr;

/// <summary>I pixel di un'immagine (BGRA, 4 byte per pixel, senza trasparenza) fuori da GDI+: si leggono da qualunque thread.</summary>
internal sealed class PixelImage(byte[] pixels, int width, int height)
{
    public byte[] Pixels { get; } = pixels;
    public int Width { get; } = width;
    public int Height { get; } = height;

    /// <summary>Copia i pixel della bitmap; le zone trasparenti diventano bianche.</summary>
    public static PixelImage From(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[data.Width * data.Height * 4];
            int rowBytes = data.Width * 4;
            for (int y = 0; y < data.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * rowBytes, rowBytes);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int alpha = pixels[i + 3];
                if (alpha == 255) continue;
                pixels[i] = (byte)(255 + (pixels[i] - 255) * alpha / 255);
                pixels[i + 1] = (byte)(255 + (pixels[i + 1] - 255) * alpha / 255);
                pixels[i + 2] = (byte)(255 + (pixels[i + 2] - 255) * alpha / 255);
                pixels[i + 3] = 255;
            }
            return new PixelImage(pixels, data.Width, data.Height);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}

/// <summary>
/// Riconoscimento del testo con i modelli PP-OCRv5 di PaddleOCR (Apache 2.0) eseguiti da ONNX Runtime: un modello trova le
/// righe di testo (DB), un altro le legge (SVTR + CTC). Niente OpenCV: ridimensionamento, soglie e riquadri sono fatti qui.
/// I riquadri sono orizzontali, come il testo delle schermate: il testo ruotato non viene raddrizzato.
/// I modelli restano caricati finché servono e si scaricano dopo un po' di inattività.
/// </summary>
internal static class PaddleOcr
{
    // Rilevamento: valori di PaddleOCR (DBPostProcess)
    private const float DetThreshold = 0.3f, BoxThreshold = 0.6f, UnclipRatio = 1.5f;
    private const int MinBoxSide = 3;
    // Il lato lungo oltre cui l'immagine viene ridotta prima del rilevamento: due monitor affiancati passano interi
    private const int DetMaxSide = 3840;
    // Il testo a schermo è piccolo: le immagini piccole si ingrandiscono, come per il motore di Windows
    private const int DetUpscaleBelow = 1024;
    private const float DetUpscale = 1.5f;

    // Lettura: righe alte 48 px, larghe almeno 320 e al massimo 3200
    private const int RecHeight = 48, RecMinWidth = 320, RecMaxWidth = 3200;
    private const float MinLineScore = 0.5f;
    // Uno spazio più largo di così (in altezze di riga) separa due colonne: tabulazione
    private const float ColumnGap = 2.5f;

    private static readonly TimeSpan IdleUnload = TimeSpan.FromSeconds(90);
    private static readonly Lock Gate = new();
    private static OnnxRuntime.Session? _det, _rec;
    private static string? _recKey;
    private static string[] _chars = [];
    private static System.Threading.Timer? _idle;

    /// <summary>I tempi dell'ultimo riconoscimento, per il log.</summary>
    public static string LastProfile { get; private set; } = "";

    /// <summary>Thread per il calcolo: i core fisici (stimati), al massimo 8. Oltre non guadagna e rallenta il resto del PC.</summary>
    internal static int Threads => Math.Clamp(Environment.ProcessorCount >= 4 ? Environment.ProcessorCount / 2 : Environment.ProcessorCount, 1, 8);

    /// <summary>Le righe di testo dell'immagine, con le parole e i loro rettangoli. Blocca finché non ha finito: va chiamato fuori dal thread dell'interfaccia.</summary>
    public static List<OcrLineBox> Recognize(PixelImage image, string folder, PaddleModel model)
    {
        lock (Gate)
        {
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                Load(folder, model);
                long loaded = timer.ElapsedMilliseconds;
                var boxes = Detect(image);
                long detected = timer.ElapsedMilliseconds;
                var lines = Read(image, boxes);
                LastProfile = $"caricamento {loaded} ms, rilevamento {detected - loaded} ms, lettura di {boxes.Count} righe {timer.ElapsedMilliseconds - detected} ms";
                return OcrLayout.MergeRows(lines);
            }
            finally
            {
                // Riparte il conto dell'inattività
                _idle ??= new System.Threading.Timer(_ => Unload());
                _idle.Change(IdleUnload, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>Libera i modelli (e la loro memoria).</summary>
    public static void Unload()
    {
        lock (Gate)
        {
            _det?.Dispose();
            _rec?.Dispose();
            _det = _rec = null;
            _recKey = null;
        }
    }

    private static void Load(string folder, PaddleModel model)
    {
        _det ??= new OnnxRuntime.Session(PaddleModels.ReadVerified(folder, PaddleModels.Detection.Onnx), Threads);
        string key = folder + "|" + model.Id;
        if (_rec is not null && _recKey == key) return;

        _rec?.Dispose();
        _rec = null;
        _recKey = null;
        string yaml = Encoding.UTF8.GetString(PaddleModels.ReadVerified(folder, model.Config!));
        _chars = ParseDictionary(yaml);
        _rec = new OnnxRuntime.Session(PaddleModels.ReadVerified(folder, model.Onnx), 1);
        _recKey = key;
    }

    // ---- Rilevamento ----

    /// <summary>I riquadri delle righe di testo, in pixel dell'immagine.</summary>
    private static List<RectangleF> Detect(PixelImage image)
    {
        int longest = Math.Max(image.Width, image.Height);
        float scale = longest <= DetUpscaleBelow ? DetUpscale : longest > DetMaxSide ? DetMaxSide / (float)longest : 1f;
        // Il modello vuole lati multipli di 32
        int width = Math.Max(32, (int)MathF.Round(image.Width * scale / 32f) * 32);
        int height = Math.Max(32, (int)MathF.Round(image.Height * scale / 32f) * 32);

        var input = new float[3 * width * height];
        // PaddleOCR normalizza in ordine BGR con media e deviazione di ImageNet
        FillTensor(image, new RectangleF(0, 0, image.Width, image.Height), input, 0, width, height, width, height,
            [0.485f, 0.456f, 0.406f], [0.229f, 0.224f, 0.225f]);
        var map = _det!.Run(input, [1, 3, height, width], out long[] shape);
        if (shape.Length != 4 || shape[2] != height || shape[3] != width) throw new OnnxException("forma inattesa del rilevamento");

        return Boxes(map, width, height, image.Width / (float)width, image.Height / (float)height, image.Width, image.Height);
    }

    /// <summary>Dalla mappa di probabilità ai riquadri: zone collegate sopra soglia, allargate come fa PaddleOCR (unclip).</summary>
    internal static List<RectangleF> Boxes(float[] map, int width, int height, float scaleX, float scaleY, int imageWidth, int imageHeight)
    {
        var boxes = new List<RectangleF>();
        var seen = new bool[width * height];
        var stack = new Stack<int>();
        for (int start = 0; start < map.Length; start++)
        {
            if (seen[start] || map[start] <= DetThreshold) continue;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
            double sum = 0;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int index = stack.Pop();
                int x = index % width, y = index / width;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                sum += map[index];
                count++;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= height) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= width) continue;
                        int next = ny * width + nx;
                        if (seen[next] || map[next] <= DetThreshold) continue;
                        seen[next] = true;
                        stack.Push(next);
                    }
                }
            }

            int w = maxX - minX + 1, h = maxY - minY + 1;
            if (Math.Min(w, h) < MinBoxSide || sum / count < BoxThreshold) continue;
            // Il modello segna il cuore della riga: il riquadro si allarga di area × rapporto / perimetro
            float grow = w * h * UnclipRatio / (2f * (w + h));
            var box = RectangleF.FromLTRB((minX - grow) * scaleX, (minY - grow) * scaleY, (maxX + 1 + grow) * scaleX, (maxY + 1 + grow) * scaleY);
            box.Intersect(new RectangleF(0, 0, imageWidth, imageHeight));
            if (box.Width >= MinBoxSide + 2 && box.Height >= MinBoxSide + 2) boxes.Add(box);
        }
        return boxes;
    }

    // ---- Lettura ----

    private static List<OcrLineBox> Read(PixelImage image, List<RectangleF> boxes)
    {
        // Una riga alla volta su tutti i core: per tensori così piccoli rende molto più dei thread interni del runtime
        // (28 righe: 400 ms a gruppi con 8 thread interni, un quarto così). Il modello si può chiamare da più thread insieme.
        var lines = new OcrLineBox?[boxes.Count];
        var rec = _rec!;
        string[] chars = _chars;
        Parallel.For(0, boxes.Count, new ParallelOptions { MaxDegreeOfParallelism = Threads }, i =>
        {
            var box = boxes[i];
            int width = Math.Clamp((int)MathF.Ceiling(RecHeight * box.Width / box.Height), 1, RecMaxWidth);
            // Multiplo di 8: il modello restituisce una colonna ogni 8 pixel. Il riempimento a destra resta a zero, come in PaddleOCR
            int tensorWidth = (Math.Max(RecMinWidth, width) + 7) / 8 * 8;
            var input = new float[3 * RecHeight * tensorWidth];
            FillTensor(image, box, input, 0, tensorWidth, RecHeight, width, RecHeight, [0.5f, 0.5f, 0.5f], [0.5f, 0.5f, 0.5f]);
            var output = rec.Run(input, [1, 3, RecHeight, tensorWidth], out long[] shape);
            if (shape.Length != 3 || shape[0] != 1) throw new OnnxException("forma inattesa della lettura");
            int steps = (int)shape[1], classes = (int)shape[2];
            if (classes != chars.Length + 2) throw new OnnxException("il dizionario non corrisponde al modello");
            lines[i] = Decode(output, steps, classes, chars, box, tensorWidth / (float)width);
        });
        return [.. lines.Where(line => line is not null).Select(line => line!)];
    }

    /// <summary>
    /// Decodifica CTC di una riga: per ogni colonna il carattere più probabile, senza ripetizioni né vuoti. La colonna dice
    /// anche dove sta il carattere, e da lì si ricavano i rettangoli delle parole. <paramref name="stretch"/> è la larghezza del
    /// tensore divisa per quella occupata dalla riga (il resto è riempimento).
    /// </summary>
    internal static OcrLineBox? Decode(ReadOnlySpan<float> probabilities, int steps, int classes, string[] chars, RectangleF box, float stretch)
    {
        var text = new List<(string Char, float X)>();
        int previous = 0;
        double score = 0;
        for (int t = 0; t < steps; t++)
        {
            var row = probabilities.Slice(t * classes, classes);
            int best = 0;
            for (int c = 1; c < classes; c++)
            {
                if (row[c] > row[best]) best = c;
            }
            if (best != 0 && best != previous)
            {
                // Classe 0 = vuoto, poi il dizionario, l'ultima è lo spazio
                string value = best == classes - 1 ? " " : chars[best - 1];
                float x = Math.Min(1f, (t + 0.5f) / steps * stretch);
                text.Add((value, box.Left + x * box.Width));
                score += row[best];
            }
            previous = best;
        }
        if (text.Count == 0 || score / text.Count < MinLineScore) return null;

        // Passo medio tra i caratteri: metà passo è il margine attorno al centro del primo e dell'ultimo carattere di una parola
        float pitch = text.Count > 1 ? (text[^1].X - text[0].X) / (text.Count - 1) : box.Width;
        pitch = Math.Clamp(pitch, 1f, box.Height);

        var words = new List<OcrWordBox>();
        int start = -1;
        for (int i = 0; i <= text.Count; i++)
        {
            bool space = i == text.Count || string.IsNullOrWhiteSpace(text[i].Char);
            if (!space)
            {
                if (start < 0) start = i;
                continue;
            }
            if (start < 0) continue;
            float left = Math.Max(box.Left, text[start].X - pitch / 2), right = Math.Min(box.Right, text[i - 1].X + pitch / 2);
            if (words.Count == 0) left = box.Left;
            else
            {
                // Mai sopra la parola prima: il confine è a metà dello spazio
                float middle = (words[^1].Bounds.Right + left) / 2;
                if (words[^1].Bounds.Right > left) words[^1] = words[^1] with { Bounds = RectangleF.FromLTRB(words[^1].Bounds.Left, box.Top, middle, box.Bottom) };
                left = Math.Max(left, middle);
            }
            if (i == text.Count) right = box.Right;
            if (right <= left) right = left + 1;
            bool gap = words.Count > 0 && left - words[^1].Bounds.Right > box.Height * ColumnGap;
            string word = string.Concat(text.Skip(start).Take(i - start).Select(c => c.Char));
            words.Add(new OcrWordBox(word, RectangleF.FromLTRB(left, box.Top, right, box.Bottom), gap));
            start = -1;
        }
        return words.Count > 0 ? new OcrLineBox(words) : null;
    }

    /// <summary>
    /// Copia una zona dell'immagine in un tensore CHW (canali B, G, R) ridimensionandola con interpolazione bilineare e
    /// normalizzandola: (valore / 255 − media) / deviazione. Riducendo molto fa la media di più campioni.
    /// <paramref name="rowWidth"/> è la larghezza del tensore, <paramref name="width"/> quella della zona scritta.
    /// </summary>
    internal static void FillTensor(PixelImage image, RectangleF source, float[] tensor, int offset, int rowWidth, int rowHeight,
        int width, int height, float[] mean, float[] deviation)
    {
        byte[] pixels = image.Pixels;
        int plane = rowWidth * rowHeight;
        float stepX = source.Width / width, stepY = source.Height / height;
        int tapsX = Math.Clamp((int)MathF.Round(stepX), 1, 4), tapsY = Math.Clamp((int)MathF.Round(stepY), 1, 4);
        float weight = 1f / (tapsX * tapsY);
        Span<float> sum = stackalloc float[3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                sum.Clear();
                for (int ty = 0; ty < tapsY; ty++)
                {
                    float sy = source.Top + (y + (ty + 0.5f) / tapsY) * stepY - 0.5f;
                    sy = Math.Clamp(sy, 0, image.Height - 1);
                    int y0 = (int)sy, y1 = Math.Min(y0 + 1, image.Height - 1);
                    float fy = sy - y0;
                    for (int tx = 0; tx < tapsX; tx++)
                    {
                        float sx = source.Left + (x + (tx + 0.5f) / tapsX) * stepX - 0.5f;
                        sx = Math.Clamp(sx, 0, image.Width - 1);
                        int x0 = (int)sx, x1 = Math.Min(x0 + 1, image.Width - 1);
                        float fx = sx - x0;
                        int a = (y0 * image.Width + x0) * 4, b = (y0 * image.Width + x1) * 4;
                        int c = (y1 * image.Width + x0) * 4, d = (y1 * image.Width + x1) * 4;
                        for (int channel = 0; channel < 3; channel++)
                        {
                            float top = pixels[a + channel] + (pixels[b + channel] - pixels[a + channel]) * fx;
                            float bottom = pixels[c + channel] + (pixels[d + channel] - pixels[c + channel]) * fx;
                            sum[channel] += top + (bottom - top) * fy;
                        }
                    }
                }
                int target = offset + y * rowWidth + x;
                for (int channel = 0; channel < 3; channel++)
                {
                    tensor[target + channel * plane] = (sum[channel] * weight / 255f - mean[channel]) / deviation[channel];
                }
            }
        }
    }

    // ---- Dizionario ----

    /// <summary>
    /// I caratteri del modello: l'elenco <c>character_dict</c> del file <c>inference.yml</c> che lo accompagna.
    /// Legge solo quello che serve di YAML: una voce per riga, semplice o tra apici.
    /// </summary>
    internal static string[] ParseDictionary(string yaml)
    {
        var chars = new List<string>();
        bool inside = false;
        foreach (string raw in yaml.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (!inside)
            {
                inside = line.TrimEnd() == "  character_dict:";
                continue;
            }
            if (!line.StartsWith("  - ", StringComparison.Ordinal) && line != "  -") break;
            chars.Add(Scalar(line.Length > 4 ? line[4..] : ""));
        }
        if (chars.Count == 0) throw new OnnxException("dizionario dei caratteri non trovato");
        return [.. chars];
    }

    private static string Scalar(string value)
    {
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value[1..^1].Replace("''", "'");
        if (value.Length < 2 || value[0] != '"' || value[^1] != '"') return value;

        var text = new StringBuilder();
        for (int i = 1; i < value.Length - 1; i++)
        {
            char c = value[i];
            if (c != '\\')
            {
                text.Append(c);
                continue;
            }
            char escape = value[++i];
            int digits = escape switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
            if (digits > 0)
            {
                text.Append(char.ConvertFromUtf32(Convert.ToInt32(value.Substring(i + 1, digits), 16)));
                i += digits;
                continue;
            }
            text.Append(escape switch
            {
                '0' => '\0', 'a' => '\a', 'b' => '\b', 't' => '\t', 'n' => '\n', 'v' => '\v', 'f' => '\f', 'r' => '\r', 'e' => '\u001b',
                'N' => '\u0085', '_' => '\u00a0', 'L' => '\u2028', 'P' => '\u2029',
                _ => escape,
            });
        }
        return text.ToString();
    }
}
