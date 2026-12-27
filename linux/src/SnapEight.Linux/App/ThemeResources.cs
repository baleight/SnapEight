using Avalonia.Controls;

namespace SnapEight.App;

/// <summary>I colori della palette al posto di quelli del tema Fluent, per i controlli standard di Avalonia.</summary>
internal static class ThemeResources
{
    public static void Fill(IResourceDictionary r, Palette p)
    {
        void Set(Color color, params string[] keys)
        {
            var brush = Theme.Brush(color);
            foreach (string key in keys) r[key] = brush;
        }
        r["SystemAccentColor"] = p.Accent.ToAvalonia();
        foreach (string n in (string[])["Dark1", "Dark2", "Dark3", "Light1", "Light2", "Light3"]) r["SystemAccentColor" + n] = p.Accent.ToAvalonia();
        r["ControlCornerRadius"] = new Avalonia.CornerRadius(Theme.ControlRadius);
        r["OverlayCornerRadius"] = new Avalonia.CornerRadius(Theme.PanelRadius);
        r["ContentControlThemeFontFamily"] = new Avalonia.Media.FontFamily(Fonts.Resolve("Segoe UI"));
        r["ControlContentThemeFontSize"] = 13d;

        Set(p.Text, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "ComboBoxForeground",
            "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed", "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver",
            "ComboBoxItemForeground", "ComboBoxItemForegroundPointerOver", "ComboBoxItemForegroundSelected", "ToolTipForeground");
        Set(p.Field, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "ComboBoxBackground", "ButtonBackground", "RepeatButtonBackground");
        Set(p.HoverOn(p.Field), "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "RepeatButtonBackgroundPointerOver");
        Set(p.Border, "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed",
            "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "MenuFlyoutPresenterBorderBrush", "ComboBoxDropDownBorderBrush", "ToolTipBorderBrush");
        Set(p.Accent, "TextControlBorderBrushFocused");
        Set(p.Surface, "MenuFlyoutPresenterBackground", "ComboBoxDropDownBackground", "ToolTipBackground", "FlyoutPresenterBackground");
        Set(p.Muted, "TextControlPlaceholderForeground");
        // I pannelli a comparsa (stili rapidi, timbri) sono larghi quanto serve
        r["FlyoutThemeMaxWidth"] = 900d;
        r["FlyoutThemeMaxHeight"] = 900d;
        r["ComboBoxMinHeight"] = 28d;
        r["TextControlThemeMinHeight"] = 28d;
    }
}
