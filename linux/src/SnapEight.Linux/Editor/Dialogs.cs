using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Output;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace SnapEight.Editor;

/// <summary>Una finestra di dialogo con i pulsanti in basso a destra: Invio conferma, Esc annulla.</summary>
internal sealed class DialogWindow : Window
{
    private bool _accepted;

    public DialogWindow(string title, Control content, string accept, string? cancel)
    {
        Title = title;
        CanResize = false;
        CanMinimize = CanMaximize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Ui.StyleWindow(this);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        if (cancel is not null) buttons.Children.Add(new UiButton(null, cancel, Close, ButtonKind.Standard) { MinWidth = 88 });
        buttons.Children.Add(new UiButton(null, accept, Accept, ButtonKind.Primary) { MinWidth = 88 });
        Content = new StackPanel { Margin = new Thickness(20), Children = { content, buttons } };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter) Accept();
        };
    }

    /// <summary>A tutto schermo, col contenuto al centro: per le domande che non devono sfuggire.</summary>
    public void FillScreen()
    {
        SizeToContent = SizeToContent.Manual;
        // Con una dimensione fissa il compositor non potrebbe allargarla
        CanResize = CanMaximize = true;
        WindowState = WindowState.FullScreen;
        if (Content is not Control content) return;
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
    }

    private void Accept()
    {
        _accepted = true;
        Close();
    }

    public async Task<bool> AskAsync(Window? owner)
    {
        if (owner is { IsVisible: true }) await ShowDialog(owner);
        else
        {
            var closed = new TaskCompletionSource();
            Closed += (_, _) => closed.TrySetResult();
            Show();
            await closed.Task;
        }
        return _accepted;
    }
}

