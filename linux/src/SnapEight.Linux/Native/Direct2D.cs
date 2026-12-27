using System.Drawing.Imaging;
using SkiaSharp;

namespace SnapEight.Native;

/// <summary>Le emoji a colori. Su Windows servono Direct2D e DirectWrite (da qui il nome, che i timbri usano); qui basta Skia.</summary>
internal static class Direct2D
{
    /// <summary>L'emoji centrata in un quadrato di <paramref name="size"/> pixel, o null se nessun carattere installato ce l'ha.</summary>
    public static Bitmap? RenderColorText(string text, int size)
    {
        int codepoint = char.ConvertToUtf32(text, 0);
        var face = Fonts.ColorEmoji(codepoint) ?? Fonts.Fallback(codepoint, FontStyle.Regular);
        if (face is null) return null;
        using var font = Fonts.Configure(face, size * 0.8f, FontStyle.Regular);
        // Il selettore di variante dice "a colori": non è un simbolo da disegnare
        string glyphs = text.Replace("\uFE0F", "");
        font.MeasureText(glyphs, out var bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        float fit = Math.Min(1f, size * 0.96f / Math.Max(bounds.Width, bounds.Height));

        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var canvas = new SKCanvas(bitmap.Writable());
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        canvas.Translate(size / 2f, size / 2f);
        canvas.Scale(fit);
        canvas.DrawText(glyphs, -bounds.MidX, -bounds.MidY, font, paint);
        canvas.Flush();
        return bitmap;
    }
}
