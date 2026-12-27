using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SnapEight.Capture;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Output;
using Bitmap = System.Drawing.Bitmap;
using Brushes = Avalonia.Media.Brushes;
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;
using Size = System.Drawing.Size;

namespace SnapEight.App;

/// <summary>Un file dello storico, con la miniatura quando è pronta.</summary>
internal sealed record HistoryItem(string Path, string Name, string Detail, DateTime Stamp);

/// <summary>
/// Storico delle catture: le immagini della cartella catture, dalla più recente. È una finestra di dimensione fissa, che i
/// compositor a riquadri aprono fluttuante; non si chiude perdendo il fuoco, perché su Wayland il fuoco può seguire il mouse.
/// </summary>
internal sealed class HistoryWindow : Window
{
    private const int MaxFiles = 500;

    private readonly AppController _app;
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent, Padding = new Thickness(8, 0) };
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock _status = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, (DateTime Stamp, Bitmap Image)> _thumbs = [];
    /// <summary>Due miniature alla volta: bastano, e il resto del programma resta pronto.</summary>
    private readonly SemaphoreSlim _loading = new(2);
    private readonly List<HistoryRow> _rows = [];
    private FileSystemWatcher? _watcher;
    private string _folder = "";
    private string? _select;
    private bool _importing, _draggingOut, _closed;
    private (Avalonia.Point Start, PointerPressedEventArgs Args)? _press;

    /// <param name="select">Un file della cartella da mostrare selezionato, per esempio la cattura appena salvata.</param>
    public HistoryWindow(AppController app, string? select = null)
    {
        (_app, _select) = (app, select);
        Title = L.T("history.title");
        Ui.StyleWindow(this);
        Ui.FixSize(this, PanelWidth, PanelHeight);
        var p = AppTheme.Current;
        Background = AppTheme.Brush(p.Surface);
        _empty.Foreground = _status.Foreground = AppTheme.Brush(p.Muted);
        // Il fondo delle righe lo disegna HistoryRow, uguale in tutti gli stati
        foreach (string state in (string[])["Selected", "SelectedPointerOver", "SelectedPressed", "SelectedUnfocused", "PointerOver", "Pressed"])
            _list.Resources["ListBoxItemBackground" + state] = Brushes.Transparent;
        foreach (string state in (string[])["", "Low", "MediumLow", "Medium", "MediumHigh", "High"])
        {
            _list.Resources["SystemControlHighlightListAccent" + state + "Brush"] = Brushes.Transparent;
            _list.Resources["SystemControlHighlightList" + state + "Brush"] = Brushes.Transparent;
        }

        var header = new DockPanel { Height = 48, Margin = new Thickness(16, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        buttons.Children.Add(HeaderButton("history.openFolder", Symbols.FolderOpen, () => _app.Execute(AppCommand.OpenFolder)));
        buttons.Children.Add(HeaderButton("history.settings", Symbols.Settings, () => _app.Execute(AppCommand.Settings)));
        buttons.Children.Add(HeaderButton("history.close", Symbols.Close, Close, "Esc"));
        header.Children.Add(buttons.Docked(Dock.Right));
        header.Children.Add(Ui.Text(L.T("history.heading"), size: 16, bold: true));

        var footer = new Border { Height = 40, Padding = new Thickness(16, 0), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = AppTheme.Brush(p.Line), Child = _status };
        Content = new DockPanel
        {
            Children = { header.Docked(Dock.Top), footer.Docked(Dock.Bottom), new Panel { Children = { _list, _empty } } },
        };

        _list.ItemContainerTheme = RowTheme();
        _list.ItemTemplate = new FuncDataTemplate<HistoryItem>((item, _) => item is null ? null : new HistoryRow(this, item));
        _list.SelectionChanged += (_, _) => UpdateRows();
        _list.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual) OpenSelected();
        };
        _list.ContextMenu = BuildMenu();

        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerPressedEvent, (_, e) => _press = e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed ? (e.GetPosition(_list), e) : null,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnListMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, (_, _) => _press = null, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = !_draggingOut && !_importing && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _reloadTimer.Tick += (_, _) => Reload();
        Opened += (_, _) =>
        {
            Reload(_select is null ? null : [_select]);
            _select = null;
            _list.Focus();
        };
        // La cartella può essere cambiata nelle impostazioni
        Activated += (_, _) =>
        {
            if (_folder.Length > 0 && _folder != _app.Settings.EffectiveOutputFolder) Reload();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _watcher?.Dispose();
            _reloadTimer.Stop();
            ClearThumbs();
        };
    }

    public const int PanelWidth = 380, PanelHeight = 640;

    /// <summary>
    /// Dove si apre la tendina: accanto alla barra su cui si è fatto clic (<paramref name="click"/>), centrata sull'icona e
    /// tutta dentro il monitor. La barra è sul bordo più vicino al clic.
    /// </summary>
    internal static System.Drawing.Point DropDownPosition(System.Drawing.Point click, Size screen)
    {
        const int gap = 8, bar = 36;
        int right = screen.Width - click.X, bottom = screen.Height - click.Y;
        // Negli angoli vincono le barre orizzontali, le più comuni
        int nearest = Math.Min(click.Y, bottom);
        if (nearest > bar) nearest = Math.Min(nearest, Math.Min(click.X, right));
        // Oltre la barra: almeno il suo spessore tipico, di più se il clic è più lontano dal bordo
        int inset = Math.Max(bar, nearest + bar / 2) + gap;
        int x = click.X - PanelWidth / 2, y = click.Y - PanelHeight / 2;
        if (nearest == click.Y) y = inset;
        else if (nearest == bottom) y = screen.Height - inset - PanelHeight;
        else if (nearest == click.X) x = inset;
        else x = screen.Width - inset - PanelWidth;
        return new(Math.Clamp(x, gap, Math.Max(gap, screen.Width - PanelWidth - gap)), Math.Clamp(y, gap, Math.Max(gap, screen.Height - PanelHeight - gap)));
    }

    private static UiButton HeaderButton(string key, string symbol, Action action, string shortcut = "") =>
        new UiButton(Painted.Symbol(symbol, 20, AppTheme.Current.Text), null, action, back: AppTheme.Current.Surface).Tip(shortcut.Length > 0 ? $"{L.T(key)} ({shortcut})" : L.T(key));

    private static Avalonia.Styling.ControlTheme RowTheme() => new(typeof(ListBoxItem))
    {
        BasedOn = Avalonia.Application.Current!.TryGetResource(typeof(ListBoxItem), null, out object? theme) ? theme as Avalonia.Styling.ControlTheme : null,
        Setters =
        {
            new Avalonia.Styling.Setter(PaddingProperty, new Thickness(0, 2)),
            new Avalonia.Styling.Setter(HeightProperty, 72d),
            new Avalonia.Styling.Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
        },
    };

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(L.T("history.open"), OpenSelected, L.T("key.enter")));
        menu.Items.Add(Ui.Item(L.T("history.copy"), CopySelected, "Ctrl+C"));
        menu.Items.Add(Ui.Item(L.T("history.showInFolder"), () =>
        {
            if (SelectedPaths().FirstOrDefault() is { } path) _ = Destinations.ShowInFolderAsync(path);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item(L.T("history.delete"), () => _ = DeleteSelectedAsync(), L.T("key.delete")));
        menu.Opening += (_, e) => e.Cancel = _list.SelectedItems?.Count is null or 0;
        return menu;
    }

    /// <summary>Con la finestra già aperta: ricarica la cartella e seleziona il file indicato.</summary>
    public void ShowFile(string path)
    {
        Reload([path]);
        Activate();
    }

    // ---- righe --------------------------------------------------------------------------------

    internal bool ShowsActions(HistoryItem item) => _list.SelectedItems is { Count: 1 } selected && Equals(selected[0], item);
    internal bool IsSelected(HistoryItem item) => _list.SelectedItems?.Contains(item) == true;

    internal void Attach(HistoryRow row) => _rows.Add(row);
    internal void Detach(HistoryRow row) => _rows.Remove(row);

    private void UpdateRows()
    {
        foreach (var row in _rows) row.Refresh();
    }

    /// <summary>La miniatura già pronta, oppure null: in quel caso si prepara in background e poi la riga si ridisegna.</summary>
    internal Bitmap? Thumbnail(HistoryRow row, Size size, float radius)
    {
        if (_thumbs.TryGetValue(row.Item.Path, out var ready) && ready.Stamp == row.Item.Stamp && ready.Image.Size == size) return ready.Image;
        // La scala del monitor arriva dopo il primo disegno: a dimensione diversa la miniatura si rifà
        if (row.Requested != size)
        {
            row.Requested = size;
            _ = LoadThumbAsync(row, size, radius);
        }
        return null;
    }

    private async Task LoadThumbAsync(HistoryRow row, Size size, float radius)
    {
        await _loading.WaitAsync();
        try
        {
            // Scorrendo in fretta, molte righe sono già sparite quando arriva il loro turno
            if (_closed || row.Requested != size || !_rows.Contains(row)) return;
            var (path, stamp) = (row.Item.Path, row.Item.Stamp);
            var thumb = await Task.Run(() => CreateThumbnail(path, size, radius));
            if (_closed)
            {
                thumb.Dispose();
                return;
            }
            if (_thumbs.TryGetValue(path, out var old)) old.Image.Dispose();
            _thumbs[path] = (stamp, thumb);
            foreach (var shown in _rows.Where(r => r.Item.Path == path)) shown.Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            // Spesso è un file ancora in scrittura: il FileSystemWatcher farà ricaricare
            Log.Warn($"Miniatura non creata per {row.Item.Path}: {ex.Message}");
        }
        finally
        {
            _loading.Release();
        }
    }

    private void ClearThumbs()
    {
        foreach (var (_, image) in _thumbs.Values) image.Dispose();
        _thumbs.Clear();
    }

    /// <summary>Il riquadro arrotondato della miniatura, col suo fondo e il bordo sottile.</summary>
    internal static void PaintTile(Graphics g, Size size, float radius, Bitmap? source)
    {
        var p = AppTheme.Current;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = AppTheme.RoundRect(new RectangleF(0.5f, 0.5f, size.Width - 1f, size.Height - 1f), radius);
        using (var back = new SolidBrush(p.Field)) g.FillPath(back, shape);
        if (source is not null)
        {
            // Riempie il riquadro (delle immagini alte si vede la parte in alto), senza ingrandire quelle piccole
            double scale = Math.Min(1.0, Math.Max((double)size.Width / source.Width, (double)size.Height / source.Height));
            int w = Math.Max(1, (int)Math.Round(source.Width * scale)), h = Math.Max(1, (int)Math.Round(source.Height * scale));
            int top = h <= size.Height ? (size.Height - h) / 2 : 0;
            var state = g.Save();
            g.SetClip(shape);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new RectangleF((size.Width - w) / 2, top, w, h));
            g.Restore(state);
        }
        using var pen = new Pen(AppTheme.Blend(p.Border, p.Text, 0.12f));
        g.DrawPath(pen, shape);
    }

    internal static Bitmap CreateThumbnail(string path, Size size, float radius)
    {
        using var source = ImageWriter.Load(path);
        var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        PaintTile(g, size, radius, source);
        return result;
    }

    // ---- caricamento --------------------------------------------------------------------------

    /// <summary>Le immagini della cartella dalla più recente, al massimo <see cref="MaxFiles"/>.</summary>
    internal static List<HistoryItem> Read(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            return
            [
                .. new DirectoryInfo(folder).EnumerateFiles().Where(f => ImageWriter.IsImageFile(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxFiles)
                    .Select(f => new HistoryItem(f.FullName, f.Name, $"{f.LastWriteTime:g}  ·  {FormatSize(f.Length)}", f.LastWriteTimeUtc)),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Lettura della cartella catture fallita: " + folder, ex);
            return [];
        }
    }

    internal static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    /// <param name="select">File da selezionare al posto della selezione attuale (ad esempio quelli appena importati).</param>
    private void Reload(IEnumerable<string>? select = null)
    {
        _reloadTimer.Stop();
        var timer = Stopwatch.StartNew();
        string folder = _app.Settings.EffectiveOutputFolder;
        if (folder != _folder)
        {
            _folder = folder;
            ClearThumbs();
            Watch(folder);
        }
        var selected = (select ?? SelectedPaths()).Select(Path.GetFullPath).ToHashSet();
        var items = Read(folder);
        _list.ItemsSource = items;
        foreach (var item in items.Where(i => selected.Contains(i.Path))) _list.SelectedItems!.Add(item);
        if (select is not null && _list.SelectedItem is { } first) _list.ScrollIntoView(first);

        _empty.Text = L.T("history.empty", folder);
        _empty.IsVisible = items.Count == 0;
        _status.Text = L.T("history.dropHint");
        _status.Tip(L.T("history.count", items.Count) + "  ·  " + folder);
        Log.Info($"Storico: {items.Count} file in {timer.ElapsedMilliseconds} ms");
    }

    /// <summary>Mentre la finestra è aperta, ogni cambiamento nella cartella fa ricaricare l'elenco (con un piccolo ritardo).</summary>
    private void Watch(string folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!Directory.Exists(folder)) return;
        try
        {
            _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            void Changed(object sender, FileSystemEventArgs e)
            {
                if (!ImageWriter.IsImageFile(e.FullPath)) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closed) return;
                    _reloadTimer.Stop();
                    _reloadTimer.Start();
                });
            }
            _watcher.Created += Changed;
            _watcher.Changed += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Changed;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Error("Controllo della cartella catture non attivato: " + folder, ex);
        }
    }

    // ---- azioni -------------------------------------------------------------------------------

    private List<string> SelectedPaths() => _list.SelectedItems?.OfType<HistoryItem>().Select(i => i.Path).ToList() ?? [];

    /// <summary>Apre nell'editor le catture scelte; lo storico si toglie di mezzo.</summary>
    internal void OpenSelected()
    {
        string[] paths = [.. SelectedPaths()];
        if (paths.Length == 0) return;
        foreach (string path in paths) _app.Execute(AppCommand.OpenFile, path);
        Close();
    }

    internal async void CopySelected()
    {
        if (SelectedPaths().FirstOrDefault() is not { } path) return;
        try
        {
            using var image = await Task.Run(() => ImageWriter.Load(path));
            await Destinations.CopyImageAsync(image);
        }
        catch (Exception ex)
        {
            Log.Error("Copia dallo storico fallita: " + path, ex);
            await Dialogs.MessageAsync(this, ex.Message);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        var paths = SelectedPaths();
        if (paths.Count == 0) return;
        string question = paths.Count == 1 ? L.T("history.deleteConfirm", Path.GetFileName(paths[0])) : L.T("history.deleteConfirmMany", paths.Count);
        if (!await Dialogs.ConfirmAsync(this, question)) return;
        try
        {
            if (!await Trash.SendAsync(paths)) await Dialogs.MessageAsync(this, L.T("dest.failed"));
        }
        catch (FileNotFoundException ex)
        {
            await Dialogs.MessageAsync(this, ex.Message);
        }
        Reload();
    }

    /// <summary>Trascina i file selezionati verso altre applicazioni.</summary>
    private async void OnListMoved(object? sender, PointerEventArgs e)
    {
        if (_press is not var (start, args) || _draggingOut) return;
        var now = e.GetPosition(_list);
        if (Math.Abs(now.X - start.X) < 6 && Math.Abs(now.Y - start.Y) < 6) return;
        _press = null;
        _draggingOut = true;
        try
        {
            var data = new DataTransfer();
            foreach (string path in SelectedPaths())
            {
                if (await StorageProvider.TryGetFileFromPathAsync(path) is { } file) data.Add(DataTransferItem.CreateFile(file));
            }
            if (data.Items.Count > 0) await DragDrop.DoDragDropAsync(args, data, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            Log.Error("Trascinamento dallo storico fallito", ex);
        }
        finally
        {
            _draggingOut = false;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_draggingOut || _importing) return;
        string[] files = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(ImageWriter.IsImageFile)];
        await ImportAsync(files, null);
    }

    private async Task PasteAsync()
    {
        if (_importing) return;
        string[] types = await Pasteboard.TypesAsync();
        string[] files = await Pasteboard.GetFilesAsync(types);
        await ImportAsync(files, files.Length == 0 ? await Pasteboard.GetImageAsync(types) : null);
    }

    private static class Pasteboard
    {
        public static Task<string[]> TypesAsync() => Output.Clipboard.TypesAsync();
        public static Task<string[]> GetFilesAsync(string[] types) => Output.Clipboard.GetFilesAsync(types);
        public static Task<Bitmap?> GetImageAsync(string[] types) => Output.Clipboard.GetImageAsync(types);
    }

    /// <summary>Copia i file nella cartella catture, oppure salva l'immagine come una cattura (nome e formato delle impostazioni).</summary>
    private async Task ImportAsync(string[] files, Bitmap? image)
    {
        if (files.Length == 0 && image is null) return;
        _importing = true;
        var imported = new List<string>();
        string? error = null;
        try
        {
            string folder = _app.Settings.EffectiveOutputFolder;
            foreach (string file in files) imported.Add(await Task.Run(() => Destinations.ImportFile(file, folder)));
            if (image is not null)
            {
                using var capture = new CaptureResult(image, "", "", DateTime.Now);
                image = null;
                if (await Destinations.SaveToFolderAsync(capture, _app, owner: this) is { } path) imported.Add(path);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Importazione nello storico fallita", ex);
            error = ex.Message;
        }
        finally
        {
            image?.Dispose();
            _importing = false;
        }
        if (_closed) return;
        if (imported.Count > 0) Reload(imported);
        if (error is not null) await Dialogs.MessageAsync(this, error);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Escape, _): Close(); break;
            case (Key.F5, _): Reload(); break;
            case (Key.Enter, KeyModifiers.None): OpenSelected(); break;
            case (Key.Delete, KeyModifiers.None): _ = DeleteSelectedAsync(); break;
            case (Key.C, KeyModifiers.Control): CopySelected(); break;
            case (Key.V, KeyModifiers.Control): _ = PasteAsync(); break;
            case (Key.A, KeyModifiers.Control): _list.SelectAll(); break;
            default: e.Handled = false; break;
        }
    }
}

