using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Microsoft.VisualBasic.FileIO;
using ScreenShootEight.Editor;
using ScreenShootEight.Localization;
using ScreenShootEight.Output;

namespace ScreenShootEight.App;

/// <summary>Storico delle catture: le immagini della cartella catture, dalla più recente, con le miniature.</summary>
internal sealed class HistoryForm : Form
{
    private const int MaxFiles = 500;

    // Glifi del font di icone di Windows
    private const string GlyphFolder = "", GlyphRefresh = "", GlyphSettings = "",
        GlyphClose = "", GlyphExit = "";

    private readonly AppController _app;
    private readonly ToolStrip _top = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, RenderMode = ToolStripRenderMode.System };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.LargeIcon,
        BorderStyle = BorderStyle.None,
        HideSelection = false,
        ShowItemToolTips = true,
    };
    private readonly ImageList _thumbs = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, Visible = false };
    private readonly StatusStrip _status = new() { SizingGrip = true };
    private readonly ToolStripStatusLabel _statusText = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _reloadTimer = new() { Interval = 500 };

    /// <summary>Miniature già pronte: percorso → (data di modifica, indice nell'ImageList).</summary>
    private readonly Dictionary<string, (DateTime Stamp, int Index)> _thumbIndex = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _loading;
    private string _folder = "";

    public HistoryForm(AppController app)
    {
        _app = app;
        int dpi = DeviceDpi;
        int iconSize = 24 * dpi / 96;

        Text = L.T("history.title");
        Icon = app.Tray.AppIcon;
        Font = SystemFonts.MessageBoxFont;
        KeyPreview = true;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(420 * dpi / 96, 320 * dpi / 96);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = new Size(Math.Min(940 * dpi / 96, area.Width), Math.Min(640 * dpi / 96, area.Height));
        Bounds = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);

        // L'ImageList accetta al massimo 256 px per lato
        _thumbs.ImageSize = new Size(Math.Min(160 * dpi / 96, 256), Math.Min(120 * dpi / 96, 256));
        // Con l'handle già creato ogni Add copia la bitmap nella lista nativa: la nostra si può liberare subito
        _ = _thumbs.Handle;
        _list.LargeImageList = _thumbs;
        _list.ItemActivate += (_, _) => OpenSelected();
        _list.ItemDrag += (_, _) => DragSelected();
        _list.Controls.Add(_empty);

        BuildToolBar(iconSize);
        BuildMenu();
        _status.Items.Add(_statusText);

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
        Reload();
    }

    // ---- costruzione ----------------------------------------------------------------------

    private void BuildToolBar(int iconSize)
    {
        _top.ImageScalingSize = new Size(iconSize, iconSize);
        var ink = SystemColors.ControlText;
        AddButton("history.openFolder", GlyphFolder, () => _app.Execute(AppCommand.OpenFolder));
        AddButton("history.refresh", GlyphRefresh, Reload, "F5");
        AddButton("history.settings", GlyphSettings, () => _app.Execute(AppCommand.Settings));
        // Gli elementi allineati a destra si dispongono da destra verso sinistra
        AddButton("history.exit", GlyphExit, () => _app.Execute(AppCommand.Exit)).Alignment = ToolStripItemAlignment.Right;
        AddButton("history.close", GlyphClose, Close, "Esc").Alignment = ToolStripItemAlignment.Right;

        ToolStripButton AddButton(string key, string glyph, Action action, string shortcut = "")
        {
            string text = L.T(key);
            var button = new ToolStripButton(text, Icons.Glyph(glyph, iconSize, ink))
            {
                TextImageRelation = TextImageRelation.ImageAboveText,
                ToolTipText = shortcut.Length > 0 ? $"{text} ({shortcut})" : text,
                AutoToolTip = false,
            };
            button.Click += (_, _) => action();
            _top.Items.Add(button);
            return button;
        }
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
    private void Reload()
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

        var selected = SelectedPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        using var brush = new SolidBrush(Color.FromArgb(235, 235, 235));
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
            MessageBox.Show(this, ex.Message, "ScreenShootEight", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void DeleteSelected()
    {
        var paths = SelectedPaths().ToList();
        if (paths.Count == 0) return;
        string question = paths.Count == 1 ? L.T("history.deleteConfirm", Path.GetFileName(paths[0])) : L.T("history.deleteConfirmMany", paths.Count);
        if (MessageBox.Show(this, question, "ScreenShootEight", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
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
                MessageBox.Show(this, ex.Message, "ScreenShootEight", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        Reload();
    }

    /// <summary>Trascina i file selezionati verso altre applicazioni (Esplora file, Outlook, Teams, Word…).</summary>
    private void DragSelected()
    {
        string[] paths = SelectedPaths().ToArray();
        if (paths.Length > 0) _list.DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.F5: Reload(); return true;
            case Keys.Enter: OpenSelected(); return true;
            case Keys.Delete: DeleteSelected(); return true;
            case Keys.Control | Keys.C: CopySelected(); return true;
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
            _menu.Dispose();
            _thumbs.Dispose();
            foreach (ToolStripItem item in _top.Items) item.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
