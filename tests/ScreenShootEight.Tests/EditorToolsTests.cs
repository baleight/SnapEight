using System.Drawing;
using ScreenShootEight.Editor;
using ScreenShootEight.Settings;

namespace ScreenShootEight.Tests;

/// <summary>Stili rapidi, varianti grafiche, spezzata, lente, graffa e timbri.</summary>
public class EditorToolsTests
{
    private static Surface NewSurface(int width = 200, int height = 100)
    {
        var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
        return new Surface(image);
    }

    private static void Add(Surface surface, Drawable item) => surface.Apply("", () =>
    {
        surface.Items.Add(item);
        surface.Selection.Clear();
        surface.Selection.Add(item);
    });

    [Fact]
    public void New_style_fields_round_trip_through_settings_dictionary()
    {
        var style = new Style
        {
            ArrowShape = ArrowShape.Block, CornerRadius = 12, Effect = TextEffect.Glow, Accent = Color.FromArgb(255, 1, 2, 3),
            Bubble = BubbleShape.Label, StepShape = StepShape.Pin, StepFormat = StepFormat.Letter, Magnify = 4,
        };
        var loaded = Style.FromDictionary(ToolKind.Rect, style.ToDictionary());
        Assert.Equal(ArrowShape.Block, loaded.ArrowShape);
        Assert.Equal(12, loaded.CornerRadius);
        Assert.Equal(TextEffect.Glow, loaded.Effect);
        Assert.Equal(style.Accent.ToArgb(), loaded.Accent.ToArgb());
        Assert.Equal(BubbleShape.Label, loaded.Bubble);
        Assert.Equal(StepShape.Pin, loaded.StepShape);
        Assert.Equal(StepFormat.Letter, loaded.StepFormat);
        Assert.Equal(4, loaded.Magnify);
    }

    [Fact]
    public void Tool_presets_survive_saving_and_loading_settings()
    {
        string folder = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, "settings.json");
        try
        {
            var settings = AppSettings.LoadFrom(path);
            settings.ToolPresets["Arrow"] = [new Style { Line = Color.Lime, ArrowShape = ArrowShape.Tapered }.ToDictionary()];
            settings.RecentStamps.Add(new StampRef(StampKind.Emoji, "😀").Encode());
            settings.Save();

            var loaded = AppSettings.LoadFrom(path);
            var preset = Style.FromDictionary(ToolKind.Arrow, loaded.ToolPresets["Arrow"][0]);
            Assert.Equal(ArrowShape.Tapered, preset.ArrowShape);
            Assert.Equal(Color.Lime.ToArgb(), preset.Line.ToArgb());
            Assert.Equal(new StampRef(StampKind.Emoji, "😀"), StampRef.Decode(loaded.RecentStamps[0]));
            Assert.Equal(Path.Combine(folder, "Stamps"), loaded.StampsFolder);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Every_tool_with_presets_has_factory_presets_and_they_render()
    {
        foreach (var tool in Enum.GetValues<ToolKind>().Where(Style.HasPresets))
        {
            var presets = Style.DefaultPresets(tool);
            Assert.NotEmpty(presets);
            foreach (var preset in presets)
            {
                using var preview = Previews.Preset(tool, preset, 90, 44);
                // Qualcosa è stato disegnato: non tutti i pixel sono bianchi
                bool drawn = false;
                for (int x = 0; x < preview.Width && !drawn; x += 2)
                    for (int y = 0; y < preview.Height && !drawn; y += 2)
                        drawn = preview.GetPixel(x, y).ToArgb() != Color.White.ToArgb();
                Assert.True(drawn, $"Anteprima vuota per {tool}");
            }
        }
    }

    [Fact]
    public void Applying_a_preset_changes_selected_items_of_that_kind_and_can_be_undone()
    {
        using var surface = NewSurface();
        var rect = new RectDrawable { Bounds = new RectangleF(10, 10, 50, 30) };
        Add(surface, rect);
        var preset = new Style { Line = Color.Blue, CornerRadius = 8 };

        surface.ApplyPreset(ToolKind.Rect, preset);
        Assert.Equal(8, surface.Items[0].Style.CornerRadius);
        Assert.Equal(8, surface.ToolStyles[ToolKind.Rect].CornerRadius);

        surface.Undo();
        Assert.Equal(0, surface.Items[0].Style.CornerRadius);
    }

    [Theory]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]
    [InlineData(52, "AZ")]
    [InlineData(703, "AAA")]
    public void Step_letters_count_like_spreadsheet_columns(int number, string expected) =>
        Assert.Equal(expected, StepDrawable.Label(number, StepFormat.Letter));

