using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace SnapEight.Output;

/// <summary>
/// PDF 1.4 di una sola pagina grande quanto l'immagine (96 DPI: 1 px = 0,75 pt), scritto a mano.
/// L'immagine è un XObject RGB a 8 bit compresso senza perdita (FlateDecode); la trasparenza diventa bianca.
/// </summary>
internal static class PdfWriter
{
    private const float PointsPerPixel = 72f / 96f;

    public static void Save(Bitmap image, string path)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(image, stream);
    }

    public static void Write(Bitmap image, Stream output)
    {
        int width = image.Width, height = image.Height;
        byte[] pixels = CompressedRgb(image);
        string w = (width * PointsPerPixel).ToString("0.###", CultureInfo.InvariantCulture);
        string h = (height * PointsPerPixel).ToString("0.###", CultureInfo.InvariantCulture);
        byte[] content = Encoding.ASCII.GetBytes($"q {w} 0 0 {h} 0 0 cm /Im0 Do Q\n");

        var pdf = new PdfStream(output);
        // L'intestazione con byte oltre 127 dice ai programmi che il file è binario
        pdf.Raw("%PDF-1.4\n");
        pdf.Bytes([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>");
        pdf.StreamObject(4, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {pixels.Length} >>", pixels);
        pdf.StreamObject(5, $"<< /Length {content.Length} >>", content);
        pdf.Trailer(rootObject: 1);
    }

    /// <summary>Righe RGB dall'alto in basso, senza padding, compresse con zlib.</summary>
    private static byte[] CompressedRgb(Bitmap image)
    {
        using var opaque = ImageWriter.Flatten(image, Color.White);
        var data = opaque.LockBits(new Rectangle(Point.Empty, opaque.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int rowBytes = opaque.Width * 3;
            byte[] row = new byte[rowBytes];
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                for (int y = 0; y < opaque.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, rowBytes);
                    // GDI+ tiene i pixel come BGR
                    for (int i = 0; i < rowBytes; i += 3) (row[i], row[i + 2]) = (row[i + 2], row[i]);
                    zlib.Write(row, 0, rowBytes);
                }
            }
            return compressed.ToArray();
        }
        finally
        {
            opaque.UnlockBits(data);
        }
    }

    /// <summary>Scrive gli oggetti tenendo gli offset per la tabella xref.</summary>
    private sealed class PdfStream(Stream output)
    {
        private readonly List<long> _offsets = [];
        private long _position;

        public void Raw(string text) => Bytes(Encoding.ASCII.GetBytes(text));

        public void Bytes(ReadOnlySpan<byte> bytes)
        {
            output.Write(bytes);
            _position += bytes.Length;
        }

        public void Object(int number, string body)
        {
            Begin(number);
            Raw(body + "\nendobj\n");
        }

        public void StreamObject(int number, string dictionary, byte[] data)
        {
            Begin(number);
            Raw(dictionary + "\nstream\n");
            Bytes(data);
            Raw("\nendstream\nendobj\n");
        }

        private void Begin(int number)
        {
            // Gli oggetti si scrivono in ordine: 1, 2, 3…
            _offsets.Add(_position);
            Raw($"{number} 0 obj\n");
        }

        public void Trailer(int rootObject)
        {
            long xref = _position;
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (long offset in _offsets) text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
            text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_offsets.Count + 1} /Root {rootObject} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            Raw(text.ToString());
        }
    }
}
