using System.Diagnostics;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Ocr;
using SnapEight.Output;

namespace SnapEight.Settings;

/// <summary>Finestra delle impostazioni (aperta da tray e da riga di comando): il pannello più OK e Annulla.</summary>
internal sealed class SettingsForm : Form
{
    public SettingsPanel Panel { get; }

    public SettingsForm(AppSettings settings, Icon icon)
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
        ClientSize = new Size(540, 400);

        Panel = new SettingsPanel(settings);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
        var cancel = new Button { Text = L.T("dialog.cancel"), DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        Controls.Add(Panel);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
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
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Multiline = true };
    private readonly List<Action> _apply = [];
    private TableLayoutPanel _page = null!;

    public SettingsPanel(AppSettings settings)
    {
        _settings = settings;
        Dock = DockStyle.Fill;

        BuildGeneral();
        BuildCapture();
        BuildHotkeys();
        BuildOutput();
        BuildOcr();
        BuildAbout();
        Controls.Add(_tabs);
    }

    /// <summary>Copia i valori dei controlli nelle impostazioni (da chiamare dopo OK).</summary>
    public void ApplyChanges() => _apply.ForEach(apply => apply());

    // ---- costruzione delle schede ----------------------------------------------------------

    private void NewPage(string key)
    {
        _page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10), AutoScroll = true };
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var tab = new TabPage(L.T(key)) { UseVisualStyleBackColor = true };
        tab.Controls.Add(_page);
        _tabs.TabPages.Add(tab);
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
        NewPage("settings.general");
        AddChoice("settings.language", ["it", "en"], ["Italiano", "English"], _settings.Language, v => _settings.Language = v);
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
        NewPage("settings.capture");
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
        NewPage("settings.hotkeys");
        var boxes = new List<TextBox>
        {
            AddHotkey("tray.region", _settings.HotkeyRegion, v => _settings.HotkeyRegion = v),
            AddHotkey("tray.window", _settings.HotkeyWindow, v => _settings.HotkeyWindow = v),
            AddHotkey("tray.fullScreen", _settings.HotkeyFullScreen, v => _settings.HotkeyFullScreen = v),
            AddHotkey("tray.lastRegion", _settings.HotkeyLastRegion, v => _settings.HotkeyLastRegion = v),
            AddHotkey("tray.text", _settings.HotkeyOcr, v => _settings.HotkeyOcr = v),
        };
        var warning = AddRow("", new Label { AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = Color.Firebrick, Margin = new Padding(3, 6, 3, 6) });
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
        var box = AddRow(labelKey, new TextBox { ReadOnly = true, Width = 180, BackColor = SystemColors.Window, Tag = Hotkey.Parse(value).ToString() });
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
        NewPage("settings.output");
        var destinations = AddRow("settings.destinations", new CheckedListBox { CheckOnClick = true, IntegralHeight = false, Height = 104, Width = 210 });
        foreach (string id in DestinationIds)
        {
            destinations.Items.Add(id == "Picker" ? L.T("settings.picker") : L.T("dest." + id), _settings.Destinations.Contains(id, StringComparer.OrdinalIgnoreCase));
        }
        _apply.Add(() =>
        {
            var chosen = DestinationIds.Where((_, i) => destinations.GetItemChecked(i)).ToList();
            _settings.Destinations = chosen.Count > 0 ? chosen : ["Picker"];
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
        _apply.Add(() => _settings.OutputFolder = folder.Text.Trim());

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

        AddChoice("settings.format", ImageWriter.Formats, ["PNG", "JPEG", "BMP", "GIF", "TIFF"], ImageWriter.NormalizeFormat(_settings.Format), v => _settings.Format = v);
        AddNumber("settings.jpegQuality", 1, 100, _settings.JpegQuality, 5, v => _settings.JpegQuality = v);
        AddChoice("settings.fileExists", FileExistsIds, [L.T("settings.existsNumber"), L.T("settings.existsOverwrite"), L.T("settings.existsAsk")],
            _settings.FileExists, v => _settings.FileExists = v);
        AddCheck("settings.copyPath", _settings.CopyPathToClipboard, v => _settings.CopyPathToClipboard = v);
    }

    private void BuildOcr()
    {
        NewPage("settings.ocr");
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
        NewPage("settings.about");
        AddRow("", new Label { Text = "SnapEight", AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 5, FontStyle.Bold), Margin = new Padding(3, 3, 3, 0) });
        AddRow("", new Label { Text = L.T("about.tagline"), AutoSize = true, MaximumSize = new Size(320, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 10) });
        AddRow("about.version", new Label { Text = UpdateChecker.CurrentVersion().ToString(), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) });
        AddRow("about.author", new Label { Text = "baleight", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) });
        AddRow("about.email", Link(AuthorEmail, "mailto:" + AuthorEmail));
        AddRow("about.github", Link("github.com/baleight/SnapEight", GitHubUrl));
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
                status.Text = update is null ? L.T("about.upToDate") : L.T("about.newVersion", update.Version.ToString());
            }
            catch (Exception ex)
            {
                Log.Error("Controllo aggiornamenti dalle impostazioni fallito", ex);
                status.Text = L.T("about.checkFailed");
            }
            check.Enabled = true;
        };
        AddRow("", check);
        AddRow("", status);
    }

    private static LinkLabel Link(string text, string target)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 7) };
        link.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Apertura del collegamento fallita", ex); }
        };
        return link;
    }
}
