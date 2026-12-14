using System.Buffers.Binary;
using System.Drawing.Imaging;
using SnapEight.Editor;

namespace SnapEight.Output;

/// <summary>Lettura e scrittura dei file immagine e formati degli appunti.</summary>
internal static class ImageWriter
{
    public static readonly string[] Formats = ["png", "jpg", "bmp", "gif", "tiff", "pdf"];

    public const string OpenFilter = "Immagini|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Tutti i file|*.*";
    public const string SaveFilter = "PNG|*.png|JPEG|*.jpg|BMP|*.bmp|GIF|*.gif|TIFF|*.tiff|PDF|*.pdf";

    public static string NormalizeFormat(string? format)
    {
        string f = (format ?? "").Trim().TrimStart('.').ToLowerInvariant();
        return f switch
        {
            "jpeg" => "jpg",
            "tif" => "tiff",
            _ => Formats.Contains(f) ? f : "png",
        };
    }

    /// <summary>
    /// Salva nel formato indicato dall'estensione del percorso. <paramref name="project"/> (gli oggetti dell'editor,
    /// vedi <see cref="EditorProject"/>) si aggiunge solo ai PNG: gli altri formati non hanno dove tenerlo.
    /// </summary>
    public static void Save(Bitmap image, string path, int jpegQuality, byte[]? project = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        switch (NormalizeFormat(Path.GetExtension(path)))
        {
            case "jpg":
                using (var opaque = Flatten(image, Color.White))
                using (var parameters = new EncoderParameters(1))
                {
                    parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(jpegQuality, 1, 100));
                    var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    opaque.Save(path, codec, parameters);
                }
                break;
            case "bmp":
                using (var opaque = Flatten(image, Color.White)) opaque.Save(path, ImageFormat.Bmp);
                break;
            case "gif": image.Save(path, ImageFormat.Gif); break;
            case "tiff": image.Save(path, ImageFormat.Tiff); break;
            case "pdf": PdfWriter.Save(image, path); break;
            default:
                if (project is null)
                {
                    image.Save(path, ImageFormat.Png);
                    break;
                }
                using (var png = new MemoryStream())
                {
                    image.Save(png, ImageFormat.Png);
                    File.WriteAllBytes(path, PngChunks.Insert(png.ToArray(), EditorProject.ChunkType, project));
                }
                break;
        }
    }

    /// <summary>Legge un file immagine senza tenerlo bloccato.</summary>
    public static Bitmap Load(string path) => Load(File.ReadAllBytes(path));

    /// <summary>Legge un'immagine dal contenuto di un file.</summary>
    public static Bitmap Load(byte[] file)
    {
        using var stream = new MemoryStream(file);
        using var source = Image.FromStream(stream);
        return ToArgb(source);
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
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
        return result;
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

    /// <summary>
    /// Mette l'immagine negli appunti come PNG (browser, Office, app moderne) e come DIB a 32 bit con trasparenza
    /// (<c>CF_DIBV5</c>, app classiche). Windows ricava da questo anche il DIB e la bitmap semplici per le app più vecchie.
    /// </summary>
    public static void CopyToClipboard(Bitmap image)
    {
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        png.Position = 0;
        using var dib = new MemoryStream(BuildDibV5(image));
        var data = new DataObject();
        data.SetData("PNG", false, png);
        data.SetData(DataFormats.GetFormat(ClipboardDibV5).Name, false, dib);
        Clipboard.SetDataObject(data, true, 5, 100);
    }

    private const int ClipboardDibV5 = 17;
    internal const int DibV5HeaderSize = 124;

    /// <summary>
    /// Il blocco <c>CF_DIBV5</c>: intestazione BITMAPV5HEADER (32 bit, BI_BITFIELDS con maschera dell'alfa, sRGB) e pixel
    /// BGRA dal basso verso l'alto, alfa non premoltiplicato. I pixel del tutto trasparenti hanno il colore bianco:
    /// le app che ignorano l'alfa mostrano bianco invece di nero.
    /// </summary>
    internal static byte[] BuildDibV5(Bitmap image)
    {
        int width = image.Width, height = image.Height, stride = width * 4;
        var result = new byte[DibV5HeaderSize + stride * height];
        var h = result.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(h[0..], DibV5HeaderSize);   // bV5Size
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], width);             // bV5Width
        BinaryPrimitives.WriteInt32LittleEndian(h[8..], height);            // bV5Height (positiva: dal basso)
        BinaryPrimitives.WriteInt16LittleEndian(h[12..], 1);                // bV5Planes
        BinaryPrimitives.WriteInt16LittleEndian(h[14..], 32);               // bV5BitCount
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 3);                // bV5Compression = BI_BITFIELDS
        BinaryPrimitives.WriteInt32LittleEndian(h[20..], stride * height);  // bV5SizeImage
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], 3780);             // 96 DPI in pixel per metro
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], 3780);
        BinaryPrimitives.WriteUInt32LittleEndian(h[40..], 0x00FF0000);      // maschere R, G, B, A
        BinaryPrimitives.WriteUInt32LittleEndian(h[44..], 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(h[48..], 0x000000FF);
        BinaryPrimitives.WriteUInt32LittleEndian(h[52..], 0xFF000000);
        BinaryPrimitives.WriteUInt32LittleEndian(h[56..], 0x73524742);      // bV5CSType = LCS_sRGB
        BinaryPrimitives.WriteInt32LittleEndian(h[108..], 4);               // bV5Intent = LCS_GM_IMAGES

        var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, stride);
                for (int x = 3; x < stride; x += 4)
                {
                    if (row[x] == 0) row[x - 3] = row[x - 2] = row[x - 1] = 255;
                }
                row.CopyTo(result, DibV5HeaderSize + (height - 1 - y) * stride);
            }
        }
        finally
        {
            image.UnlockBits(data);
        }
        return result;
    }

    public static Bitmap? FromClipboard()
    {
        try
        {
            if (Clipboard.GetDataObject()?.GetData("PNG") is Stream png)
            {
                if (png.CanSeek && png.Length > MaxStreamBytes) throw new InvalidDataException("Immagine negli appunti troppo grande");
                using (png)
                using (var source = Image.FromStream(png))
                {
                    return ToArgb(source);
                }
            }
            if (Clipboard.ContainsImage())
            {
                using var source = Clipboard.GetImage();
                if (source is not null) return ToArgb(source);
            }
            if (Clipboard.ContainsFileDropList())
            {
                foreach (string? file in Clipboard.GetFileDropList())
                {
                    if (file is not null && IsImageFile(file)) return Load(file);
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException or IOException)
        {
            App.Log.Error("Lettura dell'immagine dagli appunti fallita", ex);
        }
        return null;
    }

    /// <summary>I file immagine di un trascinamento o degli appunti (elenco di file di Esplora file).</summary>
    public static string[] ImageFiles(IDataObject? data) =>
        data?.GetData(DataFormats.FileDrop) is string[] files ? [.. files.Where(f => IsImageFile(f) && File.Exists(f))] : [];

    /// <summary>
    /// Un'immagine che non è un file: PNG o bitmap (appunti, Word, app moderne) oppure il contenuto
    /// di un file virtuale (immagine trascinata da un browser).
    /// </summary>
    public static Bitmap? ImageFromData(IDataObject? data)
    {
        if (data is null) return null;
        try
        {
            foreach (string format in (string[])["PNG", "FileContents"])
            {
                if (data.GetDataPresent(format) && data.GetData(format) is Stream stream)
                {
                    if (stream.CanSeek && stream.Length > MaxStreamBytes) throw new InvalidDataException("Immagine trascinata troppo grande");
                    using (stream)
                    using (var source = Image.FromStream(stream))
                    {
                        return ToArgb(source);
                    }
                }
            }
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is Image bitmap)
            {
                using (bitmap) return ToArgb(bitmap);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException or IOException)
        {
            App.Log.Error("Lettura dell'immagine trascinata fallita", ex);
        }
        return null;
    }

    /// <summary>Vero se i dati contengono qualcosa che <see cref="ImageFiles"/> o <see cref="ImageFromData"/> sa leggere.</summary>
    public static bool HasImage(IDataObject? data) =>
        data is not null && (ImageFiles(data).Length > 0 || data.GetDataPresent("PNG") || data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent("FileContents"));

    public static bool IsImageFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff";
}