/// <summary>Le finestre di dialogo del programma, costruite in codice.</summary>
internal static class Dialogs
{
    private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 440, MinWidth = 260 };

    public static Task MessageAsync(Window? owner, string text, string title = "SnapEight") =>
        new DialogWindow(title, Body(text), "OK", null).AskAsync(owner);

    public static Task<bool> ConfirmAsync(Window? owner, string text, string? accept = null, string title = "SnapEight") =>
        new DialogWindow(title, Body(text), accept ?? L.T("dialog.yes"), L.T("dialog.cancel")).AskAsync(owner);

    private static Grid Rows(params (string Label, Control Editor)[] rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,16,Auto"), RowSpacing = 10 };
        for (int i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Ui.Text(rows[i].Label);
            Grid.SetRow(label, i);
            Grid.SetRow(rows[i].Editor, i);
            Grid.SetColumn(rows[i].Editor, 2);
            grid.Children.Add(label);
            grid.Children.Add(rows[i].Editor);
        }
        return grid;
    }

    /// <summary>Nuova dimensione dell'immagine, con proporzioni bloccate (opzione).</summary>
    public static async Task<Size?> AskSizeAsync(Window owner, Size current)
    {
        var width = Ui.Number(1, ImageWriter.MaxSide, current.Width, width: 130);
        var height = Ui.Number(1, ImageWriter.MaxSide, current.Height, width: 130);
        var keep = new CheckBox { Content = L.T("resize.keepRatio"), IsChecked = true };
        double ratio = current.Width / (double)current.Height;
        bool updating = false;
        void Link(NumericUpDown from, NumericUpDown to, double factor) => from.ValueChanged += (_, _) =>
        {
            if (updating || keep.IsChecked != true || from.Value is not { } value) return;
            updating = true;
            to.Value = Math.Clamp((decimal)Math.Round((double)value * factor), 1, ImageWriter.MaxSide);
            updating = false;
        };
        Link(width, height, 1 / ratio);
        Link(height, width, ratio);
        var dialog = new DialogWindow(L.T("resize.title"), Rows((L.T("resize.width"), width), (L.T("resize.height"), height), ("", keep)), "OK", L.T("dialog.cancel"));
        dialog.Opened += (_, _) => width.Focus();
        if (!await dialog.AskAsync(owner)) return null;
        var size = new Size((int)(width.Value ?? current.Width), (int)(height.Value ?? current.Height));
        if ((long)size.Width * size.Height <= ImageWriter.MaxPixels) return size;
        await MessageAsync(owner, L.T("resize.tooBig"));
        return null;
    }

    /// <summary>Spessore e colore del bordo da aggiungere attorno all'immagine.</summary>
    public static async Task<(int Thickness, Color Color)?> AskBorderAsync(Window owner, Color initial, List<string> recent)
    {
        var color = initial;
        var thickness = Ui.Number(1, 100, 2, width: 130);
        var swatch = Swatch(color);
        DialogWindow dialog = null!;
        var pick = new UiButton(swatch, L.T("border.choose"), async () =>
        {
            if (await AskColorAsync(dialog, color, recent) is not { } chosen) return;
            color = chosen;
            swatch.Repaint((g, s) => PaintSwatch(g, s, color));
        }, ButtonKind.Standard);
        dialog = new DialogWindow(L.T("border.title"), Rows((L.T("border.thickness"), thickness), (L.T("border.color"), pick)), "OK", L.T("dialog.cancel"));
        return await dialog.AskAsync(owner) ? ((int)(thickness.Value ?? 2), color) : null;
    }

    private static void PaintSwatch(Graphics g, Size size, Color color)
    {
        using var bitmap = Icons.ColorSwatch(size.Width, color, false);
        g.DrawImage(bitmap, 0, 0);
    }

    private static Painted Swatch(Color color, double size = 20) => new(size, size, (g, s) => PaintSwatch(g, s, color));

    /// <summary>Scelta di un colore pieno; <paramref name="recent"/> (testo dei colori) compare sotto e si aggiorna.</summary>
    public static async Task<Color?> AskColorAsync(Window owner, Color current, List<string> recent)
    {
        var view = new ColorView
        {
            Color = (current.A == 0 ? Color.White : Color.FromArgb(255, current)).ToAvalonia(),
            IsAlphaEnabled = false, IsAlphaVisible = false, IsColorPaletteVisible = true, IsAccentColorsVisible = false, Width = 340,
        };
        var row = new WrapPanel { MaxWidth = 340, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var color in recent.Select(Style.TextToColor).OfType<Color>().Take(16))
        {
            row.Children.Add(new UiButton(Swatch(color, 22), null, () => view.Color = color.ToAvalonia()) { Padding = new Thickness(3), Height = 28 });
        }
        var dialog = new DialogWindow(L.T("color.title"), new StackPanel { Children = { view, row } }, "OK", L.T("dialog.cancel"));
        if (!await dialog.AskAsync(owner)) return null;
        var picked = Color.FromArgb(view.Color.R, view.Color.G, view.Color.B);
        string text = Style.ColorToText(picked);
        recent.Remove(text);
        recent.Insert(0, text);
        if (recent.Count > 16) recent.RemoveRange(16, recent.Count - 16);
        return picked;
    }

    // ---- file (il selettore è quello del desktop, tramite il portale) -------------------------

    private static FilePickerFileType Images => new(L.T("file.images")) { Patterns = [.. ImageWriter.Readable.SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() })] };

    public static async Task<string[]> OpenImagesAsync(Window owner, bool multiple)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = multiple, FileTypeFilter = [Images], Title = L.T("tray.openFile") });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public static async Task<string?> SaveImageAsync(Window owner, string folder, string name, string format)
    {
        // Il formato predefinito per primo: è quello che il selettore propone
        var formats = ImageWriter.Formats.OrderBy(f => f == format ? 0 : 1);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("editor.saveAs"),
            SuggestedFileName = name + "." + format,
            DefaultExtension = format,
            ShowOverwritePrompt = true,
            SuggestedStartLocation = Directory.Exists(folder) ? await owner.StorageProvider.TryGetFolderFromPathAsync(folder) : null,
            FileTypeChoices = [.. formats.Select(f => new FilePickerFileType(f.ToUpperInvariant()) { Patterns = f == "jpg" ? ["*.jpg", "*.jpeg"] : ["*." + f] })],
        });
        if (file?.TryGetLocalPath() is not { } path) return null;
        // Un'estensione che non sappiamo scrivere darebbe un file col contenuto di un altro tipo
        string extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return extension == "jpeg" || ImageWriter.Formats.Contains(extension) ? path : path + "." + format;
    }

    public static async Task<string?> FolderAsync(Window owner, string current)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            SuggestedStartLocation = Directory.Exists(current) ? await owner.StorageProvider.TryGetFolderFromPathAsync(current) : null,
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>
    /// I comandi del tray non hanno una finestra a cui legare il selettore dei file: se ne apre una piccola per il tempo della scelta.
    /// </summary>
    public static async Task<T> WithOwnerAsync<T>(Window? owner, Func<Window, Task<T>> use)
    {
        if (owner is { IsVisible: true }) return await use(owner);
        var window = new Window { Title = "SnapEight", Width = 320, Height = 80, CanResize = false, Content = new TextBlock { Text = L.T("file.choosing"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        Ui.StyleWindow(window);
        window.Show();
        try { return await use(window); }
        finally { window.Close(); }
    }

    /// <summary>Dopo quanti giorni le catture vanno nel Cestino: la domanda del primo avvio. null se chiusa senza rispondere.</summary>
    public static async Task<int?> AskAutoDeleteAsync(string folder, int current)
    {
        var combo = Ui.Combo(CaptureCleanup.DayChoices.Select(DayName), 160);
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(CaptureCleanup.DayChoices, current));
        combo.Margin = new Thickness(0, 14, 0, 10);
        combo.HorizontalAlignment = HorizontalAlignment.Left;
        var hint = Body(L.T("autoDelete.hint"));
        hint.Foreground = AppTheme.Brush(AppTheme.Current.Muted);
        var title = Ui.Text(L.T("autoDelete.title"), size: 28, bold: true);
        title.TextWrapping = TextWrapping.Wrap;
        title.Margin = new Thickness(0, 0, 0, 14);
        var question = Body(L.T("autoDelete.question", folder));
        question.MaxWidth = hint.MaxWidth = 560;
        question.FontSize = 16;
        var dialog = new DialogWindow(L.T("autoDelete.title"), new StackPanel { MaxWidth = 560, Children = { title, question, combo, hint } }, "OK", null);
        dialog.FillScreen();
        return await dialog.AskAsync(null) ? CaptureCleanup.DayChoices[Math.Max(0, combo.SelectedIndex)] : null;
    }

    public static string DayName(int days) => days == 0 ? L.T("settings.autoDeleteNever") : L.T("settings.autoDeleteDays", days);
}
