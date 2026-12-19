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

    // Glifi del font di icone di Windows
    private const string GlyphFolder = "", GlyphRefresh = "", GlyphSettings = "",
        GlyphClose = "";

    private readonly AppController _app;
    private readonly PanelHeader _top;
    private ToolStripButton? _ocrButton;
    private bool _ocrRunning;
    private readonly ListView _list = new()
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
    private readonly StatusStrip _status = new() { SizingGrip = false };
    private readonly ToolStripStatusLabel _statusText = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _reloadTimer = new() { Interval = 500 };

    /// <summary>Miniature già pronte: percorso → (data di modifica, indice nell'ImageList).</summary>
    private readonly Dictionary<string, (DateTime Stamp, int Index)> _thumbIndex = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _loading;
    private string _folder = "";

    // Animazione di comparsa dal basso verso l'alto
    private readonly System.Windows.Forms.Timer _slideTimer = new() { Interval = 15 };
    private readonly Stopwatch _slideClock = new();
    private const int SlideMs = 180;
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
        _list.BackColor = _empty.BackColor = Theme.Current.Background;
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
        var size = new Size(Math.Min(380 * dpi / 96, area.Width), Math.Min(560 * dpi / 96, area.Height - margin));
        _slideTo = area.Bottom - size.Height - margin;
        _slideFrom = area.Bottom;
        Bounds = new Rectangle(area.Right - size.Width - margin, _slideTo, size.Width, size.Height);

        // L'ImageList accetta al massimo 256 px per lato
        _thumbs.ImageSize = new Size(Math.Min(96 * dpi / 96, 256), Math.Min(72 * dpi / 96, 256));
        // Con l'handle già creato ogni Add copia la bitmap nella lista nativa: la nostra si può liberare subito
        _ = _thumbs.Handle;
        _list.SmallImageList = _thumbs;
        _list.Columns.Add("", 100);
        _list.DrawItem += DrawRow;
        _list.SizeChanged += (_, _) => FitColumn();
        _list.ItemActivate += (_, _) => OpenSelected();
        _list.ItemDrag += (_, _) => DragSelected();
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
        _status.Items.Add(_statusText);

        Controls.Add(_settingsHost);
        Controls.Add(_list);
        Controls.Add(_top);
        Controls.Add(_status);

        _reloadTimer.Tick += (_, _) => Reload();
        _slideTimer.Tick += (_, _) => SlideStep();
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
        // Parte appena sotto il bordo dello schermo e sale fino all'angolo
        Opacity = 0;
        Top = _slideFrom;
        _slideClock.Restart();
        _slideTimer.Start();
    }

    private void SlideStep()
    {
        double t = Math.Min(1.0, _slideClock.ElapsedMilliseconds / (double)SlideMs);
        double ease = 1 - Math.Pow(1 - t, 3);
        Top = _slideFrom + (int)Math.Round((_slideTo - _slideFrom) * ease);
        Opacity = ease;
        if (t >= 1.0) _slideTimer.Stop();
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
        header.AddIcon("history.close", Icons.Glyph(GlyphClose, header.ImageScalingSize.Width, Theme.Current.Text), () => CloseSettingsPage(save: false), "Esc");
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

    /// <summary>Riga della lista: miniatura a sinistra, nome e «data · dimensione» a destra.</summary>
    private void DrawRow(object? sender, DrawListViewItemEventArgs e)
    {
        var g = e.Graphics;
        var r = e.Bounds;
        bool selected = e.Item.Selected;
        var p = Theme.Current;
        using (var back = new SolidBrush(p.Background)) g.FillRectangle(back, r);
        int pad = 6 * DeviceDpi / 96;
        if (selected)
        {
            // Riga scelta: fondo d'accento attenuato e barretta piena a sinistra
            float radius = 6f * DeviceDpi / 96;
            Theme.FillRound(g, p.Selected, new RectangleF(r.X + 3, r.Y + 1, r.Width - 6, r.Height - 2), radius);
            Theme.FillRound(g, p.Accent, new RectangleF(r.X + 3, r.Y + r.Height / 4f, 3f * DeviceDpi / 96, r.Height / 2f), 1.5f * DeviceDpi / 96);
        }
        r.X += pad;
        r.Width -= pad;
        if (e.Item.ImageIndex >= 0) _thumbs.Draw(g, r.X + pad, r.Y + (r.Height - _thumbs.ImageSize.Height) / 2, e.Item.ImageIndex);
        int x = r.X + pad * 2 + _thumbs.ImageSize.Width;
        var textArea = new Rectangle(x, r.Y, Math.Max(10, r.Right - x - pad), r.Height / 2);
        var detailArea = new Rectangle(x, r.Y + r.Height / 2, textArea.Width, r.Height / 2);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
        TextRenderer.DrawText(g, e.Item.Text, Font, textArea, p.Text, flags | TextFormatFlags.Bottom);
        string detail = e.Item.SubItems.Count > 1 ? e.Item.SubItems[1].Text : "";
        TextRenderer.DrawText(g, detail, Font, detailArea, p.Muted, flags | TextFormatFlags.Top);
    }

    // ---- costruzione ----------------------------------------------------------------------

    private void BuildToolBar()
    {
        int size = _top.ImageScalingSize.Width;
        var ink = Theme.Current.Text;
        // Gli elementi allineati a destra si dispongono da destra verso sinistra: il primo aggiunto è il più esterno
        _top.AddIcon("history.close", Icons.Glyph(GlyphClose, size, ink), Close, "Esc");
        _top.AddIcon("history.settings", Icons.Glyph(GlyphSettings, size, ink), ShowSettingsPage);
        _top.AddIcon("history.refresh", Icons.Glyph(GlyphRefresh, size, ink), () => Reload(), "F5");
        _top.AddIcon("history.openFolder", Icons.Glyph(GlyphFolder, size, ink), () => _app.Execute(AppCommand.OpenFolder));
        // L'OCR è una delle funzioni principali: pulsante con testo e bordo d'accento, sempre attivo
        _ocrButton = _top.AddText("history.ocr", () => _ = ExtractTextAsync(), ThemedRenderer.Outlined, "Ctrl+T", Icons.Ocr(size, Theme.Current.Accent));
    }

    /// <summary>
    /// Riconosce il testo della cattura selezionata (senza selezione: la più recente) e lo copia negli appunti,
    /// come la destinazione "Copia il testo".
    /// </summary>
    private async Task ExtractTextAsync()
    {
        string? path = SelectedPaths().FirstOrDefault() ?? (_list.Items.Count > 0 ? _list.Items[0].Tag as string : null);
        if (_ocrRunning || path is null) return;
        _ocrRunning = true;
        if (_ocrButton is not null) _ocrButton.Enabled = false;
        string status = _statusText.Text ?? "";
        _statusText.Text = L.T("ocr.working");
        try
        {
            using var image = ImageWriter.Load(path);
            await _app.RecognizeTextAsync(image);
        }
        catch (Exception ex)
        {
            Log.Error("OCR dallo storico fallito: " + path, ex);
            if (!IsDisposed) Dialog(() => MessageBox.Show(this, ex.Message, "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error));
        }
        finally
        {
            _ocrRunning = false;
            if (!IsDisposed)
            {
                _statusText.Text = status;
                if (_ocrButton is not null) _ocrButton.Enabled = true;
            }
        }
    }

    private void BuildMenu()
    {
        Add("history.open", OpenSelected, "Invio");
        Add("history.copy", CopySelected, "Ctrl+C");
        Add("history.ocr", () => _ = ExtractTextAsync(), "Ctrl+T");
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
            _thumbIndex.Clear();
            _thumbs.Images.Clear();
            Watch(folder);
        }
        if (_thumbs.Images.Count == 0) AddThumb(CreatePlaceholder(_thumbs.ImageSize));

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
            if (_thumbIndex.TryGetValue(file.FullName, out var thumb) && thumb.Stamp == file.LastWriteTimeUtc)
            {
                item.ImageIndex = thumb.Index;
            }
            else
            {
                item.ImageIndex = 0;
                missing.Add((file.FullName, file.LastWriteTimeUtc, item));
            }
            _list.Items.Add(item);
        }
        _list.EndUpdate();

        _empty.Text = L.T("history.empty", folder);
        _empty.Visible = files.Count == 0;
        _statusText.Text = L.T("history.count", files.Count) + "  ·  " + folder;
        Log.Info($"Storico: {files.Count} file in {timer.ElapsedMilliseconds} ms, {missing.Count} miniature da preparare");

        if (missing.Count > 0) _ = Task.Run(() => LoadThumbs(missing, token), token);
    }

    private void LoadThumbs(List<(string Path, DateTime Stamp, ListViewItem Item)> work, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var size = _thumbs.ImageSize;
        foreach (var (path, stamp, item) in work)
        {
            if (token.IsCancellationRequested) return;
            Bitmap? thumb = null;
            try
            {
                thumb = CreateThumbnail(path, size);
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
                    int index = AddThumb(thumb);
                    _thumbIndex[path] = (stamp, index);
                    if (item.ListView is not null) item.ImageIndex = index;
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

    /// <summary>Aggiunge la miniatura alla lista nativa e libera la bitmap; restituisce l'indice.</summary>
    private int AddThumb(Bitmap bitmap)
    {
        _thumbs.Images.Add(bitmap);
        bitmap.Dispose();
        return _thumbs.Images.Count - 1;
    }

    /// <summary>Miniatura centrata nel riquadro, senza ingrandire le immagini piccole e senza tenere bloccato il file.</summary>
    private static Bitmap CreateThumbnail(string path, Size box)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        using var source = Image.FromStream(stream, false, false);
        double scale = Math.Min(1.0, Math.Min((double)(box.Width - 2) / source.Width, (double)(box.Height - 2) / source.Height));
        int w = Math.Max(1, (int)Math.Round(source.Width * scale));
        int h = Math.Max(1, (int)Math.Round(source.Height * scale));
        var target = new Rectangle((box.Width - w) / 2, (box.Height - h) / 2, w, h);

        var result = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(source, target);
        using var pen = new Pen(Color.FromArgb(60, 0, 0, 0));
        g.DrawRectangle(pen, target.X - 1, target.Y - 1, target.Width + 1, target.Height + 1);
        return result;
    }

    private static Bitmap CreatePlaceholder(Size box)
    {
        var result = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        using var brush = new SolidBrush(Theme.Current.Field);
        g.FillRectangle(brush, box.Width / 8, box.Height / 8, box.Width * 3 / 4, box.Height * 3 / 4);
        return result;
    }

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
            case Keys.Control | Keys.T: _ = ExtractTextAsync(); return true;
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
            _slideTimer.Dispose();
            _closeTimer.Dispose();
            _menu.Dispose();
            _thumbs.Dispose();
        }
        base.Dispose(disposing);
    }
}
