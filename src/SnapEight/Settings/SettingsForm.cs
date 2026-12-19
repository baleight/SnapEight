using System.Diagnostics;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Ocr;
using SnapEight.Editor;
using SnapEight.Output;

namespace SnapEight.Settings;

/// <summary>
/// Finestra delle impostazioni (aperta da tray e da riga di comando): il pannello sotto la stessa intestazione dello storico,
/// con Annulla e Salva sulla riga del titolo. Invio e Ctrl+S salvano, Esc annulla.
/// </summary>
internal sealed class SettingsForm : Form
{
    public SettingsPanel Panel { get; }

    public SettingsForm(AppSettings settings, Icon icon, Func<UpdateChecker.UpdateInfo, Task<string?>>? installUpdate = null)
    {
        Text = L.T("settings.title");
        Icon = icon;
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7f, 15f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 450);
        Theme.StyleWindow(this);

        Panel = new SettingsPanel(settings, installUpdate: installUpdate);
        var header = new PanelHeader(L.T("settings.title"), Font, DeviceDpi);
        header.AddText("settings.save", () => Finish(DialogResult.OK), ThemedRenderer.Primary, "Ctrl+S");
        header.AddText("dialog.cancel", () => Finish(DialogResult.Cancel), shortcut: "Esc");
        Controls.Add(Panel);
        Controls.Add(header);
        Theme.StyleControls(this);
    }

    private void Finish(DialogResult result)
    {
        DialogResult = result;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Finish(DialogResult.Cancel); return true;
            case Keys.Control | Keys.S: Finish(DialogResult.OK); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Come il vecchio pulsante predefinito: Invio salva solo se il controllo attivo non lo usa per sé
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Enter)
        {
            Finish(DialogResult.OK);
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }
}

/// <summary>Le schede delle impostazioni, costruite in codice: si usano nella finestra e dentro il pannello dello storico.
/// Le modifiche valgono solo dopo <see cref="ApplyChanges"/>.</summary>
internal sealed class SettingsPanel : UserControl
{
    private static readonly string[] DestinationIds = ["Picker", "Editor", "File", "SaveAs", "Clipboard"];
    private static readonly string[] FileExistsIds = ["Number", "Overwrite", "Ask"];
    private static readonly string[] DoubleClickIds = ["OpenFolder", "Region", "Settings"];

    private readonly AppSettings _settings;
    private readonly bool _compact;
    private readonly Func<UpdateChecker.UpdateInfo, Task<string?>>? _installUpdate;
    private readonly FlowLayoutPanel _nav = new() { WrapContents = true, BackColor = Theme.Current.Bar };
    private readonly Panel _host = new() { Dock = DockStyle.Fill };
    private readonly List<(NavItem Item, Control Page)> _pages = [];
    private readonly List<Action> _apply = [];
    private readonly ToolTip _navTips = new();
    private TableLayoutPanel _page = null!;

    /// <param name="compact">Poco spazio in larghezza (pannello dello storico): le sezioni stanno in una riga in alto invece che a sinistra.</param>
    /// <param name="installUpdate">Scarica, verifica e avvia l'aggiornamento trovato da "Cerca aggiornamenti"; restituisce l'errore o null.</param>
    public SettingsPanel(AppSettings settings, bool compact = false, Func<UpdateChecker.UpdateInfo, Task<string?>>? installUpdate = null)
    {
        _settings = settings;
        _compact = compact;
        _installUpdate = installUpdate;
        Dock = DockStyle.Fill;
        BackColor = Theme.Current.Background;
        ForeColor = Theme.Current.Text;

        if (compact)
        {
            _nav.Dock = DockStyle.Top;
            _nav.AutoSize = true;
            _nav.WrapContents = false;
            _nav.Padding = new Padding(6, 4, 6, 4);
            _nav.Resize += (_, _) => FitNavRow();
        }
        else
        {
            _nav.Dock = DockStyle.Left;
            _nav.Width = 156;
            _nav.FlowDirection = FlowDirection.TopDown;
            _nav.WrapContents = false;
            _nav.Padding = new Padding(8, 10, 8, 8);
            // Le voci sono larghe quanto la colonna
            _nav.Layout += (_, _) =>
            {
                foreach (Control item in _nav.Controls) item.Width = _nav.ClientSize.Width - _nav.Padding.Horizontal;
            };
        }

        BuildGeneral();
        BuildCapture();
        BuildHotkeys();
        BuildOutput();
        BuildOcr();
        BuildAbout();
        Controls.Add(_host);
        Controls.Add(_nav);
        Theme.StyleControls(_host);
        ShowPage(0);
        if (compact) FitNavRow();
    }

