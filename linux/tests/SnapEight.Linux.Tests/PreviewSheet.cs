using System.Drawing;
using SnapEight.Editor;
using SnapEight.Output;

namespace SnapEight.Tests;

/// <summary>Un foglio con tutti gli stili rapidi e i timbri, da guardare: si crea solo se <c>SNAPEIGHT_PREVIEW</c> dice dove salvarlo.</summary>
public class PreviewSheet
{
    [Fact]
    public void Save_all_presets_and_stamps()
    {
        if (Environment.GetEnvironmentVariable("SNAPEIGHT_PREVIEW") is not { Length: > 0 } path) return;
        SnapEight.Localization.L.Load("it");
        ToolKind[] tools = [.. Enum.GetValues<ToolKind>().Where(Style.HasPresets)];
        using var sheet = new Bitmap(1500, tools.Length * 90 + 220);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.WhiteSmoke);
        for (int row = 0; row < tools.Length; row++)
        {
            int x = 10;
            foreach (var style in Style.DefaultPresets(tools[row]))
            {
                using var preview = Previews.Preset(tools[row], style, 156, 80);
                g.DrawImage(preview, x, row * 90 + 5);
                x += 164;
            }
        }
        int sx = 10, sy = tools.Length * 90 + 10;
        foreach (string id in Stamps.Classic.Concat(Stamps.Arrows).Concat(Stamps.Mouse).Concat(Stamps.Texts))
        {
            var stamp = new StampRef(StampKind.Vector, id);
            float w = 48 * Stamps.AspectRatio(stamp);
            if (sx + w > 1490) (sx, sy) = (10, sy + 54);
            Stamps.Draw(g, stamp, new RectangleF(sx, sy, w, 48), Color.FromArgb(215, 30, 30));
            sx += (int)w + 8;
        }
        ImageWriter.Save(sheet, path, 90);
    }
}
