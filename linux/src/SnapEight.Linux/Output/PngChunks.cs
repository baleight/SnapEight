using System.Buffers.Binary;
using System.Text;

namespace SnapEight.Output;

/// <summary>
/// Lettura e scrittura di chunk aggiuntivi in un file PNG. Un chunk privato e accessorio (per esempio <c>snEd</c>)
/// viene ignorato dagli altri programmi: l'immagine resta normale per tutti.
/// </summary>
internal static class PngChunks
{
    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    /// <summary>CRC32 del PNG (calcolato su tipo + dati del chunk).</summary>
    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= Signature.Length && data[..Signature.Length].SequenceEqual(Signature);

    /// <summary>Il PNG con un chunk in più subito prima di <c>IEND</c>; un chunk dello stesso tipo già presente viene tolto.</summary>
    public static byte[] Insert(byte[] png, string type, byte[] data)
    {
        if (!IsPng(png)) throw new ArgumentException("Non è un file PNG", nameof(png));
        byte[] typeBytes = TypeBytes(type);
        using var result = new MemoryStream(png.Length + data.Length + 12);
        result.Write(Signature);
        bool written = false;
        foreach (var chunk in Chunks(png) ?? throw new ArgumentException("PNG rovinato", nameof(png)))
        {
            if (chunk.Type.SequenceEqual(typeBytes)) continue;
            if (!written && chunk.Type.SequenceEqual("IEND"u8))
            {
                WriteChunk(result, typeBytes, data);
                written = true;
            }
            result.Write(png, chunk.Start, chunk.TotalLength);
        }
        return result.ToArray();
    }

    /// <summary>I dati del primo chunk del tipo dato, o null se manca o se il file è rovinato (CRC sbagliato, lunghezze impossibili).</summary>
    public static byte[]? Read(byte[] png, string type)
    {
        if (!IsPng(png)) return null;
        byte[] typeBytes = TypeBytes(type);
        if (Chunks(png) is not { } chunks) return null;
        foreach (var chunk in chunks)
        {
            if (!chunk.Type.SequenceEqual(typeBytes)) continue;
            var content = png.AsSpan(chunk.Start + 4, 4 + chunk.Length);
            uint stored = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(chunk.Start + 8 + chunk.Length, 4));
            return Crc(content) == stored ? content[4..].ToArray() : null;
        }
        return null;
    }

    private static byte[] TypeBytes(string type)
    {
        if (type.Length != 4) throw new ArgumentException("Il tipo di un chunk ha 4 lettere", nameof(type));
        return Encoding.ASCII.GetBytes(type);
    }

    private static void WriteChunk(Stream output, byte[] type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        byte[] crcInput = [.. type, .. data];
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(crcInput));
        output.Write(number);
    }

    private readonly record struct Chunk(int Start, int Length, byte[] Type)
    {
        /// <summary>Lunghezza + tipo + dati + CRC.</summary>
        public int TotalLength => Length + 12;
    }

    /// <summary>I chunk in ordine, o null se una lunghezza esce dal file.</summary>
    private static List<Chunk>? Chunks(byte[] png)
    {
        var list = new List<Chunk>();
        int position = Signature.Length;
        while (position + 12 <= png.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(position, 4));
            if (length > int.MaxValue || position + 12L + length > png.Length) return null;
            var chunk = new Chunk(position, (int)length, png.AsSpan(position + 4, 4).ToArray());
            list.Add(chunk);
            position += chunk.TotalLength;
            if (chunk.Type.SequenceEqual("IEND"u8)) return list;
        }
        return null;
    }
}
