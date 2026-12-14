using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Editor;

/// <summary>
/// Gli oggetti dell'editor dentro il PNG salvato (chunk privato <c>snEd</c>): riaprendo il file in SnapEight
/// testi, frecce e forme tornano modificabili. Gli altri programmi vedono solo l'immagine finale.
/// Contenuto: JSON compresso con lo sfondo senza oggetti, le immagini inserite e gli oggetti con il loro stile.
/// </summary>
internal static class EditorProject
{
    public const string ChunkType = "snEd";
    private const int CurrentVersion = 1;
    private const int MaxChunkBytes = 256 * 1024 * 1024;
    private const int MaxJsonBytes = 512 * 1024 * 1024;
    private const int MaxSide = ImageWriter.MaxSide;
    private const int MaxItems = 10_000, MaxPointValues = 400_000, MaxText = 100_000;

    /// <summary>Il contenuto del chunk: JSON compresso.</summary>
    public static byte[] Serialize(Bitmap background, IReadOnlyList<Drawable> items, int stepStart)
    {
        var images = new List<string>();
        var imageIndex = new Dictionary<Bitmap, int>(ReferenceEqualityComparer.Instance);
        var data = new ProjectData
        {
            Version = CurrentVersion,
            Width = background.Width,
            Height = background.Height,
            StepStart = stepStart,
            Background = ToPngBase64(background),
            Images = images,
            Items = [.. items.Select(item => ToData(item, images, imageIndex))],
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data, AppJsonContext.Default.ProjectData);
        using var output = new MemoryStream();
        using (var zip = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(json);
        return output.ToArray();
    }

    /// <summary>Il PNG da scrivere: l'immagine finale con gli oggetti nel chunk (senza chunk se non ci sono oggetti).</summary>
    public static byte[] EncodePng(Bitmap rendered, Bitmap background, IReadOnlyList<Drawable> items, int stepStart)
    {
        using var stream = new MemoryStream();
        rendered.Save(stream, ImageFormat.Png);
        byte[] png = stream.ToArray();
        return items.Count == 0 ? png : PngChunks.Insert(png, ChunkType, Serialize(background, items, stepStart));
    }

    /// <summary>Un progetto letto da un file: lo sfondo e le immagini degli oggetti appartengono a chi lo riceve.</summary>
    internal sealed record Loaded(Bitmap Background, List<Drawable> Items, int StepStart);

    /// <summary>Il progetto contenuto in un PNG, o null se non c'è o non si legge (si apre allora l'immagine normale).</summary>
    public static Loaded? TryRead(byte[] file)
    {
        var images = new List<Bitmap>();
        Bitmap? background = null;
        try
        {
            if (PngChunks.Read(file, ChunkType) is not { } chunk || chunk.Length > MaxChunkBytes) return null;
            if (Decompress(chunk) is not { } json) return null;
            var data = JsonSerializer.Deserialize(json, AppJsonContext.Default.ProjectData);
            if (data is null || data.Version < 1 || data.Width is <= 0 or > MaxSide || data.Height is <= 0 or > MaxSide) return null;
            if (data.Items?.Count > MaxItems || data.Items?.Any(i => i.Points?.Length > MaxPointValues || i.Text?.Length > MaxText) == true)
                throw new InvalidDataException("Troppi oggetti o oggetti troppo grandi");

            // Un solo budget di pixel per lo sfondo e tutte le immagini inserite
            long pixels = 0;
            Bitmap Decode(string? encoded)
            {
                var image = FromPngBase64(encoded) ?? throw new InvalidDataException("Immagine non valida");
                pixels += (long)image.Width * image.Height;
                if (pixels > ImageWriter.MaxPixels)
                {
                    image.Dispose();
                    throw new InvalidDataException("Immagini salvate troppo grandi");
                }
                return image;
            }
            background = Decode(data.Background);
            if (background.Width != data.Width || background.Height != data.Height) throw new InvalidDataException("Sfondo non valido");
            foreach (string encoded in data.Images ?? []) images.Add(Decode(encoded));
            var items = new List<Drawable>();
            foreach (var item in data.Items ?? [])
            {
                if (FromData(item, images) is { } drawable) items.Add(drawable);
                else App.Log.Info($"Oggetto salvato non riconosciuto ({item.Kind}): saltato");
            }
            // Le immagini che nessun oggetto usa si liberano subito
            var used = items.OfType<ImageDrawable>().Select(i => i.Image).ToHashSet();
            foreach (var unused in images.Where(img => !used.Contains(img))) unused.Dispose();
            return new Loaded(background, items, Math.Clamp(data.StepStart, 0, 100000));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or IOException or FormatException or ExternalException or OutOfMemoryException)
        {
            background?.Dispose();
            images.ForEach(img => img.Dispose());
            App.Log.Error("Lettura degli oggetti salvati nel PNG fallita", ex);
            return null;
        }
    }

    private static byte[]? Decompress(byte[] chunk)
    {
        using var input = new ZLibStream(new MemoryStream(chunk), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (output.Length + read > MaxJsonBytes) return null;
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string ToPngBase64(Bitmap image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length);
    }

    private static Bitmap? FromPngBase64(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        byte[] bytes = Convert.FromBase64String(encoded);
        if (!PngChunks.IsPng(bytes)) return null;
        using var stream = new MemoryStream(bytes);
        using var source = Image.FromStream(stream);
        if (source.Width > MaxSide || source.Height > MaxSide) return null;
        return ImageWriter.ToArgb(source);
    }

    // ---- oggetti <-> dati ---------------------------------------------------------------------

    private static ItemData ToData(Drawable item, List<string> images, Dictionary<Bitmap, int> imageIndex)
    {
        var data = new ItemData
        {
            Kind = item.Kind.ToString(),
            Bounds = [item.Bounds.X, item.Bounds.Y, item.Bounds.Width, item.Bounds.Height],
            Style = item.Style.ToDictionary(),
        };
        switch (item)
        {
            case LineDrawable line: data.Points = [line.Start.X, line.Start.Y, line.End.X, line.End.Y]; break;
            case FreehandDrawable freehand: data.Points = Flatten(freehand.Points); break;
            case PolylineDrawable polyline: data.Points = Flatten(polyline.Points); break;
            case BubbleDrawable bubble: data.Text = bubble.Text; data.Tail = [bubble.Tail.X, bubble.Tail.Y]; break;
            case TextDrawable text: data.Text = text.Text; break;
            case StepDrawable { Pointer: { } tip }: data.Pointer = [tip.X, tip.Y]; break;
            case MagnifierDrawable lens: data.Target = [lens.Target.X, lens.Target.Y]; break;
            case BraceDrawable brace: data.Flip = brace.Flip; break;
            case StampDrawable stamp: data.Stamp = stamp.Stamp.Encode(); break;
            case ImageDrawable picture:
                if (!imageIndex.TryGetValue(picture.Image, out int index))
                {
                    index = images.Count;
                    images.Add(ToPngBase64(picture.Image));
                    imageIndex[picture.Image] = index;
                }
                data.Image = index;
                break;
        }
        return data;
    }

    private static Drawable? FromData(ItemData data, List<Bitmap> images)
    {
        if (!Enum.TryParse(data.Kind, out ToolKind kind) || data.Bounds is not { Length: 4 } b) return null;
        Drawable? item = kind switch
        {
            ToolKind.Rect => new RectDrawable(),
            ToolKind.Ellipse => new EllipseDrawable(),
            ToolKind.Line or ToolKind.Arrow when Point(data.Points, 0) is { } start && Point(data.Points, 2) is { } end =>
                new LineDrawable(kind == ToolKind.Arrow) { Start = start, End = end },
            ToolKind.Freehand => new FreehandDrawable { Points = Points(data.Points) },
            ToolKind.Polyline => new PolylineDrawable { Points = Points(data.Points) },
            ToolKind.Text => new TextDrawable { Text = data.Text ?? "" },
            ToolKind.Bubble when Point(data.Tail, 0) is { } tail => new BubbleDrawable { Text = data.Text ?? "", Tail = tail },
            ToolKind.Step => new StepDrawable { Pointer = Point(data.Pointer, 0) },
            ToolKind.Highlight => new HighlightDrawable(),
            ToolKind.Obfuscate => new ObfuscateDrawable(),
            ToolKind.Magnifier when Point(data.Target, 0) is { } target => new MagnifierDrawable { Target = target },
            ToolKind.Brace => new BraceDrawable { Flip = data.Flip ?? false },
            ToolKind.Stamp when data.Stamp is { } code && StampRef.Decode(code) is { } stamp => new StampDrawable(stamp),
            ToolKind.Image when data.Image is int index && index >= 0 && index < images.Count => new ImageDrawable(images[index]),
            _ => null,
        };
        if (item is null) return null;
        item.Bounds = new RectangleF(b[0], b[1], b[2], b[3]);
        item.Style = Style.FromDictionary(kind, data.Style);
        return item;
    }

    private static float[] Flatten(List<PointF> points) => [.. points.SelectMany(p => new[] { p.X, p.Y })];

    private static List<PointF> Points(float[]? values)
    {
        var list = new List<PointF>();
        if (values is null) return list;
        for (int i = 0; i + 1 < values.Length; i += 2) list.Add(new PointF(values[i], values[i + 1]));
        return list;
    }

    private static PointF? Point(float[]? values, int offset) =>
        values is not null && values.Length >= offset + 2 ? new PointF(values[offset], values[offset + 1]) : null;
}

/// <summary>Il contenuto del chunk <c>snEd</c>.</summary>
internal sealed class ProjectData
{
    public int Version { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int StepStart { get; set; } = 1;
    /// <summary>Lo sfondo senza oggetti, PNG in base64.</summary>
    public string? Background { get; set; }
    /// <summary>Le immagini inserite, PNG in base64; gli oggetti immagine le indicano con la posizione.</summary>
    public List<string>? Images { get; set; }
    public List<ItemData>? Items { get; set; }
}

/// <summary>Un oggetto: tipo, area, stile e i campi propri del tipo (gli altri restano null).</summary>
internal sealed class ItemData
{
    public string Kind { get; set; } = "";
    public float[]? Bounds { get; set; }
    public Dictionary<string, string>? Style { get; set; }
    public string? Text { get; set; }
    /// <summary>Punti in fila (x, y, x, y…): linea e freccia (inizio, fine), mano libera, spezzata.</summary>
    public float[]? Points { get; set; }
    public float[]? Tail { get; set; }
    public float[]? Pointer { get; set; }
    public float[]? Target { get; set; }
    public bool? Flip { get; set; }
    public string? Stamp { get; set; }
    public int? Image { get; set; }
}