    [Fact]
    public void Step_numbers_stay_numbers()
    {
        Assert.Equal("12", StepDrawable.Label(12, StepFormat.Number));
        Assert.Equal("0", StepDrawable.Label(0, StepFormat.Letter));
    }

    [Fact]
    public void RoundRect_stays_inside_the_rectangle()
    {
        var area = new RectangleF(10, 20, 100, 40);
        using var rounded = Geometry.RoundRect(area, 15);
        var bounds = rounded.GetBounds();
        Assert.Equal(area.X, bounds.X, 1);
        Assert.Equal(area.Bottom, bounds.Bottom, 1);
        // L'angolo è tagliato: il vertice del rettangolo resta fuori
        Assert.False(rounded.IsVisible(10.5f, 20.5f));
        Assert.True(rounded.IsVisible(60, 40));
    }

    [Fact]
    public void Block_arrow_polygon_reaches_both_ends_and_is_wide()
    {
        var polygon = Geometry.ArrowPolygon(new PointF(0, 50), new PointF(100, 50), 4, 4, 10, 15, false, true);
        Assert.Contains(new PointF(100, 50), polygon);
        Assert.Equal(0f, polygon.Min(p => p.X), 2);
        Assert.Equal(20f, polygon.Max(p => p.Y) - polygon.Min(p => p.Y), 2);
    }

    [Fact]
    public void Arrow_heads_shrink_on_very_short_arrows()
    {
        var polygon = Geometry.ArrowPolygon(new PointF(0, 0), new PointF(10, 0), 2, 2, 10, 40, true, true);
        Assert.All(polygon, p => Assert.InRange(p.X, -0.01f, 10.01f));
    }

    [Fact]
    public void Circle_tangents_touch_both_circles()
    {
        var t = Geometry.CircleTangents(new PointF(0, 0), 10, new PointF(100, 0), 30);
        Assert.NotNull(t);
        var (a1, b1, _, _) = t.Value;
        Assert.Equal(10f, Geometry.Distance(a1, new PointF(0, 0)), 2);
        Assert.Equal(30f, Geometry.Distance(b1, new PointF(100, 0)), 2);
        Assert.Null(Geometry.CircleTangents(new PointF(0, 0), 50, new PointF(5, 0), 10));
    }

    [Fact]
    public void Polyline_follows_rotation_and_undo()
    {
        using var surface = NewSurface(200, 100);
        var polyline = new PolylineDrawable { Points = [new(10, 20), new(50, 20), new(50, 60)] };
        polyline.UpdateBounds();
        Add(surface, polyline);

        surface.RotateImage(clockwise: true);
        var rotated = (PolylineDrawable)surface.Items[0];
        // In senso orario (x, y) diventa (altezza - y, x)
        Assert.Equal([new PointF(80, 10), new PointF(80, 50), new PointF(40, 50)], rotated.Points);
        Assert.Equal(RectangleF.FromLTRB(40, 10, 80, 50), rotated.Bounds);

        surface.Undo();
        Assert.Equal(new PointF(10, 20), ((PolylineDrawable)surface.Items[0]).Points[0]);
    }

    [Fact]
    public void Polyline_moving_a_vertex_updates_bounds_and_scaling_moves_all_points()
    {
        var polyline = new PolylineDrawable { Points = [new(0, 0), new(10, 0), new(10, 10)] };
        polyline.UpdateBounds();
        var start = polyline.Clone();
        polyline.MoveHandle(2, start, new PointF(30, 40), false, false);
        Assert.Equal(new RectangleF(0, 0, 30, 40), polyline.Bounds);

        var before = polyline.Clone();
        polyline.SetBounds(new RectangleF(0, 0, 60, 80), before);
        Assert.Equal(new PointF(60, 80), polyline.Points[2]);
    }