    // Dal più comodo al più stretto: nomi completi, poi nomi brevi, poi voci con meno margine
    private static readonly (bool Short, int Pad)[] NavFits = [(false, 18), (true, 18), (true, 12), (true, 6)];

    /// <summary>
    /// Nella versione compatta le sezioni stanno tutte sulla prima riga: se i nomi completi non ci stanno si passa ai nomi
    /// brevi (<c>settings.xxxShort</c>) e poi a voci più strette; il nome completo resta nel suggerimento.
    /// </summary>
    private void FitNavRow()
    {
        if (_pages.Count == 0) return;
        int available = _nav.ClientSize.Width - _nav.Padding.Horizontal;
        var fit = NavFits[^1];
        foreach (var option in NavFits)
        {
            int total = _pages.Sum(p => p.Item.WidthFor(option.Short, option.Pad) + p.Item.Margin.Horizontal);
            if (total <= available) { fit = option; break; }
        }
        foreach (var (item, _) in _pages) item.Fit(fit.Short, fit.Pad);
    }

    private void ShowPage(int index)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Page.Visible = i == index;
            _pages[i].Item.Active = i == index;
        }
    }

    /// <summary>Con Ctrl+Tab e Ctrl+Maiusc+Tab si passa da una sezione all'altra, come con le schede.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab))
        {
            int current = Math.Max(0, _pages.FindIndex(p => p.Item.Active));
            ShowPage((current + (keyData.HasFlag(Keys.Shift) ? _pages.Count - 1 : 1)) % _pages.Count);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Copia i valori dei controlli nelle impostazioni (da chiamare dopo OK).</summary>
    public void ApplyChanges() => _apply.ForEach(apply => apply());

    // ---- costruzione delle schede ----------------------------------------------------------

    private void NewPage(string key, string glyph)
    {
        _page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14, 10, 10, 10), AutoScroll = true, Visible = false };
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int index = _pages.Count;
        var item = new NavItem(L.T(key), _compact ? "" : glyph, L.T(key + "Short")) { AutoSize = _compact };
        if (_compact) _navTips.SetToolTip(item, L.T(key));
        item.Click += (_, _) => ShowPage(index);
        _nav.Controls.Add(item);
        _host.Controls.Add(_page);
        _pages.Add((item, _page));
    }

    private T AddRow<T>(string labelKey, T control) where T : Control
    {
        int row = _page.RowCount++;
        _page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (labelKey.Length > 0)
        {
            _page.Controls.Add(new Label { Text = L.T(labelKey), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 12, 7) }, 0, row);
            _page.Controls.Add(control, 1, row);
        }
        else
        {
            _page.Controls.Add(control, 0, row);
            _page.SetColumnSpan(control, 2);
        }
        return control;
    }

    private void AddCheck(string key, bool value, Action<bool> apply)
    {
        var box = AddRow("", new CheckBox { Text = L.T(key), Checked = value, AutoSize = true, Margin = new Padding(3, 5, 3, 5) });
        _apply.Add(() => apply(box.Checked));
    }

    private void AddChoice(string labelKey, string[] ids, string[] names, string value, Action<string> apply)
    {
        var combo = AddRow(labelKey, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 });
        combo.Items.AddRange(names);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(ids, id => id.Equals(value, StringComparison.OrdinalIgnoreCase)));
        _apply.Add(() => apply(ids[combo.SelectedIndex]));
    }

    private void AddNumber(string labelKey, int min, int max, int value, int increment, Action<int> apply)
    {
        var box = AddRow(labelKey, new NumericUpDown { Minimum = min, Maximum = max, Increment = increment, Value = Math.Clamp(value, min, max), Width = 90 });
        _apply.Add(() => apply((int)box.Value));
    }

    private TextBox AddText(string labelKey, string value, Action<string> apply)
    {
        var box = AddRow(labelKey, new TextBox { Text = value, Anchor = AnchorStyles.Left | AnchorStyles.Right });
        _apply.Add(() => apply(box.Text.Trim()));
        return box;
    }

    private void AddNote(string key) =>
        AddRow("", new Label { Text = L.T(key), AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 6) });

    private void BuildGeneral()
    {
        NewPage("settings.general", "\uE713");
        AddChoice("settings.language", ["it", "en"], ["Italiano", "English"], _settings.Language, v => _settings.Language = v);
        AddChoice("settings.theme", ["System", "Light", "Dark"], [L.T("settings.themeSystem"), L.T("settings.themeLight"), L.T("settings.themeDark")],
            _settings.Theme, v => _settings.Theme = v);
        bool autostart = false;
        try { autostart = Autostart.Enabled; }
        catch (Exception ex) { Log.Error("Lettura dell'avvio automatico fallita", ex); }
        AddCheck("settings.autostart", autostart, v =>
        {
            try { Autostart.Enabled = v; }
            catch (Exception ex) { Log.Error("Impostazione dell'avvio automatico fallita", ex); }
        });
        AddChoice("settings.trayDoubleClick", DoubleClickIds, [L.T("tray.openFolder"), L.T("tray.region"), L.T("settings.title")],
            _settings.TrayDoubleClick, v => _settings.TrayDoubleClick = v);
        AddCheck("settings.editorFit", _settings.EditorFitWindowToImage, v => _settings.EditorFitWindowToImage = v);
        AddNote(_settings.Portable ? "settings.portableNote" : "settings.fileNote");
        AddRow("", new Label { Text = _settings.FilePath, AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText });
    }

    private void BuildCapture()
    {
        NewPage("settings.capture", "\uE722");
        AddCheck("settings.cursor", _settings.CaptureMousePointer, v => _settings.CaptureMousePointer = v);
        AddCheck("settings.magnifier", _settings.ShowMagnifier, v => _settings.ShowMagnifier = v);
        AddCheck("settings.sound", _settings.PlayCameraSound, v => _settings.PlayCameraSound = v);
        AddNumber("settings.delay", 0, 30000, _settings.CaptureDelayMs, 500, v => _settings.CaptureDelayMs = v);
        AddChoice("settings.fullScreenMode", ["UnderMouse", "All"], [L.T("tray.monitorUnderMouse"), L.T("tray.monitorAll")],
            _settings.FullScreenMode, v => _settings.FullScreenMode = v);
        AddChoice("settings.windowHotkeyMode", ["False", "True"], [L.T("settings.windowActive"), L.T("settings.windowPick")],
            _settings.WindowHotkeyInteractive.ToString(), v => _settings.WindowHotkeyInteractive = v == "True");
    }

    private void BuildHotkeys()
    {
        NewPage("settings.hotkeys", "\uE765");
        var boxes = new List<TextBox>
        {
            AddHotkey("tray.region", _settings.HotkeyRegion, v => _settings.HotkeyRegion = v),
            AddHotkey("tray.scroll", _settings.HotkeyScroll, v => _settings.HotkeyScroll = v),
            AddHotkey("tray.window", _settings.HotkeyWindow, v => _settings.HotkeyWindow = v),
            AddHotkey("tray.fullScreen", _settings.HotkeyFullScreen, v => _settings.HotkeyFullScreen = v),
            AddHotkey("tray.lastRegion", _settings.HotkeyLastRegion, v => _settings.HotkeyLastRegion = v),
            AddHotkey("tray.text", _settings.HotkeyOcr, v => _settings.HotkeyOcr = v),
        };
        var warning = AddRow("", new Label { AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = Theme.Current.Accent, Margin = new Padding(3, 6, 3, 6) });
        void Check()
        {
            var duplicate = boxes.Where(b => b.Text.Length > 0).GroupBy(b => b.Text).FirstOrDefault(g => g.Count() > 1);
            warning.Text = duplicate is null ? "" : L.T("settings.hotkeyDuplicate", duplicate.Key);
        }
        boxes.ForEach(box => box.TextChanged += (_, _) => Check());
        AddNote("settings.hotkeyNote");
    }

    /// <summary>Casella che registra la combinazione premuta; Canc o Backspace la svuotano.</summary>
    private TextBox AddHotkey(string labelKey, string value, Action<string> apply)
    {
        var box = AddRow(labelKey, new TextBox { ReadOnly = true, Width = 180, Tag = Hotkey.Parse(value).ToString() });
        box.Text = Hotkey.Parse(value).ToDisplay(L.Language);

        void Set(Hotkey hotkey)
        {
            box.Tag = hotkey.ToString();
            box.Text = hotkey.ToDisplay(L.Language);
        }
        box.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = true;
            if (e.KeyCode is Keys.Delete or Keys.Back && e.Modifiers == Keys.None) Set(default);
            else if (e.KeyCode != Keys.Tab && Hotkey.FromKeyData(e.KeyData) is { IsEmpty: false } hotkey) Set(hotkey);
        };
        // Il tasto Stamp non genera KeyDown, solo KeyUp
        box.KeyUp += (_, e) =>
        {
            if (e.KeyCode == Keys.PrintScreen) Set(Hotkey.FromKeyData(Keys.PrintScreen | ModifierKeys));
        };
        _apply.Add(() => apply((string)box.Tag!));
        return box;
    }

    private void BuildOutput()
    {
        NewPage("settings.output", "\uE74E");
        var destinations = AddRow("settings.destinations", new CheckedListBox { CheckOnClick = true, IntegralHeight = false, Height = 104, Width = 210 });
        foreach (string id in DestinationIds)
        {
            destinations.Items.Add(id == "Picker" ? L.T("settings.picker") : L.T("dest." + id), _settings.Destinations.Contains(id, StringComparer.OrdinalIgnoreCase));
        }
        _apply.Add(() =>
        {
            var chosen = DestinationIds.Where((_, i) => destinations.GetItemChecked(i)).ToList();
            _settings.Destinations = chosen.Count > 0 ? chosen : [.. AppSettings.DefaultDestinations];
        });

        var folderRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var folder = new TextBox { Text = _settings.OutputFolder, PlaceholderText = _settings.EffectiveOutputFolder, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        var browse = new Button { Text = "…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = Directory.Exists(folder.Text) ? folder.Text : _settings.EffectiveOutputFolder };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        };
        folderRow.Controls.Add(folder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);
        AddRow("settings.folder", folderRow);
        _apply.Add(() =>
        {
            // Se la cartella non è cambiata, una cartella bloccata resta bloccata: va scelta di nuovo per renderla fidata
            string chosen = folder.Text.Trim();
            if (!_settings.OutputFolderBlocked || chosen != _settings.OutputFolder) _settings.SetOutputFolder(chosen);
        });

        var template = AddText("settings.template", _settings.FileNameTemplate, v => _settings.FileNameTemplate = v);
        var preview = AddRow("", new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6) });
        void UpdatePreview()
        {
            var context = new FileNameContext(DateTime.Now, L.T("settings.sampleTitle"), "app", 1280, 720, _settings.Counter);
            preview.Text = FileNameTemplate.Expand(template.Text, context) + ".png   ·   {yyyy} {MM} {dd} {HH} {mm} {ss} {title} {process} {num:000} {user} {machine} {w} {h}";
        }
        preview.MaximumSize = new Size(320, 0);
        template.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        AddChoice("settings.format", ImageWriter.Formats, ["PNG", "JPEG", "BMP", "GIF", "TIFF", "PDF"], ImageWriter.NormalizeFormat(_settings.Format), v => _settings.Format = v);
        AddNumber("settings.jpegQuality", 1, 100, _settings.JpegQuality, 5, v => _settings.JpegQuality = v);
        AddChoice("settings.fileExists", FileExistsIds, [L.T("settings.existsNumber"), L.T("settings.existsOverwrite"), L.T("settings.existsAsk")],
            _settings.FileExists, v => _settings.FileExists = v);
        AddCheck("settings.copyPath", _settings.CopyPathToClipboard, v => _settings.CopyPathToClipboard = v);

        string[] dayIds = [.. CaptureCleanup.DayChoices.Select(d => d.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        string currentDays = _settings.AutoDeleteDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!dayIds.Contains(currentDays)) currentDays = "30";
        AddChoice("settings.autoDelete", dayIds, [.. CaptureCleanup.DayChoices.Select(AutoDeleteForm.DayName)], currentDays,
            v => _settings.SetAutoDelete(int.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));
        AddNote("settings.autoDeleteNote");
    }

    private void BuildOcr()
    {
        NewPage("settings.ocr", "\uE8D2");
        var languages = WindowsOcr.AvailableLanguages();
        string[] ids = ["", .. languages.Select(l => l.Tag)];
        string[] names = [L.T("settings.ocrAuto"), .. languages.Select(l => $"{l.Name} ({l.Tag})")];
        AddChoice("settings.ocrLanguage", ids, names, _settings.OcrLanguage, v => _settings.OcrLanguage = v);
        AddNote(languages.Count == 0 ? "ocr.noLanguage" : "settings.ocrNote");
    }

    private const string AuthorEmail = "baleight2@gmail.com";
    private const string GitHubUrl = "https://github.com/baleight/SnapEight";

    private void BuildAbout()
    {
        NewPage("settings.about", "\uE946");
        AddRow("", new Label { Text = "SnapEight", AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 5, FontStyle.Bold), Margin = new Padding(3, 3, 3, 0) });
        AddRow("", new Label { Text = L.T("about.tagline"), AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 10) });
        AddRow("about.version", new Label { Text = UpdateChecker.CurrentVersion().ToString(), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) });
        AddRow("about.author", new Label { Text = "baleight", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) });
        AddRow("about.email", Link(AuthorEmail, "mailto:" + AuthorEmail));
        AddRow("about.github", Link("github.com/baleight/SnapEight", GitHubUrl));
        // Pacchetto del Microsoft Store: aggiorna lo Store, niente controllo né download dell'installer
        if (AppChannel.IsStore)
        {
            AddRow("about.releases", new Label { Text = L.T("about.storeUpdates"), AutoSize = true, MaximumSize = new Size(320, 0), Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) });
            return;
        }
        AddRow("about.releases", Link(L.T("about.releasesLink"), GitHubUrl + "/releases"));

        var status = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Margin = new Padding(3, 6, 3, 3) };
        var check = new Button { Text = L.T("about.checkUpdates"), AutoSize = true };
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            status.Text = L.T("about.checking");
            try
            {
                var update = await UpdateChecker.CheckAsync();
                if (update is null) status.Text = L.T("about.upToDate");
                else if (_installUpdate is null) status.Text = L.T("about.newVersion", update.Version.ToString());
                else
                {
                    // Trovata una versione nuova: si scarica subito; se l'installer parte, SnapEight si chiude da solo
                    status.Text = L.T("about.downloading", update.Version.ToString());
                    string? error = await _installUpdate(update);
                    if (status.IsDisposed) return;
                    status.Text = error ?? L.T("about.installing");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Controllo aggiornamenti dalle impostazioni fallito", ex);
                if (status.IsDisposed) return;
                status.Text = L.T("about.checkFailed");
            }
            if (!check.IsDisposed) check.Enabled = true;
        };
        AddRow("", check);
        AddRow("", status);
    }

    private static LinkLabel Link(string text, string target)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7),
            LinkColor = Theme.Current.Accent, ActiveLinkColor = Theme.Current.Accent, VisitedLinkColor = Theme.Current.Accent };
        link.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Apertura del collegamento fallita", ex); }
        };
        return link;
    }
}

