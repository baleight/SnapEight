using System.Drawing.Imaging;
using SnapEight.Editor;

namespace SnapEight.Output;

/// <summary>Lettura e scrittura dei file immagine.</summary>
internal static class ImageWriter
{
    /// <summary>I formati in cui si salva. Rispetto a Windows c'è WebP e mancano GIF e TIFF, che Skia non scrive.</summary>
    public static readonly string[] Formats = ["png", "jpg", "bmp", "webp", "pdf"];

    /// <summary>Le estensioni che si possono aprire.</summary>
    public static readonly string[] Readable = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    public static string NormalizeFormat(string? format)
    {
        string f = (format ?? "").Trim().TrimStart('.').ToLowerInvariant();
        return f == "jpeg" ? "jpg" : Formats.Contains(f) ? f : "png";
    }

    /// <summary>
    /// Salva nel formato indicato dall'estensione del percorso. <paramref name="project"/> (gli oggetti dell'editor,
    /// vedi <see cref="EditorProject"/>) si aggiunge solo ai PNG: gli altri formati non hanno dove tenerlo.
    /// </summary>
    public static void Save(Bitmap image, string path, int jpegQuality, byte[]? project = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Si scrive accanto e si rinomina: un'interruzione non lascia a metà un file che c'era già
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            Write(image, temp, NormalizeFormat(Path.GetExtension(path)), jpegQuality, project);
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static void Write(Bitmap image, string path, string format, int jpegQuality, byte[]? project)
    {
        switch (format)
        {
            case "jpg":
                using (var opaque = Flatten(image, Color.White)) opaque.Save(path, ImageFormat.Jpeg, Math.Clamp(jpegQuality, 1, 100));
                break;
            case "bmp":
                using (var opaque = Flatten(image, Color.White)) opaque.Save(path, ImageFormat.Bmp);
                break;
            case "webp": image.Save(path, ImageFormat.Webp); break;
            case "pdf": PdfWriter.Save(image, path); break;
            default:
                byte[] png = ToPng(image);
                File.WriteAllBytes(path, project is null ? png : PngChunks.Insert(png, EditorProject.ChunkType, project));
                break;
        }
    }

    public static byte[] ToPng(Bitmap image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>Legge un file immagine senza tenerlo bloccato.</summary>
    public static Bitmap Load(string path) => Load(File.ReadAllBytes(path));

    /// <summary>Legge un'immagine dal contenuto di un file.</summary>
    public static Bitmap Load(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return (Bitmap)Image.FromStream(stream);
    }

    /// <summary>Limiti di un'immagine da aprire: lato e area (250 milioni di pixel sono circa 1 GB in memoria).</summary>
    internal const int MaxSide = 30000;
    internal const long MaxPixels = 250_000_000;
    /// <summary>Limite dei dati di un'immagine negli appunti o in un trascinamento.</summary>
    internal const long MaxStreamBytes = 256L * 1024 * 1024;

    /// <summary>Un'immagine troppo grande (file preparato apposta o rovinato) si rifiuta invece di esaurire la memoria.</summary>
    internal static void CheckSize(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide || (long)width * height > MaxPixels)
            throw new InvalidDataException($"Immagine troppo grande: {width}x{height}");
    }

    public static Bitmap ToArgb(Image source)
    {
        CheckSize(source.Width, source.Height);
        return new Bitmap(source);
    }

    /// <summary>Copia senza trasparenza, sopra un colore di sfondo.</summary>
    public static Bitmap Flatten(Image source, Color background)
    {
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        g.Clear(background);
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
        return result;
    }

    /// <summary>Mette l'immagine negli appunti come PNG, che tutte le app per Linux leggono. La codifica avviene fuori dal thread dell'interfaccia.</summary>
    public static async Task CopyToClipboardAsync(Bitmap image)
    {
        using var copy = new Bitmap(image);
        byte[] png = await Task.Run(() => ToPng(copy));
        await Clipboard.SetPngAsync(png);
    }

    public static bool IsImageFile(string path) => Readable.Contains(Path.GetExtension(path).ToLowerInvariant());
}
