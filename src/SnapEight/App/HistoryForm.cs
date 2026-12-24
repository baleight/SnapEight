using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Microsoft.VisualBasic.FileIO;
using SnapEight.Capture;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.App;

/// <summary>Storico delle catture: le immagini della cartella catture, dalla più recente, con le miniature.</summary>
internal sealed class HistoryForm : Form
{
    private const int MaxFiles = 500;

    private readonly AppController _app;
    private readonly PanelHeader _top;
    private readonly BufferedList _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        HeaderStyle = ColumnHeaderStyle.None,
        FullRowSelect = true,
        OwnerDraw = true,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        ShowItemToolTips = true,
    };
    private readonly ImageList _thumbs = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    private readonly StatusStrip _status = new() { SizingGrip = false, ShowItemToolTips = true, Tag = ThemedRenderer.OnSurface };
    private readonly ToolStripStatusLabel _statusText = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _reloadTimer = new() { Interval = 500 };

    /// <summary>Miniature già pronte: percorso → (data di modifica, immagine). L'ImageList serve solo a dare l'altezza alle righe:
    /// le miniature hanno i bordi sfumati e si disegnano da qui, perché l'ImageList ne rovina la trasparenza.</summary>
    private readonly Dictionary<string, (DateTime Stamp, Bitmap Image)> _thumbIndex = new(StringComparer.OrdinalIgnoreCase);
    private Bitmap? _placeholder;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _loading;
    private string _folder = "";

    // Animazione di comparsa: sale di poco dal basso mentre sfuma, un passo per ogni fotogramma dello schermo
    private readonly Stopwatch _slideClock = new();
    private const int SlideMs = 260, FadeMs = 160, SlideDistance = 96;
    /// <summary>Si completa a fine animazione: le miniature aspettano, per non rubarle tempo.</summary>
    private readonly TaskCompletionSource _slideDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _slideFrames;
    private int _slideFrom, _slideTo;
    /// <summary>Vero mentre è aperta una finestra di dialogo: il pannello non si chiude perdendo il fuoco.</summary>
    private bool _busy;
    /// <summary>Pagina delle impostazioni dentro il pannello (al posto della lista).</summary>
    private readonly Panel _settingsHost = new() { Dock = DockStyle.Fill, Visible = false };
    private SettingsPanel? _settingsPanel;

    // Importazione con trascinamento: il clic in un'altra finestra toglie il fuoco al pannello prima che il trascinamento inizi
    private readonly System.Windows.Forms.Timer _closeTimer = new() { Interval = 100 };
    /// <summary>Vero mentre il pannello trascina i suoi file verso l'esterno: un rilascio su sé stesso non li duplica.</summary>
    private bool _draggingOut;
    /// <summary>Vero mentre un trascinamento accettabile è sopra il pannello.</summary>
    private bool _dragInside;
    private bool _importing;

    // Riga sotto il mouse e azione della riga selezionata sotto il mouse (0 nessuna, 1 copia, 2 modifica)
    private int _hotRow = -1, _hotAction;
    /// <summary>Il riquadro della miniatura dentro la sua cella dell'ImageList (che è alta quasi quanto la riga).</summary>
    private Size _tile;

    /// <summary>ListView senza sfarfallio quando le righe si ridisegnano al passaggio del mouse.</summary>
    private sealed class BufferedList : ListView
    {
        public BufferedList() => DoubleBuffered = true;
    }

    /// <summary>Il file da selezionare alla prima lettura della cartella (la cattura appena fatta).</summary>
    private string? _select;

    /// <param name="select">Un file della cartella da mostrare selezionato, per esempio la cattura appena salvata.</param>
    public HistoryForm(AppController app, string? select = null)
    {
        _app = app;
        _select = select;
        int dpi = DeviceDpi;

        Text = L.T("history.title");
        Icon = app.Tray.AppIcon;
        Theme.StyleWindow(this, rounded: true);
        _list.BackColor = _empty.BackColor = Theme.Current.Surface;
        _list.ForeColor = Theme.Current.Text;
        _empty.ForeColor = Theme.Current.Muted;
        _list.HandleCreated += (_, _) => Native.Dwm.SetScrollBarTheme(_list.Handle, Theme.Current.Dark);
        Font = SystemFonts.MessageBoxFont;
        KeyPreview = true;
        _top = new PanelHeader(L.T("history.heading"), Font, dpi);
        // Pannello senza bordo ancorato all'angolo in basso a destra, vicino all'orologio
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int margin = 12 * dpi / 96;
        var size = new Size(Math.Min(380 * dpi / 96, area.Width), Math.Min(640 * dpi / 96, area.Height - margin));
        _slideTo = area.Bottom - size.Height - margin;
        _slideFrom = _slideTo + SlideDistance * dpi / 96;
        Bounds = new Rectangle(area.Right - size.Width - margin, _slideFrom, size.Width, size.Height);

        // La cella dell'ImageList decide l'altezza della riga (72 px); la miniatura è un riquadro di 80 × 52 al centro.
        // L'ImageList accetta al massimo 256 px per lato
        _tile = new Size(Math.Min(80 * dpi / 96, 256), Math.Min(52 * dpi / 96, 236));
        _thumbs.ImageSize = new Size(_tile.Width, Math.Min(70 * dpi / 96, 256));
        // Con l'handle già creato ogni Add copia la bitmap nella lista nativa: la nostra si può liberare subito
        _ = _thumbs.Handle;
        _list.SmallImageList = _thumbs;
        _list.Columns.Add("", 100);
        _list.DrawItem += DrawRow;
        _list.SizeChanged += (_, _) => FitColumn();
        _list.ItemActivate += (_, _) => OpenSelected();
        _list.ItemDrag += (_, _) => DragSelected();
        _list.MouseMove += (_, e) => TrackMouse(e);
        _list.MouseLeave += (_, _) => SetHot(-1, 0);
        _list.MouseClick += (_, e) => ClickAction(e);
        _list.Controls.Add(_empty);
        foreach (Control target in (Control[])[_list, _empty])
        {
            target.AllowDrop = true;
            target.DragEnter += OnDragOver;
            target.DragOver += OnDragOver;
            target.DragLeave += (_, _) => _dragInside = false;
            target.DragDrop += OnDragDrop;
        }
        _closeTimer.Tick += (_, _) => CloseAfterMouseUp();

        BuildToolBar();
        BuildMenu();
        _status.AutoSize = false;
        _status.Height = 40 * dpi / 96;
        _status.Padding = new Padding(12 * dpi / 96, 0, 12 * dpi / 96, 0);
        _status.Items.Add(_statusText);

        Controls.Add(_settingsHost);
        Controls.Add(_list);
        Controls.Add(_top);
        Controls.Add(_status);

        _reloadTimer.Tick += (_, _) => Reload();
        Activated += (_, _) =>
        {
            // Al ritorno dalle impostazioni la cartella può essere cambiata
            if (!string.Equals(_folder, _app.Settings.EffectiveOutputFolder, StringComparison.OrdinalIgnoreCase)) Reload();
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Reload(_select is null ? null : [_select]);
        _select = null;
    }

    /// <summary>Con il pannello già aperto: ricarica la cartella e seleziona il file indicato.</summary>
    public void ShowFile(string path)
    {
        if (IsHandleCreated) Reload([path]);
        else _select = path;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Il contenuto si disegna tutto prima di partire, mentre la finestra è ancora invisibile
        Native.User32.SetWindowAlpha(Handle, 0);
        Refresh();
        _ = Task.Run(SlideLoop);
    }

    /// <summary>Sempre a strati: attivare e togliere lo stile (come fa <c>Opacity</c>) ridisegna la finestra e si vede.</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.User32.WS_EX_LAYERED;
            return cp;
        }
    }

    /// <summary>Aspetta i fotogrammi fuori dal thread dell'interfaccia e chiede un passo per ognuno.</summary>
    private void SlideLoop()
    {
        try
        {
            while (!_slideDone.Task.IsCompleted)
            {
                Native.Dwm.WaitFrame();
                Invoke(SlideStep);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // La finestra si è chiusa durante l'animazione
        }
    }

    private void SlideStep()
    {
        if (IsDisposed || _slideDone.Task.IsCompleted) return;
        // L'orologio parte dal primo passo: un avvio lento non fa saltare l'inizio
        if (!_slideClock.IsRunning) _slideClock.Start();
        double ms = _slideClock.Elapsed.TotalMilliseconds;
        double ease = 1 - Math.Pow(1 - Math.Min(1.0, ms / SlideMs), 3);
        Top = _slideFrom + (int)Math.Round((_slideTo - _slideFrom) * ease);
        Native.User32.SetWindowAlpha(Handle, (byte)Math.Round(255 * Math.Min(1.0, ms / FadeMs)));
        _slideFrames++;
        if (ms < SlideMs) return;
        _slideDone.TrySetResult();
        Log.Info($"Storico: comparsa in {ms:0} ms, {_slideFrames} fotogrammi");
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Con le impostazioni aperte il pannello resta: si esce con Salva o Annulla
        if (_busy || _importing || _settingsPanel is not null || IsDisposed || !Visible) return;
        // Un clic in un'altra finestra può essere l'inizio di un trascinamento verso il pannello: si decide al rilascio
        if ((MouseButtons & MouseButtons.Left) != 0) _closeTimer.Start();
        else Close();
    }

    private void CloseAfterMouseUp()
    {
        // Tasto ancora premuto, o rilascio sopra il pannello non ancora consegnato: si aspetta
        if ((MouseButtons & MouseButtons.Left) != 0 || _dragInside) return;
        _closeTimer.Stop();
        if (!IsDisposed && Visible && !ContainsFocus && !_busy && !_importing && _settingsPanel is null) Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_settingsPanel is not null) CloseSettingsPage(save: false);
    }

    // ---- impostazioni dentro il pannello ------------------------------------------------------

    /// <summary>Sostituisce lista e barra con le schede delle impostazioni e i tasti Salva e Annulla.</summary>
    private void ShowSettingsPage()
    {
        if (_settingsPanel is not null || !_app.BeginSettingsEdit()) return;
        _settingsPanel = new SettingsPanel(_app.Settings, compact: true, installUpdate: u => _app.InstallUpdateAsync(u));

        // Stessa intestazione dello storico: titolo a sinistra, Annulla, Salva e la X (che annulla) a destra
        var header = new PanelHeader(L.T("settings.title"), Font, DeviceDpi);
        header.AddIcon("history.close", Icons.Symbol(Symbols.Close, header.ImageScalingSize.Width, Theme.Current.Danger), () => CloseSettingsPage(save: false), "Esc");
        header.AddText("settings.save", () => CloseSettingsPage(save: true), ThemedRenderer.Primary, "Ctrl+S");
        header.AddText("dialog.cancel", () => CloseSettingsPage(save: false), shortcut: "Esc");

        _settingsHost.Controls.Add(_settingsPanel);
        _settingsHost.Controls.Add(header);
        _top.Visible = _list.Visible = _status.Visible = false;
        _settingsHost.Visible = true;
    }

    private void CloseSettingsPage(bool save)
    {
        var panel = _settingsPanel;
        if (panel is null) return;
        _settingsPanel = null;
        string language = L.Language;
        var palette = Theme.Current;
        _app.EndSettingsEdit(save ? panel : null);

        _settingsHost.Visible = false;
        foreach (Control c in _settingsHost.Controls.Cast<Control>().ToList()) c.Dispose();
        _settingsHost.Controls.Clear();
        _top.Visible = _list.Visible = _status.Visible = true;
        // Se è cambiata la lingua o il tema, testi e colori del pannello sono vecchi: si riapre da capo
        if (!IsDisposed && !Disposing && (language != L.Language || palette != Theme.Current)) Close();
        else Activate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var border = new Pen(Theme.Current.Border);
        e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    private void FitColumn() => _list.Columns[0].Width = Math.Max(50, _list.ClientSize.Width);

    private int U(int value) => value * DeviceDpi / 96;

    /// <summary>Copia e Modifica compaiono sulla riga selezionata, quando è una sola.</summary>
    private bool ShowsActions(ListViewItem item) => item.Selected && _list.SelectedItems.Count == 1;

    /// <summary>I due pulsanti di 32 px a destra della riga.</summary>
    private (Rectangle Copy, Rectangle Edit) ActionRects(Rectangle row)
    {
        int side = U(32), y = row.Y + (row.Height - side) / 2, edit = row.Right - U(16) - side;
        return (new Rectangle(edit - side, y, side, side), new Rectangle(edit, y, side, side));
    }

    /// <summary>Riga della lista: miniatura a sinistra, nome e «data · dimensione», e sulla riga scelta la barretta d'accento e le azioni.</summary>
    private void DrawRow(object? sender, DrawListViewItemEventArgs e)
    {
        var g = e.Graphics;
        var r = e.Bounds;
        var p = Theme.Current;
        float unit = DeviceDpi / 96f;
        using (var back = new SolidBrush(p.Surface)) g.FillRectangle(back, r);
        var row = new RectangleF(r.X + U(8), r.Y + 2, r.Width - U(16), r.Height - 4);
        if (e.Item.Selected)
        {
            Theme.FillRound(g, p.SelectedOn(p.Surface), row, Theme.ControlRadius * unit);
            Theme.AccentBar(g, row, unit, 20f);
        }
        else if (e.Item.Index == _hotRow) Theme.FillRound(g, p.Hover, row, Theme.ControlRadius * unit);

        int x = (int)row.X + U(12);
        var thumb = e.Item.Tag is string path && _thumbIndex.TryGetValue(path, out var ready) ? ready.Image : _placeholder;
        if (thumb is not null) g.DrawImageUnscaled(thumb, x, r.Y + (r.Height - thumb.Height) / 2);
        x += _thumbs.ImageSize.Width + U(12);
        int right = (int)row.Right - U(8);
        if (ShowsActions(e.Item))
        {
            var (copy, edit) = ActionRects(r);
            PaintAction(g, copy, Symbols.Copy, _hotAction == 1);
            PaintAction(g, edit, Symbols.Edit, _hotAction == 2);
            right = copy.Left - U(4);
        }
        var textArea = new Rectangle(x, r.Y, Math.Max(10, right - x), r.Height / 2 - 1);
        var detailArea = new Rectangle(x, r.Y + r.Height / 2 + 1, textArea.Width, r.Height / 2 - 1);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
        TextRenderer.DrawText(g, e.Item.Text, Font, textArea, p.Text, flags | TextFormatFlags.Bottom);
        string detail = e.Item.SubItems.Count > 1 ? e.Item.SubItems[1].Text : "";
        TextRenderer.DrawText(g, detail, Font, detailArea, p.Muted, flags | TextFormatFlags.Top);
    }

    private void PaintAction(Graphics g, Rectangle area, string symbol, bool hot)
    {
        var p = Theme.Current;
        if (hot) Theme.FillRound(g, p.Hover, area, Theme.ControlRadius * DeviceDpi / 96f);
        int icon = U(18);
        Icons.PaintSymbol(g, symbol, new RectangleF(area.X + (area.Width - icon) / 2f, area.Y + (area.Height - icon) / 2f, icon, icon), p.Text);
    }

    private void SetHot(int row, int action)
    {
        if (row == _hotRow && action == _hotAction) return;
        int old = _hotRow;
        _hotRow = row;
        _hotAction = action;
        foreach (int index in (int[])[old, row])
        {
            if (index >= 0 && index < _list.Items.Count) _list.Invalidate(_list.Items[index].Bounds);
        }
    }

    private void TrackMouse(MouseEventArgs e)
    {
        // Col tasto premuto non cambia nulla: il clic che seleziona una riga non deve anche far partire la sua azione
        if (e.Button != MouseButtons.None) return;
        var item = _list.GetItemAt(e.X, e.Y);
        int action = 0;
        if (item is not null && ShowsActions(item))
        {
            var (copy, edit) = ActionRects(item.Bounds);
            action = copy.Contains(e.Location) ? 1 : edit.Contains(e.Location) ? 2 : 0;
        }
        SetHot(item?.Index ?? -1, action);
    }

    private void ClickAction(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _hotAction == 0) return;
        var item = _list.GetItemAt(e.X, e.Y);
        if (item is null || !ShowsActions(item)) return;
        var (copy, edit) = ActionRects(item.Bounds);
        if (_hotAction == 1 && copy.Contains(e.Location)) CopySelected();
        else if (_hotAction == 2 && edit.Contains(e.Location)) OpenSelected();
    }

    // ---- costruzione ----------------------------------------------------------------------

    private void BuildToolBar()
    {
        int size = _top.ImageScalingSize.Width;
        var ink = Theme.Current.Text;
        // Gli elementi allineati a destra si dispongono da destra verso sinistra: il primo aggiunto è il più esterno.
        // "_" chiude il pannello (come Esc o perdendo il fuoco). Niente Aggiorna: si aggiorna da solo (F5 resta).
        _top.AddIcon("history.settings", Icons.Symbol(Symbols.Settings, size, ink), ShowSettingsPage);
        _top.AddIcon("history.close", Icons.Symbol(Symbols.Minimize, size, ink), Close, "Esc");
        _top.AddIcon("history.openFolder", Icons.Symbol(Symbols.FolderOpen, size, ink), () => _app.Execute(AppCommand.OpenFolder));
    }

    private void BuildMenu()
    {
        Add("history.open", OpenSelected, "Invio");
        Add("history.copy", CopySelected, "Ctrl+C");
        Add("history.showInFolder", () =>
        {
            if (SelectedPaths().FirstOrDefault() is { } path) Destinations.ShowInExplorer(path);
        });
        _menu.Items.Add(new ToolStripSeparator());
        Add("history.delete", DeleteSelected, L.T("key.delete"));
        _menu.Opening += (_, e) => e.Cancel = _list.SelectedItems.Count == 0;
        _list.ContextMenuStrip = _menu;

        void Add(string key, Action action, string shortcut = "")
        {
            var item = new ToolStripMenuItem(L.T(key)) { ShortcutKeyDisplayString = shortcut };
            item.Click += (_, _) => action();
            _menu.Items.Add(item);
        }
    }

    // ---- caricamento ----------------------------------------------------------------------

    /// <summary>Rilegge la cartella; le miniature mancanti o cambiate si preparano in background.</summary>
    /// <param name="select">File da selezionare al posto della selezione attuale (ad esempio quelli appena importati).</param>
    private void Reload(IEnumerable<string>? select = null)
    {
        _reloadTimer.Stop();
        var old = _loading;
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        old?.Dispose();
        _loading = new CancellationTokenSource();
        var token = _loading.Token;
        var timer = Stopwatch.StartNew();

        string folder = _app.Settings.EffectiveOutputFolder;
        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase))
        {
            _folder = folder;
            ClearThumbs();
            Watch(folder);
        }
        if (_thumbs.Images.Count == 0)
        {
            // Una cella vuota: dà solo l'altezza alle righe
            using var blank = new Bitmap(_thumbs.ImageSize.Width, _thumbs.ImageSize.Height);
            _thumbs.Images.Add(blank);
        }
        _placeholder ??= CreatePlaceholder(_thumbs.ImageSize, _tile, Theme.ControlRadius * DeviceDpi / 96f);

        List<FileInfo> files = [];
        try
        {
            if (Directory.Exists(folder))
            {
                files = new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => ImageWriter.IsImageFile(f.Name))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(MaxFiles)
                    .ToList();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Lettura della cartella catture fallita: " + folder, ex);
        }

        var selected = (select ?? SelectedPaths()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = new List<(string Path, DateTime Stamp, ListViewItem Item)>();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var file in files)
        {
            var item = new ListViewItem(file.Name)
            {
                Tag = file.FullName,
                ToolTipText = $"{file.Name}\n{file.LastWriteTime:g}\n{FormatSize(file.Length)}",
                Selected = selected.Contains(file.FullName),
            };
            item.SubItems.Add($"{file.LastWriteTime:g}  ·  {FormatSize(file.Length)}");
            item.ImageIndex = 0;
            if (!_thumbIndex.TryGetValue(file.FullName, out var thumb) || thumb.Stamp != file.LastWriteTimeUtc)
            {
                missing.Add((file.FullName, file.LastWriteTimeUtc, item));
            }
            _list.Items.Add(item);
        }
        _list.EndUpdate();

        _empty.Text = L.T("history.empty", folder);
        _empty.Visible = files.Count == 0;
        _statusText.Text = L.T("history.dropHint");
        _statusText.ToolTipText = L.T("history.count", files.Count) + "  ·  " + folder;
        _hotRow = -1;
        _hotAction = 0;
        Log.Info($"Storico: {files.Count} file in {timer.ElapsedMilliseconds} ms, {missing.Count} miniature da preparare");

        if (missing.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                await _slideDone.Task.WaitAsync(token);
                LoadThumbs(missing, token);
            }, token);
        }
    }

    private void LoadThumbs(List<(string Path, DateTime Stamp, ListViewItem Item)> work, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var size = _thumbs.ImageSize;
        var tile = _tile;
        float radius = Theme.ControlRadius * DeviceDpi / 96f;
        foreach (var (path, stamp, item) in work)
        {
            if (token.IsCancellationRequested) return;
            Bitmap? thumb = null;
            try
            {
                thumb = CreateThumbnail(path, size, tile, radius);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                // Spesso è un file ancora in scrittura: il FileSystemWatcher farà ricaricare
                Log.Warn($"Miniatura non creata per {path}: {ex.Message}");
            }
            if (thumb is null) continue;

            try
            {
                BeginInvoke(() =>
                {
                    if (token.IsCancellationRequested || IsDisposed)
                    {
                        thumb.Dispose();
                        return;
                    }
                    if (_thumbIndex.TryGetValue(path, out var old)) old.Image.Dispose();
                    _thumbIndex[path] = (stamp, thumb);
                    if (item.ListView is not null) _list.Invalidate(item.Bounds);
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // La finestra si è chiusa nel frattempo
                thumb.Dispose();
                return;
            }
        }
        Log.Info($"Storico: {work.Count} miniature in {timer.ElapsedMilliseconds} ms");
    }

    private void ClearThumbs()
    {
        foreach (var (_, image) in _thumbIndex.Values) image.Dispose();
        _thumbIndex.Clear();
    }

    /// <summary>Il riquadro arrotondato della miniatura al centro della cella, col suo fondo e il bordo sottile.</summary>
    private static Bitmap CreateTile(Size box, Size tile, float radius, Action<Graphics, Rectangle>? content)
    {
        var frame = new Rectangle((box.Width - tile.Width) / 2, (box.Height - tile.Height) / 2, tile.Width, tile.Height);
        var p = Theme.Current;
        var result = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Theme.RoundRect(new RectangleF(frame.X + 0.5f, frame.Y + 0.5f, frame.Width - 1f, frame.Height - 1f), radius);
        using (var back = new SolidBrush(p.Field)) g.FillPath(back, shape);
        if (content is not null)
        {
            var state = g.Save();
            g.SetClip(shape);
            content(g, frame);
            g.Restore(state);
        }
        using var pen = new Pen(Theme.Blend(p.Border, p.Text, 0.12f));
        g.DrawPath(pen, shape);
        return result;
    }

    /// <summary>Miniatura che riempie il riquadro (le immagini alte mostrano la parte in alto), senza ingrandire quelle piccole
    /// e senza tenere bloccato il file.</summary>
    private static Bitmap CreateThumbnail(string path, Size box, Size tile, float radius)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var source = Image.FromStream(stream, false, false);
        return CreateTile(box, tile, radius, (g, frame) =>
        {
            double scale = Math.Min(1.0, Math.Max((double)frame.Width / source.Width, (double)frame.Height / source.Height));
            int w = Math.Max(1, (int)Math.Round(source.Width * scale));
            int h = Math.Max(1, (int)Math.Round(source.Height * scale));
            // Centrata in orizzontale; in verticale centrata se ci sta, altrimenti dall'alto
            int top = h <= frame.Height ? frame.Y + (frame.Height - h) / 2 : frame.Y;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(frame.X + (frame.Width - w) / 2, top, w, h));
        });
    }

    private static Bitmap CreatePlaceholder(Size box, Size tile, float radius) => CreateTile(box, tile, radius, null);

    /// <summary>Mentre la finestra è aperta, ogni cambiamento nella cartella fa ricaricare l'elenco (con un piccolo ritardo).</summary>
    private void Watch(string folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!Directory.Exists(folder)) return;
        try
        {
            _watcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                SynchronizingObject = this,
            };
            FileSystemEventHandler changed = (_, e) =>
            {
                if (!ImageWriter.IsImageFile(e.FullPath)) return;
                _reloadTimer.Stop();
                _reloadTimer.Start();
            };
            _watcher.Created += changed;
            _watcher.Changed += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (s, e) => changed(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Error("Controllo della cartella catture non attivato: " + folder, ex);
        }
    }

    // ---- azioni ---------------------------------------------------------------------------

    private IEnumerable<string> SelectedPaths() =>
        _list.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!);

    private void OpenSelected()
    {
        foreach (string path in SelectedPaths().ToList()) _app.Execute(AppCommand.OpenFile, path);
    }

    private void CopySelected()
    {
        if (SelectedPaths().FirstOrDefault() is not { } path) return;
        try
        {
            using var image = ImageWriter.Load(path);
            ImageWriter.CopyToClipboard(image);
            Log.Info("Copiato dallo storico: " + path);
        }
        catch (Exception ex)
        {
            Log.Error("Copia dallo storico fallita: " + path, ex);
            Dialog(() => MessageBox.Show(this, ex.Message, "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error));
        }
    }

    private void DeleteSelected()
    {
        var paths = SelectedPaths().ToList();
        if (paths.Count == 0) return;
        string question = paths.Count == 1 ? L.T("history.deleteConfirm", Path.GetFileName(paths[0])) : L.T("history.deleteConfirmMany", paths.Count);
        if (Dialog(() => MessageBox.Show(this, question, "SnapEight", MessageBoxButtons.YesNo, MessageBoxIcon.Question)) != DialogResult.Yes) return;
        foreach (string path in paths)
        {
            try
            {
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                Log.Info("Spostato nel Cestino: " + path);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Eliminazione fallita: " + path, ex);
                Dialog(() => MessageBox.Show(this, ex.Message, "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error));
            }
        }
        Reload();
    }

    /// <summary>Trascina i file selezionati verso altre applicazioni (Esplora file, Outlook, Teams, Word…).</summary>
    private void DragSelected()
    {
        string[] paths = SelectedPaths().ToArray();
        if (paths.Length == 0) return;
        _draggingOut = true;
        try { _list.DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy); }
        finally { _draggingOut = false; }
    }

    // ---- importazione: trascina un'immagine sul pannello o incollala con Ctrl+V ----------------

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        bool accept = !_draggingOut && !_importing && _settingsPanel is null && ImageWriter.HasImage(e.Data);
        e.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
        _dragInside = accept;
    }

    private async void OnDragDrop(object? sender, DragEventArgs e)
    {
        _dragInside = false;
        if (_draggingOut || _importing || _settingsPanel is not null) return;
        // I dati del trascinamento vanno letti subito, prima di qualunque attesa
        string[] files = ImageWriter.ImageFiles(e.Data);
        var image = files.Length == 0 ? ImageWriter.ImageFromData(e.Data) : null;
        Activate();
        await ImportAsync(files, image);
    }

    private async void PasteImages()
    {
        if (_importing) return;
        string[] files = ImageWriter.ImageFiles(Clipboard.GetDataObject());
        var image = files.Length == 0 ? ImageWriter.FromClipboard() : null;
        await ImportAsync(files, image);
    }

    /// <summary>Copia i file nella cartella catture, oppure salva l'immagine come una cattura (nome e formato delle impostazioni).</summary>
    private async Task ImportAsync(string[] files, Bitmap? image)
    {
        if (files.Length == 0 && image is null) return;
        _importing = true;
        var imported = new List<string>();
        try
        {
            string folder = _app.Settings.EffectiveOutputFolder;
            foreach (string file in files)
            {
                try
                {
                    imported.Add(await Task.Run(() => Destinations.ImportFile(file, folder)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Log.Error("Importazione nello storico fallita: " + file, ex);
                    Dialog(() => MessageBox.Show(this, ex.Message, "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error));
                }
            }
            if (image is not null)
            {
                using var capture = new CaptureResult(image, "", "", DateTime.Now);
                image = null;
                if (await Destinations.SaveToFolderAsync(capture, _app) is { } path) imported.Add(path);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Importazione nello storico fallita", ex);
            Dialog(() => MessageBox.Show(this, ex.Message, "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error));
        }
        finally
        {
            image?.Dispose();
            _importing = false;
        }
        if (IsDisposed || imported.Count == 0) return;
        Reload(imported);
        _list.Focus();
    }

    private DialogResult Dialog(Func<DialogResult> show)
    {
        _busy = true;
        try { return show(); }
        finally { _busy = false; }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Nelle impostazioni Canc e Invio servono ai campi: qui vale solo Esc
        if (_settingsPanel is not null)
        {
            if (keyData == Keys.Escape) { CloseSettingsPage(save: false); return true; }
            if (keyData == (Keys.Control | Keys.S)) { CloseSettingsPage(save: true); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.F5: Reload(); return true;
            case Keys.Enter: OpenSelected(); return true;
            case Keys.Delete: DeleteSelected(); return true;
            case Keys.Control | Keys.C: CopySelected(); return true;
            case Keys.Control | Keys.V: PasteImages(); return true;
            case Keys.Control | Keys.A:
                _list.BeginUpdate();
                foreach (ListViewItem item in _list.Items) item.Selected = true;
                _list.EndUpdate();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var loading = _loading;
            _loading = null;
            try { loading?.Cancel(); } catch (ObjectDisposedException) { }
            loading?.Dispose();
            _watcher?.Dispose();
            _reloadTimer.Dispose();
            _closeTimer.Dispose();
            _menu.Dispose();
            _thumbs.Dispose();
            ClearThumbs();
            _placeholder?.Dispose();
        }
        base.Dispose(disposing);
    }
}
