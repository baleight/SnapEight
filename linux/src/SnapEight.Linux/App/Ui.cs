using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SnapEight.Compat;
using SnapEight.Editor;
using SnapEight.Localization;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace SnapEight.App;

/// <summary>Un disegno di dimensione fissa (icona, campione di colore, barretta), fatto con lo stesso codice della versione Windows.</summary>
internal sealed class Painted : CanvasControl
{
    private readonly double _width, _height;
    private Action<Graphics, Size> _paint;

    public Painted(double width, double height, Action<Graphics, Size> paint)
    {
        (_width, _height, _paint) = (width, height, paint);
        Focusable = false;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        OnScaled();
    }

    /// <summary>Un'icona di <see cref="Symbols"/>.</summary>
    public static Painted Symbol(string symbol, double size, Color color) =>
        new(size, size, (g, s) => Icons.PaintSymbol(g, symbol, new RectangleF(0, 0, s.Width, s.Height), color));

    /// <summary>Un'immagine preparata per la dimensione esatta in pixel.</summary>
    public static Painted Picture(double size, Func<int, Bitmap> create) => new(size, size, (g, s) =>
    {
        using var bitmap = create(s.Width);
        g.DrawImage(bitmap, 0, 0);
    });

    protected override void OnScaled() => PixelSize = new Size((int)Math.Round(_width * Scaling), (int)Math.Round(_height * Scaling));

    protected override void OnPaint(Graphics g) => _paint(g, PixelSize);

    public void Repaint(Action<Graphics, Size> paint)
    {
        _paint = paint;
        Invalidate();
    }
}

internal enum ButtonKind { Flat, Standard, Primary }

/// <summary>Un pulsante delle barre e delle finestre: piatto, normale o principale (pieno d'accento); può restare premuto.</summary>
internal sealed class UiButton : Button
{
    private readonly Border? _accentBar;
    private readonly Color _back;
    private bool _checked;

    protected override Type StyleKeyOverride => typeof(Button);

    /// <param name="back">Il fondo su cui sta il pulsante, per i colori dello stato premuto.</param>
    /// <param name="bar">Mostra la barretta d'accento a sinistra quando è <see cref="Checked"/> (colonna degli strumenti).</param>
    public UiButton(Control? icon, string? text, Action action, ButtonKind kind = ButtonKind.Flat, Color? back = null, bool bar = false)
    {
        var p = AppTheme.Current;
        _back = back ?? p.Bar;
        Kind = kind;
        // Il fuoco resta sull'immagine: un clic su una barra non deve rubarle la tastiera
        Focusable = false;
        Height = 32;
        MinWidth = 0;
        Padding = new Thickness(kind == ButtonKind.Flat ? text is null ? 6 : 8 : 12, 0);
        BorderThickness = new Thickness(kind == ButtonKind.Standard ? 1 : 0);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null) row.Children.Add(icon);
        if (text is not null) row.Children.Add(Label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (bar)
        {
            Padding = default;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _accentBar = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = AppTheme.Brush(p.Accent), HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
            Content = new Panel { Children = { row, _accentBar } };
        }
        else Content = row;
        Click += (_, _) => action();
        Paint();
    }

    public ButtonKind Kind { get; }
    public TextBlock? Label { get; }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (value == _checked) return;
            _checked = value;
            if (_accentBar is not null) _accentBar.IsVisible = value;
            Paint();
        }
    }

    private void Paint()
    {
        var p = AppTheme.Current;
        var (normal, hover, pressed) = Kind switch
        {
            ButtonKind.Primary => (p.Accent, p.AccentHover, p.AccentPressed),
            ButtonKind.Standard => (p.Field, p.HoverOn(p.Field), p.HoverOn(p.Field)),
            _ => _checked ? (p.SelectedOn(_back), p.SelectedOn(_back), p.SelectedOn(_back)) : (Color.Transparent, p.Hover, p.Pressed),
        };
        var ink = Kind == ButtonKind.Primary ? p.AccentText : p.Text;
        void Set(string key, Color color) => Resources[key] = AppTheme.Brush(color);
        Set("ButtonBackground", normal);
        Set("ButtonBackgroundPointerOver", hover);
        Set("ButtonBackgroundPressed", pressed);
        Set("ButtonBackgroundDisabled", Kind == ButtonKind.Flat ? Color.Transparent : p.HoverOn(_back));
        Set("ButtonForeground", ink);
        Set("ButtonForegroundPointerOver", ink);
        Set("ButtonForegroundPressed", ink);
        Set("ButtonForegroundDisabled", Color.FromArgb(110, p.Text));
        foreach (string state in (string[])["", "PointerOver", "Pressed", "Disabled"]) Set("ButtonBorderBrush" + state, p.Border);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Le icone sono disegni: da disattivate si schiariscono
        if (change.Property == IsEnabledProperty && Content is Control content) content.Opacity = IsEnabled ? 1 : 0.38;
    }
}

/// <summary>Piccoli aiuti per costruire le finestre in codice.</summary>
internal static class Ui
{
    public static T Tip<T>(this T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        ToolTip.SetShowDelay(control, 500);
        return control;
    }

    public static T Docked<T>(this T control, Dock dock) where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    public static TextBlock Text(string text, Color? color = null, double? size = null, bool bold = false)
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };
        if (color is { } c) block.Foreground = AppTheme.Brush(c);
        if (size is { } s) block.FontSize = s;
        return block;
    }

    public static Border Separator() => new()
    {
        Width = 1, Height = 20, Margin = new Thickness(6, 0), Background = AppTheme.Brush(AppTheme.Current.Border), VerticalAlignment = VerticalAlignment.Center,
    };

    public static MenuItem Item(string text, Action action, string shortcut = "", bool enabled = true)
    {
        // Il nome della scorciatoia è solo testo: i tasti li gestisce la finestra
        var header = new DockPanel { MinWidth = 180 };
        if (shortcut.Length > 0) header.Children.Add(Text(shortcut, AppTheme.Current.Muted).Docked(Dock.Right));
        header.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 0, 24, 0) });
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    public static NumericUpDown Number(int min, int max, int value, int increment = 1, double width = 110) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Increment = increment, FormatString = "0", Width = width,
        MinHeight = 28, Height = 30, Padding = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
    };

    public static ComboBox Combo(IEnumerable<string> items, double width) => new()
    {
        ItemsSource = items.ToList(), Width = width, Height = 30, MinHeight = 28, Padding = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Dimensione fissa: i compositor a riquadri (niri, sway) aprono fluttuanti le finestre che non si possono ridimensionare.</summary>
    public static void FixSize(Window window, double width, double height)
    {
        (window.Width, window.MinWidth, window.MaxWidth) = (width, width, width);
        (window.Height, window.MinHeight, window.MaxHeight) = (height, height, height);
        window.CanResize = window.CanMaximize = false;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    /// <summary>Aspetto comune delle finestre: colori, carattere, icona.</summary>
    public static void StyleWindow(Window window)
    {
        window.RequestedThemeVariant = AppTheme.Current.Dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        ThemeResources.Fill(window.Resources, AppTheme.Current);
        window.Background = AppTheme.Brush(AppTheme.Current.Background);
        window.Foreground = AppTheme.Brush(AppTheme.Current.Text);
        window.FontFamily = new Avalonia.Media.FontFamily(Fonts.Resolve("Segoe UI"));
        window.FontSize = 13;
        window.Icon = SnapApp.Icon;
    }
}