/// <summary>Riga dello storico: miniatura, nome e «data · dimensione»; sulla riga scelta la barretta d'accento, Copia e Modifica.</summary>
internal sealed class HistoryRow : Border
{
    private static readonly Size Tile = new(80, 52);

    private readonly HistoryWindow _owner;
    private readonly Painted _thumb;
    private readonly Border _bar;
    private readonly StackPanel _actions;

    public HistoryItem Item { get; }
    /// <summary>La dimensione in pixel della miniatura già chiesta.</summary>
    public Size Requested { get; set; }

    public HistoryRow(HistoryWindow owner, HistoryItem item)
    {
        (_owner, Item) = (owner, item);
        var p = AppTheme.Current;
        CornerRadius = new CornerRadius(AppTheme.ControlRadius);
        _bar = new Border { Width = 3, Height = 20, CornerRadius = new CornerRadius(1.5), Background = AppTheme.Brush(p.Accent), HorizontalAlignment = HorizontalAlignment.Left };
        _thumb = new Painted(Tile.Width, Tile.Height, PaintThumb) { Margin = new Thickness(12, 0) };
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 8, 0) };
        _actions.Children.Add(Action("history.copy", Symbols.Copy, owner.CopySelected));
        _actions.Children.Add(Action("history.open", Symbols.Edit, owner.OpenSelected));
        var name = new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { Text = item.Detail, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = AppTheme.Brush(p.Muted), Margin = new Thickness(0, 3, 0, 0) };
        Child = new Panel
        {
            Children =
            {
                _bar,
                new DockPanel
                {
                    Children =
                    {
                        _thumb.Docked(Dock.Left), _actions.Docked(Dock.Right),
                        new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } },
                    },
                },
            },
        };
        this.Tip(item.Name + "\n" + item.Detail);
        PointerEntered += (_, _) => Refresh();
        PointerExited += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            owner.Attach(this);
            Refresh();
        };
        DetachedFromVisualTree += (_, _) => owner.Detach(this);
    }

    private static UiButton Action(string key, string symbol, Action action) =>
        new UiButton(Painted.Symbol(symbol, 18, AppTheme.Current.Text), null, action, back: AppTheme.Current.Surface) { Width = 32, Padding = default }.Tip(L.T(key));

    private void PaintThumb(Graphics g, Size size)
    {
        float radius = AppTheme.ControlRadius * size.Width / Tile.Width;
        if (_owner.Thumbnail(this, size, radius) is { } ready) g.DrawImage(ready, 0, 0);
        else HistoryWindow.PaintTile(g, size, radius, null);
    }

    public void Refresh()
    {
        var p = AppTheme.Current;
        bool selected = _owner.IsSelected(Item);
        _bar.IsVisible = selected;
        _actions.IsVisible = _owner.ShowsActions(Item);
        Background = AppTheme.Brush(selected ? p.SelectedOn(p.Surface) : IsPointerOver ? p.Hover : Color.Transparent);
        _thumb.Invalidate();
    }
}