    [Fact]
    public void Magnifier_is_placed_next_to_the_area_and_follows_crop()
    {
        using var surface = NewSurface(400, 300);
        var magnifier = new MagnifierDrawable { Style = Style.DefaultFor(ToolKind.Magnifier) };
        magnifier.Place(new RectangleF(100, 150, 40, 40), surface.Image.Size);
        Assert.Equal(new PointF(120, 170), magnifier.Target);
        Assert.Equal(magnifier.Bounds.Width, magnifier.Bounds.Height);
        Assert.False(magnifier.Bounds.IntersectsWith(new RectangleF(100, 150, 40, 40)));
        Add(surface, magnifier);

        surface.Tool = ToolKind.Crop;
        typeof(Surface).GetProperty(nameof(Surface.CropArea))!.SetValue(surface, (Rectangle?)new Rectangle(50, 0, 350, 300));
        surface.ApplyCrop();
        var cropped = (MagnifierDrawable)surface.Items[0];
        Assert.Equal(new PointF(70, 170), cropped.Target);
    }

    [Fact]
    public void Magnifier_shows_the_background_enlarged()
    {
        using var surface = NewSurface(300, 200);
        using (var g = Graphics.FromImage(surface.Image)) g.FillRectangle(Brushes.Blue, 40, 40, 20, 20);
        var magnifier = new MagnifierDrawable { Style = new Style { Line = Color.Black, Thickness = 2, Shadow = false, Magnify = 2 } };
        magnifier.Target = new PointF(50, 50);
        magnifier.Bounds = new RectangleF(150, 50, 100, 100);
        Add(surface, magnifier);

        using var rendered = surface.Render();
        // Il centro della lente mostra il quadrato blu
        Assert.Equal(Color.Blue.ToArgb(), rendered.GetPixel(200, 100).ToArgb());
        // A 15 px dal centro della lente (7,5 px nell'immagine) c'è ancora blu: il quadrato è ingrandito
        Assert.Equal(Color.Blue.ToArgb(), rendered.GetPixel(215, 100).ToArgb());
    }

    [Fact]
    public void Step_pointer_moves_with_the_step_and_disappears_inside_it()
    {
        var step = new StepDrawable { Bounds = new RectangleF(0, 0, 30, 30) };
        step.MoveHandle(8, step.Clone(), new PointF(100, 100), false, false);
        Assert.Equal(new PointF(100, 100), step.Pointer);
        step.Offset(10, 5);
        Assert.Equal(new PointF(110, 105), step.Pointer);
        step.MoveHandle(8, step.Clone(), new PointF(20, 20), false, false);
        Assert.Null(step.Pointer);
    }

    [Fact]
    public void Brace_flip_is_undoable()
    {
        using var surface = NewSurface();
        var brace = new BraceDrawable { Bounds = new RectangleF(10, 10, 20, 80) };
        Add(surface, brace);
        surface.FlipBraces();
        Assert.True(((BraceDrawable)surface.Items[0]).Flip);
        surface.Undo();
        Assert.False(((BraceDrawable)surface.Items[0]).Flip);
    }

