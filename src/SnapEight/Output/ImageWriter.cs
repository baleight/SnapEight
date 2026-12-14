using System.Drawing.Imaging;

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

    /// <summary>Salva nel formato indicato dall'estensione del percorso.</summary>
    public static void Save(Bitmap image, string path, int jpegQuality)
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
            default: image.Save(path, ImageFormat.Png); break;
        }
    }

    /// <summary>Legge un file immagine senza tenerlo bloccato.</summary>
    public static Bitmap Load(string path)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var source = Image.FromStream(stream);
        return ToArgb(source);
    }

    public static Bitmap ToArgb(Image source)
    {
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

    /// <summary>Mette l'immagine negli appunti come PNG (browser, app moderne) e come bitmap/DIB (Office, app classiche).</summary>
    public static void CopyToClipboard(Bitmap image)
    {
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        png.Position = 0;
        using var opaque = Flatten(image, Color.White);
        var data = new DataObject();
        data.SetData("PNG", false, png);
        data.SetData(DataFormats.Bitmap, true, opaque);
        Clipboard.SetDataObject(data, true, 5, 100);
    }

    public static Bitmap? FromClipboard()
    {
        try
        {
            if (Clipboard.GetDataObject()?.GetData("PNG") is Stream png)
            {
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