/// <summary>Una voce della navigazione delle impostazioni: icona, testo, fondo arrotondato quando è attiva o sotto il mouse.</summary>
internal sealed class NavItem : Control
{
    private readonly string _glyph, _fullText, _shortText;
    private int _pad = 18;
    private bool _active, _hover;

    /// <param name="shortText">Nome alternativo più corto, per quando la riga delle sezioni è stretta.</param>
    public NavItem(string text, string glyph, string? shortText = null)
    {
        Text = _fullText = text;
        _shortText = string.IsNullOrEmpty(shortText) ? text : shortText;
        _glyph = glyph;
        Font = SystemFonts.MessageBoxFont;
        Margin = new Padding(1);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Size = GetPreferredSize(Size.Empty);
    }

    public bool Active
    {
        get => _active;
        set { _active = value; Invalidate(); }
    }

    private int Unit(int value) => value * DeviceDpi / 96;

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font);
        return new Size(WidthFor(Text, _pad), text.Height + Unit(14));
    }

    private int WidthFor(string text, int pad) =>
        TextRenderer.MeasureText(text, Font).Width + (_glyph.Length > 0 ? Unit(26) : 0) + Unit(pad);

    /// <summary>Larghezza della voce col nome breve o completo e un margine orizzontale di <paramref name="pad"/> px (a 96 dpi).</summary>
    public int WidthFor(bool useShort, int pad) => WidthFor(useShort ? _shortText : _fullText, pad);

    /// <summary>Usa il nome breve o completo e il margine dati; non fa nulla se sono già quelli.</summary>
    public void Fit(bool useShort, int pad)
    {
        string text = useShort ? _shortText : _fullText;
        if (text == Text && pad == _pad) return;
        _pad = pad;
        Text = text;
        Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(p.Bar);
        var area = new RectangleF(0, 0, Width, Height);
        if (_active) Theme.FillRound(g, p.Accent, area, Unit(6));
        else if (_hover) Theme.FillRound(g, p.Hover, area, Unit(6));
        var ink = _active ? p.AccentText : p.Text;
        int x = Unit(9);
        if (_glyph.Length > 0)
        {
            int size = Unit(18);
            using var icon = Icons.Glyph(_glyph, size, ink);
            g.DrawImageUnscaled(icon, x, (Height - size) / 2);
            x += Unit(26);
        }
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}