    [Fact]
    public void Every_new_object_and_variant_renders_without_errors()
    {
        using var surface = NewSurface(400, 300);
        var items = new List<Drawable>
        {
            new RectDrawable { Bounds = new RectangleF(10, 10, 80, 40), Style = new Style { CornerRadius = 10 } },
            new BraceDrawable { Bounds = new RectangleF(100, 10, 20, 80) },
            new BraceDrawable { Bounds = new RectangleF(130, 10, 80, 20), Flip = true },
            new StepDrawable { Bounds = new RectangleF(220, 10, 30, 38), Style = new Style { StepShape = StepShape.Pin, StepFormat = StepFormat.Letter, Fill = Color.Teal }, Pointer = new PointF(300, 80) },
            new StepDrawable { Bounds = new RectangleF(260, 10, 30, 30), Style = new Style { StepShape = StepShape.Plain } },
            new StepDrawable { Bounds = new RectangleF(300, 10, 30, 30), Style = new Style { StepShape = StepShape.Square } },
        };
        foreach (var shape in Enum.GetValues<ArrowShape>())
        {
            foreach (var heads in Enum.GetValues<ArrowHeads>())
            {
                var arrow = new LineDrawable(true) { Style = new Style { ArrowShape = shape, Arrows = heads, Thickness = 4 } };
                arrow.SetPoints(new PointF(10, 120 + (int)heads * 10), new PointF(150, 130 + (int)shape * 10));
                items.Add(arrow);
            }
        }
        foreach (var effect in Enum.GetValues<TextEffect>())
            items.Add(new TextDrawable { Text = "Prova", Bounds = new RectangleF(160, 100 + (int)effect * 30, 120, 28), Style = new Style { Effect = effect, FontSize = 14 } });
        foreach (var bubble in Enum.GetValues<BubbleShape>())
            items.Add(new BubbleDrawable { Text = "Ciao", Bounds = new RectangleF(290, 100 + (int)bubble * 45, 90, 30), Tail = new PointF(300, 140 + (int)bubble * 45), Style = new Style { Bubble = bubble, Fill = Color.White, Shadow = true } });
        var polygon = new PolylineDrawable { Points = [new(20, 250), new(80, 200), new(120, 280)], Style = new Style { Fill = Color.Gray } };
        polygon.UpdateBounds();
        items.Add(polygon);
        foreach (string id in Stamps.Classic.Concat(Stamps.Arrows).Concat(Stamps.Mouse).Concat(Stamps.Texts))
        {
            var stamp = new StampRef(StampKind.Vector, id);
            items.Add(new StampDrawable(stamp) { Bounds = new RectangleF(10, 10, 48 * Stamps.AspectRatio(stamp), 48) });
        }
        items.Add(new StampDrawable(new StampRef(StampKind.File, @"C:\non\esiste.png")) { Bounds = new RectangleF(0, 0, 40, 40) });
        surface.Apply("", () => surface.Items.AddRange(items));

        using var rendered = surface.Render();
        Assert.Equal(new Size(400, 300), rendered.Size);
        Assert.All(items, item => Assert.True(item.HitTest(item.GetHandle(0), 6) || item.Bounds.Width > 0));
    }

    [Fact]
    public void Stamp_reference_round_trips_and_wide_stamps_are_wider_than_tall()
    {
        var stamp = new StampRef(StampKind.File, @"C:\timbri\logo aziendale.png");
        Assert.Equal(stamp, StampRef.Decode(stamp.Encode()));
        Assert.Null(StampRef.Decode("x:qualcosa"));
        Assert.True(Stamps.AspectRatio(new StampRef(StampKind.Vector, "text-confidential")) > 2.5f);
        Assert.Equal(1f, Stamps.AspectRatio(new StampRef(StampKind.Vector, "ok")));
    }

    [Fact]
    public void Stamp_keeps_its_proportions_when_resized()
    {
        var stamp = new StampDrawable(new StampRef(StampKind.Vector, "star")) { Bounds = new RectangleF(0, 0, 40, 40) };
        stamp.MoveHandle(4, stamp.Clone(), new PointF(100, 60), false, false);
        Assert.Equal(stamp.Bounds.Width, stamp.Bounds.Height, 1);
    }

    [Fact]
    public void Emoji_are_drawn_in_color()
    {
        using var emoji = ScreenShootEight.Native.Direct2D.RenderColorText("😀", 64);
        Assert.NotNull(emoji);
        bool colored = false;
        for (int x = 0; x < 64 && !colored; x++)
        {
            for (int y = 0; y < 64 && !colored; y++)
            {
                var c = emoji.GetPixel(x, y);
                colored = c.A > 200 && c.R > 150 && c.G > 100 && c.B < 100;
            }
        }
        Assert.True(colored, "L'emoji non ha pixel gialli: il font a colori non è stato usato");
        Assert.Equal(0, emoji.GetPixel(0, 0).A);
    }

    [Fact]
    public void Polyline_hit_test_uses_the_segments_not_the_whole_box()
    {
        var polyline = new PolylineDrawable { Points = [new(0, 0), new(100, 0), new(100, 100)], Style = new Style { Thickness = 2 } };
        polyline.UpdateBounds();
        Assert.True(polyline.HitTest(new PointF(50, 1), 3));
        Assert.False(polyline.HitTest(new PointF(30, 70), 3));
        polyline.Style.Fill = Color.Gray;
        Assert.True(polyline.HitTest(new PointF(80, 30), 3));
        Assert.True(polyline.Closed);
    }
}
