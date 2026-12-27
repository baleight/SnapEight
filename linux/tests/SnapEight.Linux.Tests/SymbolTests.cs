using System.Drawing.Drawing2D;
using System.Reflection;
using SnapEight.Editor;

namespace SnapEight.Tests;

public class SymbolTests
{
    /// <summary>Tutti i tracciati di <see cref="Symbols"/>, col nome della costante.</summary>
    public static TheoryData<string, string> All()
    {
        var data = new TheoryData<string, string>();
        foreach (var field in typeof(Symbols).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.GetRawConstantValue() is string path) data.Add(field.Name, path);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Every_symbol_parses_and_stays_inside_its_grid(string name, string path)
    {
        using var shape = SymbolPath.Parse(path);
        var bounds = shape.GetBounds();
        Assert.True(shape.PointCount > 3, name);
        // Griglia di 960 unità con l'origine in basso a sinistra: x da 0 a 960, y da -960 a 0
        Assert.True(bounds.Left >= 0 && bounds.Right <= 960, $"{name}: x {bounds.Left}..{bounds.Right}");
        Assert.True(bounds.Top >= -960 && bounds.Bottom <= 0, $"{name}: y {bounds.Top}..{bounds.Bottom}");
        // "Riduci a icona" è un trattino: piatto per disegno
        Assert.True(bounds.Width > 300 && (bounds.Height > 150 || name == nameof(Symbols.Minimize)), $"{name}: troppo piccola ({bounds.Width} x {bounds.Height})");
    }

    [Fact]
    public void Relative_and_absolute_commands_draw_the_same_shape()
    {
        using var absolute = SymbolPath.Parse("M100-200H300V-100H100Z");
        using var relative = SymbolPath.Parse("m100-200h200v100h-200z");
        Assert.Equal(absolute.GetBounds(), relative.GetBounds());
        Assert.Equal(new RectangleF(100, -200, 200, 100), absolute.GetBounds());
    }

    [Fact]
    public void Numbers_may_run_together_and_coordinates_after_a_move_are_lines()
    {
        // "10.5.5" sono due numeri (10,5 e 0,5); le coppie dopo M sono linee
        using var shape = SymbolPath.Parse("M0 0 10.5.5-20-4.5Z");
        var points = shape.PathPoints;
        Assert.Contains(new PointF(10.5f, 0.5f), points);
        Assert.Contains(new PointF(-20f, -4.5f), points);
    }

    [Fact]
    public void Smooth_quadratic_mirrors_the_previous_control_point()
    {
        // Q con controllo (50,-100) fino a (100,0), poi T fino a (200,0): il controllo riflesso è (150,100)
        using var shape = SymbolPath.Parse("M0 0Q50-100 100 0T200 0");
        var bounds = shape.GetBounds();
        Assert.True(bounds.Top < -40 && bounds.Bottom > 40, $"la seconda curva deve scendere sotto la linea: {bounds}");
        Assert.Equal(200f, bounds.Right, 3);
    }

    [Theory]
    [InlineData("M0 0A5 5 0 0 1 10 10")]
    [InlineData("10 10L5 5")]
    [InlineData("M0 0Lx")]
    public void Unsupported_or_broken_paths_are_rejected(string path) =>
        Assert.Throws<FormatException>(() => SymbolPath.Parse(path));

    [Fact]
    public void Symbol_bitmap_is_drawn_in_the_requested_colour()
    {
        using var icon = Icons.Symbol(Symbols.Rectangle, 40, Color.FromArgb(255, 10, 200, 30));
        // Il rettangolo ha il bordo pieno a un sesto dal margine e il centro vuoto
        var edge = icon.GetPixel(20, 8);
        Assert.Equal(255, edge.A);
        Assert.Equal((10, 200, 30), (edge.R, edge.G, edge.B));
        Assert.Equal(0, icon.GetPixel(20, 20).A);
        Assert.Equal(0, icon.GetPixel(1, 1).A);
    }

    [Fact]
    public void Every_tool_has_an_icon()
    {
        foreach (var tool in Enum.GetValues<ToolKind>())
        {
            using var icon = Icons.Tool(tool, 20, Color.White, "12");
            Assert.Equal(new Size(20, 20), icon.Size);
        }
    }
}
