using System.Diagnostics;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Ocr;
using SnapEight.Output;

namespace SnapEight.Settings;

/// <summary>
/// Finestra delle impostazioni (aperta da tray e da riga di comando), come le Impostazioni di Windows 11: sezioni a sinistra,
/// titolo della sezione e schede a destra, Annulla e Salva in basso a destra. Invio e Ctrl+S salvano, Esc annulla.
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
        ClientSize = new Size(780, 560);
        Theme.StyleWindow(this);

        Panel = new SettingsPanel(settings, installUpdate: installUpdate);
        // Largo già quanto la finestra: i pulsanti ancorati a destra restano dove sono quando il pannello si aggancia
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, Width = ClientSize.Width };
        var save = new Button { Text = L.T("settings.save"), Bounds = new Rectangle(ClientSize.Width - 24 - 96, 8, 96, 32), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var cancel = new Button { Text = L.T("dialog.cancel"), Bounds = new Rectangle(save.Left - 8 - 96, 8, 96, 32), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        save.Click += (_, _) => Finish(DialogResult.OK);
        cancel.Click += (_, _) => Finish(DialogResult.Cancel);
        footer.Controls.Add(cancel);
        footer.Controls.Add(save);
        Controls.Add(Panel);
        Controls.Add(footer);
        Theme.StyleControls(this, save);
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

/// <summary>Le sezioni delle impostazioni, costruite in codice: si usano nella finestra e dentro il pannello dello storico.
/// Ogni riga è una scheda (<see cref="SettingCard"/>): nome e descrizione a sinistra, controllo a destra.
/// Le modifiche valgono solo dopo <see cref="ApplyChanges"/>.</summary>
internal sealed class SettingsPanel : UserControl
{
    private static readonly string[] DestinationIds = ["Picker", "Editor", "File", "SaveAs", "Clipboard"];
    private static readonly string[] FileExistsIds = ["Number", "Overwrite", "Ask"];
    private static readonly string[] DoubleClickIds = ["None", "OpenFolder", "Region", "Settings"];

    private readonly AppSettings _settings;
    private readonly bool _compact;
    private readonly Color _back;
    private readonly Func<UpdateChecker.UpdateInfo, Task<string?>>? _installUpdate;
    private readonly FlowLayoutPanel _nav = new() { WrapContents = false };
    private readonly Panel _host = new() { Dock = DockStyle.Fill };
    private readonly List<(NavItem Item, SettingsPage Page)> _pages = [];
    private readonly List<Action> _apply = [];
    private readonly CancellationTokenSource _ocrInstall = new();
    private readonly ToolTip _navTips = new();
    private SettingsPage _page = null!;

    /// <param name="compact">Poco spazio in larghezza (pannello dello storico): le sezioni stanno in una riga in alto invece che a sinistra.</param>
    /// <param name="installUpdate">Scarica, verifica e avvia l'aggiornamento trovato da "Cerca aggiornamenti"; restituisce l'errore o null.</param>
    public SettingsPanel(AppSettings settings, bool compact = false, Func<UpdateChecker.UpdateInfo, Task<string?>>? installUpdate = null)
    {
        _settings = settings;
        _compact = compact;
        _installUpdate = installUpdate;
        // Dentro lo storico il fondo è quello del pannello che galleggia
        _back = compact ? Theme.Current.Surface : Theme.Current.Background;
        Dock = DockStyle.Fill;
        BackColor = _nav.BackColor = _host.BackColor = _back;
        ForeColor = Theme.Current.Text;

        if (compact)
        {
            _nav.Dock = DockStyle.Top;
            _nav.AutoSize = true;
            _nav.Padding = new Padding(6, 0, 6, 4);
            _nav.Resize += (_, _) => FitNavRow();
        }
        else
        {
            _nav.Dock = DockStyle.Left;
            _nav.Width = 200;
            _nav.FlowDirection = FlowDirection.TopDown;
            _nav.Padding = new Padding(8, 12, 8, 8);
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _navTips.Dispose();
            // Ferma lo scaricamento dei modelli OCR, se è in corso
            _ocrInstall.Cancel();
            _ocrInstall.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---- costruzione delle sezioni ---------------------------------------------------------

    private void NewPage(string key)
    {
        // Nella finestra la sezione ha il suo titolo grande; nello storico basta la riga delle sezioni
        _page = new SettingsPage(_compact ? null : L.T(key), _back, _compact ? new Padding(8, 4, 8, 8) : new Padding(16, 10, 24, 8));
        int index = _pages.Count;
        var item = new NavItem(L.T(key), L.T(key + "Short"), vertical: !_compact) { BackColor = _back };
        if (_compact) _navTips.SetToolTip(item, L.T(key));
        item.Click += (_, _) => ShowPage(index);
        _nav.Controls.Add(item);
        _host.Controls.Add(_page);
        _pages.Add((item, _page));
    }

    /// <summary>Una scheda: nome (e descrizione) a sinistra, <paramref name="editor"/> a destra oppure sotto (<paramref name="stacked"/>).</summary>
    private SettingCard AddCard(string labelKey, Control? editor, string description = "", bool stacked = false)
    {
        var card = new SettingCard(labelKey.Length > 0 ? L.T(labelKey) : "", description, editor, _back, stacked, plain: false, _compact);
        _page.Controls.Add(card);
        return card;
    }

    private T AddRow<T>(string labelKey, T control, string description = "", bool stacked = false) where T : Control
    {
        AddCard(labelKey, control, description, stacked);
        return control;
    }

    private void AddCheck(string key, bool value, Action<bool> apply)
    {
        var toggle = new ToggleSwitch { Checked = value, AccessibleName = L.T(key) };
        AddCard(key, toggle);
        _apply.Add(() => apply(toggle.Checked));
    }

    private void AddChoice(string labelKey, string[] ids, string[] names, string value, Action<string> apply, string description = "")
    {
        var combo = AddRow(labelKey, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 }, description);
        combo.Items.AddRange(names);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(ids, id => id.Equals(value, StringComparison.OrdinalIgnoreCase)));
        _apply.Add(() => apply(ids[combo.SelectedIndex]));
    }

    private void AddNumber(string labelKey, int min, int max, int value, int increment, Action<int> apply)
    {
        var box = AddRow(labelKey, new NumericUpDown { Minimum = min, Maximum = max, Increment = increment, Value = Math.Clamp(value, min, max), Width = 90 });
        _apply.Add(() => apply((int)box.Value));
    }

    /// <summary>Testo secondario fuori dalle schede.</summary>
    private SettingCard AddNote(string text)
    {
        var note = new SettingCard("", text, null, _back, stacked: false, plain: true, _compact);
        _page.Controls.Add(note);
        return note;
    }

    private void BuildGeneral()
    {
        NewPage("settings.general");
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
        AddChoice("settings.trayDoubleClick", DoubleClickIds, [L.T("settings.trayDoubleClickNone"), L.T("tray.openFolder"), L.T("tray.region"), L.T("settings.title")],
            _settings.TrayDoubleClick, v => _settings.TrayDoubleClick = v);
        AddCheck("settings.editorFit", _settings.EditorFitWindowToImage, v => _settings.EditorFitWindowToImage = v);
        AddNote(L.T(_settings.Portable ? "settings.portableNote" : "settings.fileNote") + "\n" + _settings.FilePath);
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
            AddHotkey("tray.scroll", _settings.HotkeyScroll, v => _settings.HotkeyScroll = v),
            AddHotkey("tray.window", _settings.HotkeyWindow, v => _settings.HotkeyWindow = v),
            AddHotkey("tray.fullScreen", _settings.HotkeyFullScreen, v => _settings.HotkeyFullScreen = v),
            AddHotkey("tray.lastRegion", _settings.HotkeyLastRegion, v => _settings.HotkeyLastRegion = v),
            AddHotkey("tray.text", _settings.HotkeyOcr, v => _settings.HotkeyOcr = v),
        };
        // Avviso: giallo sullo scuro, ambra sul chiaro (i colori di attenzione di Windows)
        var warning = AddNote("");
        warning.DescriptionColor = Theme.Current.Dark ? Color.FromArgb(0xFC, 0xE1, 0x00) : Color.FromArgb(0x9D, 0x5D, 0x00);
        void Check()
        {
            var duplicate = boxes.Where(b => b.Text.Length > 0).GroupBy(b => b.Text).FirstOrDefault(g => g.Count() > 1);
            warning.Description = duplicate is null ? "" : L.T("settings.hotkeyDuplicate", duplicate.Key);
        }
        boxes.ForEach(box => box.TextChanged += (_, _) => Check());
        AddNote(L.T("settings.hotkeyNote"));
    }

    /// <summary>Casella che registra la combinazione premuta; Canc o Backspace la svuotano.</summary>
    private TextBox AddHotkey(string labelKey, string value, Action<string> apply)
    {
        var box = AddRow(labelKey, new TextBox { ReadOnly = true, Width = 170, Tag = Hotkey.Parse(value).ToString() });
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
        var destinations = AddRow("settings.destinations", new CheckedListBox { CheckOnClick = true, IntegralHeight = false, Height = 104, Width = 210, BorderStyle = BorderStyle.FixedSingle });
        foreach (string id in DestinationIds)
        {
            destinations.Items.Add(id == "Picker" ? L.T("settings.picker") : L.T("dest." + id), _settings.Destinations.Contains(id, StringComparer.OrdinalIgnoreCase));
        }
        _apply.Add(() =>
        {
            var chosen = DestinationIds.Where((_, i) => destinations.GetItemChecked(i)).ToList();
            _settings.Destinations = chosen.Count > 0 ? chosen : [.. AppSettings.DefaultDestinations];
        });

        // Cartella: casella col percorso e "Sfoglia" accanto, sotto il nome
        var folder = new TextBox { Text = _settings.OutputFolder, PlaceholderText = _settings.EffectiveOutputFolder, Dock = DockStyle.Fill };
        var browse = new Button { Text = L.T("settings.browse"), Dock = DockStyle.Right, Width = 88 };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = Directory.Exists(folder.Text) ? folder.Text : _settings.EffectiveOutputFolder };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        };
        var folderRow = new Panel { Height = folder.PreferredHeight + 3, Width = 300 };
        // L'ordine conta: l'ultimo aggiunto si aggancia per primo (il pulsante a destra, poi lo spazio, poi la casella)
        folderRow.Controls.Add(folder);
        folderRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 8 });
        folderRow.Controls.Add(browse);
        AddCard("settings.folder", folderRow, stacked: true);
        _apply.Add(() =>
        {
            // Se la cartella non è cambiata, una cartella bloccata resta bloccata: va scelta di nuovo per renderla fidata
            string chosen = folder.Text.Trim();
            if (!_settings.OutputFolderBlocked || chosen != _settings.OutputFolder) _settings.SetOutputFolder(chosen);
        });

        var template = new TextBox { Text = _settings.FileNameTemplate, Width = 300 };
        var templateCard = AddCard("settings.template", template, stacked: true);
        _apply.Add(() => _settings.FileNameTemplate = template.Text.Trim());
        void UpdatePreview()
        {
            var context = new FileNameContext(DateTime.Now, L.T("settings.sampleTitle"), "app", 1280, 720, _settings.Counter);
            templateCard.Description = FileNameTemplate.Expand(template.Text, context) + ".png   ·   {yyyy} {MM} {dd} {HH} {mm} {ss} {title} {process} {num:000} {user} {machine} {w} {h}";
        }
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
            v => _settings.SetAutoDelete(int.Parse(v, System.Globalization.CultureInfo.InvariantCulture)), L.T("settings.autoDeleteNote"));
    }

    private void BuildOcr()
    {
        NewPage("settings.ocr");
        var languages = WindowsOcr.AvailableLanguages();
        string[] ids = ["", .. languages.Select(l => l.Tag)];
        string[] names = [L.T("settings.ocrAuto"), .. languages.Select(l => $"{l.Name} ({l.Tag})")];
        var language = AddRow("settings.ocrLanguage", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 });
        language.Items.AddRange(names);
        language.SelectedIndex = Math.Max(0, Array.FindIndex(ids, id => id.Equals(_settings.OcrLanguage, StringComparison.OrdinalIgnoreCase)));
        _apply.Add(() => _settings.OcrLanguage = ids[language.SelectedIndex]);
        BuildEnhancedOcr(() => ids[language.SelectedIndex], language);
        AddNote(L.T(languages.Count == 0 ? "ocr.noLanguage" : "settings.ocrNote"));
    }

    /// <summary>
    /// La scheda del riconoscimento migliorato (PP-OCRv5). Attivandolo scarica i modelli per la lingua scelta, li prova su
    /// questo PC e dice com'è andata; se non funziona l'interruttore torna spento. Spento e salvato, i modelli si tolgono.
    /// </summary>
    private void BuildEnhancedOcr(Func<string> selectedLanguage, ComboBox language)
    {
        string folder = PaddleModels.Folder(_settings);
        string hardware = L.T("ocrPlus.hardware", OcrHardware.CpuName(), OcrHardware.Threads, Math.Round(OcrHardware.RamGb));
        var toggle = new ToggleSwitch { Checked = _settings.OcrEnhanced, AccessibleName = L.T("ocrPlus.title") };
        var card = AddCard("ocrPlus.title", toggle);
        bool busy = false, reverting = false;

        string Idle()
        {
            if (!OnnxRuntime.IsPresent) return L.T("ocrPlus.noRuntime");
            var model = PaddleModels.ForLanguage(selectedLanguage());
            long bytes = PaddleModels.DownloadSize(folder, model);
            string estimate = L.T(OcrHardware.Estimate() == OcrSpeed.VerySlow ? "ocrPlus.estimateVerySlow" : "ocrPlus.estimateSlower");
            string download = bytes > 0 ? L.T("ocrPlus.download", Math.Max(1, (int)Math.Round(bytes / 1048576d))) : L.T("ocrPlus.downloaded");
            return L.T("ocrPlus.about") + " " + download + "\n" + hardware + " " + estimate;
        }

        void Show(string text, bool error = false)
        {
            if (card.IsDisposed) return;
            card.DescriptionColor = error ? Color.FromArgb(Theme.Current.Dark ? unchecked((int)0xFFFF99A4) : unchecked((int)0xFFC42B1C)) : null;
            card.Description = text;
        }

        async Task EnsureAsync()
        {
            if (busy) return;
            busy = true;
            toggle.Enabled = language.Enabled = false;
            var model = PaddleModels.ForLanguage(selectedLanguage());
            try
            {
                var progress = new Progress<double>(value => Show(L.T("ocrPlus.downloading", (int)Math.Round(value * 100))));
                if (!PaddleModels.IsInstalled(folder, model))
                {
                    Show(L.T("ocrPlus.downloading", 0));
                    await PaddleModels.InstallAsync(folder, model, progress, _ocrInstall.Token);
                }
                Show(L.T("ocrPlus.testing"));
                var result = await OcrHardware.BenchmarkAsync(folder, model, selectedLanguage());
                string verdict = L.T(OcrHardware.Classify(result.EnhancedMs) switch
                {
                    OcrSpeed.Fast => "ocrPlus.fast",
                    OcrSpeed.Slower => "ocrPlus.slower",
                    _ => "ocrPlus.verySlow",
                });
                string times = result.WindowsMs > 0
                    ? L.T("ocrPlus.times", Seconds(result.EnhancedMs), Seconds(result.WindowsMs))
                    : L.T("ocrPlus.time", Seconds(result.EnhancedMs));
                Log.Info($"PP-OCRv5 ({model.Id}) provato: {result.EnhancedMs} ms, Windows {result.WindowsMs} ms, ONNX Runtime {OnnxRuntime.Version}");
                Show(verdict + " " + times + "\n" + hardware);
            }
            catch (OperationCanceledException)
            {
                // Le impostazioni si sono chiuse durante lo scaricamento
            }
            catch (Exception ex)
            {
                Log.Error("Riconoscimento migliorato non installato", ex);
                string reason = ex is HttpRequestException or TaskCanceledException ? L.T("ocrPlus.noNetwork") : ex.Message;
                if (!toggle.IsDisposed)
                {
                    reverting = true;
                    toggle.Checked = false;
                    reverting = false;
                }
                Show(L.T("ocrPlus.failed", reason), error: true);
            }
            finally
            {
                busy = false;
                if (!toggle.IsDisposed) toggle.Enabled = OnnxRuntime.IsPresent;
                if (!language.IsDisposed) language.Enabled = true;
            }
        }

        toggle.Enabled = OnnxRuntime.IsPresent;
        if (!OnnxRuntime.IsPresent) toggle.Checked = false;
        card.Description = toggle.Checked && PaddleModels.IsInstalled(folder, PaddleModels.ForLanguage(selectedLanguage()))
            ? L.T("ocrPlus.active") + "\n" + hardware
            : Idle();
        toggle.CheckedChanged += async (_, _) =>
        {
            if (reverting) return;
            if (toggle.Checked) await EnsureAsync();
            else Show(Idle());
        };
        // Un'altra lingua può volere un altro modello
        language.SelectedIndexChanged += async (_, _) =>
        {
            if (toggle.Checked) await EnsureAsync();
            else Show(Idle());
        };
        _apply.Add(() =>
        {
            _settings.OcrEnhanced = toggle.Checked && OnnxRuntime.IsPresent;
            if (_settings.OcrEnhanced) return;
            try
            {
                PaddleModels.Remove(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Modelli PP-OCRv5 non tolti: " + ex.Message);
            }
        });
    }

    private static string Seconds(long milliseconds) => (milliseconds / 1000d).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);

    private const string AuthorEmail = "baleight2@gmail.com";
    private const string GitHubUrl = "https://github.com/baleight/SnapEight";

    private void BuildAbout()
    {
        NewPage("settings.about");
        AddNote("SnapEight\n" + L.T("about.tagline"));
        AddRow("about.version", ValueLabel(UpdateChecker.CurrentVersion().ToString()));
        AddRow("about.author", ValueLabel("baleight"));
        AddRow("about.email", Link(AuthorEmail, "mailto:" + AuthorEmail));
        AddRow("about.github", Link("github.com/baleight/SnapEight", GitHubUrl));
        // Pacchetto del Microsoft Store: aggiorna lo Store, niente controllo né download dell'installer
        if (AppChannel.IsStore)
        {
            AddCard("about.releases", null, L.T("about.storeUpdates"));
            return;
        }
        AddRow("about.releases", Link(L.T("about.releasesLink"), GitHubUrl + "/releases"));

        var check = new Button { Text = L.T("about.checkUpdates"), AutoSize = true, MinimumSize = new Size(0, 30) };
        var status = AddCard("", check, stacked: true);
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            status.Description = L.T("about.checking");
            try
            {
                var update = await UpdateChecker.CheckAsync();
                if (update is null) status.Description = L.T("about.upToDate");
                else if (_installUpdate is null) status.Description = L.T("about.newVersion", update.Version.ToString());
                else
                {
                    // Trovata una versione nuova: si scarica subito; se l'installer parte, SnapEight si chiude da solo
                    status.Description = L.T("about.downloading", update.Version.ToString());
                    string? error = await _installUpdate(update);
                    if (status.IsDisposed) return;
                    status.Description = error ?? L.T("about.installing");
                }
            }
            catch (Exception ex)
            {
                Log.Error("Controllo aggiornamenti dalle impostazioni fallito", ex);
                if (status.IsDisposed) return;
                status.Description = L.T("about.checkFailed");
            }
            if (!check.IsDisposed) check.Enabled = true;
        };
    }

    private static Label ValueLabel(string text) => new() { Text = text, AutoSize = true, ForeColor = Theme.Current.Muted, UseMnemonic = false };

    private static LinkLabel Link(string text, string target)
    {
        var link = new LinkLabel { Text = text, AutoSize = true,
            LinkColor = Theme.Current.Accent, ActiveLinkColor = Theme.Current.Accent, VisitedLinkColor = Theme.Current.Accent, LinkBehavior = LinkBehavior.HoverUnderline };
        link.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("Apertura del collegamento fallita", ex); }
        };
        return link;
    }
}

/// <summary>Una sezione delle impostazioni: titolo (nella finestra) e schede in colonna, larghe quanto la pagina, con lo scorrimento.</summary>
internal sealed class SettingsPage : Panel
{
    private readonly Label? _heading;
    private bool _arranging;

    public SettingsPage(string? heading, Color back, Padding padding)
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Visible = false;
        BackColor = back;
        Padding = padding;
        HandleCreated += (_, _) => Native.Dwm.SetScrollBarTheme(Handle, Theme.Current.Dark);
        if (heading is null) return;
        _heading = new Label { Text = heading, AutoSize = true, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 15f), ForeColor = Theme.Current.Text };
        Controls.Add(_heading);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Arrange();
    }

    private void Arrange()
    {
        if (_arranging) return;
        _arranging = true;
        try
        {
            int unit = Math.Max(1, DeviceDpi / 96);
            // Se compare la barra di scorrimento la pagina si stringe: un secondo giro rimette le schede a misura
            for (int pass = 0; pass < 2; pass++)
            {
                int width = ClientSize.Width - Padding.Horizontal;
                if (width <= 0) return;
                var scroll = AutoScrollPosition;
                int y = Padding.Top;
                if (_heading is not null)
                {
                    _heading.Location = new Point(Padding.Left - 4 * unit + scroll.X, y + scroll.Y);
                    y += _heading.Height + 12 * unit;
                }
                foreach (var card in Controls.OfType<SettingCard>())
                {
                    card.Fit(width);
                    card.Location = new Point(Padding.Left + scroll.X, y + scroll.Y);
                    if (card.Height > 0) y += card.Height + 4 * unit;
                }
                AutoScrollMinSize = new Size(0, y + Padding.Bottom);
                if (ClientSize.Width - Padding.Horizontal == width) break;
            }
        }
        finally
        {
            _arranging = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _heading?.Font.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Una riga delle impostazioni, come le schede delle Impostazioni di Windows 11: nome e descrizione a sinistra, controllo a destra
/// (o sotto il nome, se è largo o lo spazio è poco). <c>plain</c>: solo testo secondario, senza fondo né bordo.
/// L'altezza la decide <see cref="Fit"/> dalla larghezza, perché i testi vanno a capo.
/// </summary>
internal sealed class SettingCard : Panel
{
    private const TextFormatFlags TextFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;

    private readonly string _title;
    private readonly Control? _editor;
    private readonly Color _pageBack;
    private readonly bool _stacked, _plain, _compact;
    private string _description;
    private Rectangle _titleArea, _descriptionArea;

    public SettingCard(string title, string description, Control? editor, Color pageBack, bool stacked, bool plain, bool compact)
    {
        _title = title;
        _description = description;
        _editor = editor;
        _pageBack = pageBack;
        _stacked = stacked;
        _plain = plain;
        _compact = compact;
        // Il fondo della scheda vale per i controlli che ci stanno sopra; gli angoli li ridipinge OnPaint
        BackColor = plain ? pageBack : Theme.Current.Card;
        ForeColor = Theme.Current.Text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        if (editor is not null) Controls.Add(editor);
        // Tutta la scheda fa da interruttore
        if (editor is ToggleSwitch toggle) Click += (_, _) => toggle.Toggle();
    }

    /// <summary>Colore della descrizione al posto di quello secondario (per un avviso).</summary>
    public Color? DescriptionColor { get; set; }

    /// <summary>Il testo secondario; cambiarlo rifà la disposizione della pagina.</summary>
    public string Description
    {
        get => _description;
        set
        {
            if (value == _description) return;
            _description = value;
            Parent?.PerformLayout();
            Invalidate();
        }
    }

    private int Measure(string text, int width) =>
        text.Length == 0 ? 0 : TextRenderer.MeasureText(text, Font, new Size(Math.Max(1, width), int.MaxValue), TextFlags).Height;

    /// <summary>Dispone testo e controllo dentro <paramref name="width"/> pixel e si dà l'altezza che serve (0 se non c'è nulla da mostrare).</summary>
    public void Fit(int width)
    {
        int Unit(int value) => value * DeviceDpi / 96;
        bool hasText = _title.Length > 0 || _description.Length > 0;
        if (!hasText && _editor is null)
        {
            Size = new Size(width, 0);
            return;
        }
        int padX = Unit(_plain ? 4 : 16), padY = Unit(_plain ? 6 : 10), gap = Unit(16);
        int inner = Math.Max(1, width - padX * 2);
        if (_editor is ToggleSwitch toggle) toggle.FitSize(showText: !_compact);
        // Un'etichetta che si dimensiona da sola può non averlo ancora fatto: serve la misura vera per centrarla
        if (_editor is Label { AutoSize: true } label) label.Size = label.PreferredSize;
        // Il controllo va sotto il nome se è chiesto, se non c'è testo accanto o se accanto resterebbe troppo poco spazio
        bool stacked = _editor is not null && (_stacked || !hasText || inner - _editor.Width - gap < Unit(110));
        int textWidth = _editor is null || stacked ? inner : inner - _editor.Width - gap;
        int titleHeight = Measure(_title, textWidth), descriptionHeight = Measure(_description, textWidth);
        int height;
        if (stacked && _editor is not null)
        {
            int y = padY;
            _titleArea = new Rectangle(padX, y, textWidth, titleHeight);
            if (titleHeight > 0) y += titleHeight + Unit(6);
            if (_editor is TextBox or Panel) _editor.Width = inner;
            _editor.Location = new Point(padX, y);
            y += _editor.Height;
            if (descriptionHeight > 0) y += Unit(6);
            _descriptionArea = new Rectangle(padX, y, textWidth, descriptionHeight);
            height = y + descriptionHeight + padY;
        }
        else
        {
            int textHeight = titleHeight + (titleHeight > 0 && descriptionHeight > 0 ? Unit(2) : 0) + descriptionHeight;
            int minimum = _plain ? 0 : Unit(_compact ? 48 : 60);
            height = Math.Max(minimum, Math.Max(textHeight, _editor?.Height ?? 0) + padY * 2);
            int y = (height - textHeight) / 2;
            _titleArea = new Rectangle(padX, y, textWidth, titleHeight);
            _descriptionArea = new Rectangle(padX, y + textHeight - descriptionHeight, textWidth, descriptionHeight);
            if (_editor is not null) _editor.Location = new Point(width - padX - _editor.Width, (height - _editor.Height) / 2);
        }
        Size = new Size(width, height);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        g.Clear(_pageBack);
        if (Height <= 0) return;
        if (!_plain)
        {
            float radius = Theme.ControlRadius * DeviceDpi / 96f;
            var area = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.FillRound(g, p.Card, area, radius);
            Theme.DrawRound(g, p.Line, area, radius);
        }
        if (_title.Length > 0) TextRenderer.DrawText(g, _title, Font, _titleArea, p.Text, TextFlags);
        if (_description.Length > 0) TextRenderer.DrawText(g, _description, Font, _descriptionArea, DescriptionColor ?? p.Muted, TextFlags);
    }
}

/// <summary>
/// L'interruttore di Windows 11 (40 × 20 px): pieno d'accento col pallino a destra quando è attivo, solo contorno quando non lo è,
/// con "Attivato" / "Disattivato" accanto. Si usa con mouse e Spazio, e si presenta come casella di controllo ai lettori di schermo.
/// </summary>
internal sealed class ToggleSwitch : Control
{
    private bool _checked, _hover, _showText = true;

    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        Font = SystemFonts.MessageBoxFont;
        FitSize(true);
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (value == _checked) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }

    public void Toggle()
    {
        Checked = !Checked;
        if (CanFocus) Focus();
    }

    private int Unit(int value) => value * DeviceDpi / 96;

    /// <summary>La misura giusta per l'interruttore, con o senza il testo dello stato (largo quanto il più lungo dei due).</summary>
    public void FitSize(bool showText)
    {
        _showText = showText;
        int text = 0;
        if (showText)
        {
            text = Math.Max(TextRenderer.MeasureText(L.T("toggle.on"), Font).Width, TextRenderer.MeasureText(L.T("toggle.off"), Font).Width) + Unit(8);
        }
        Size = new Size(text + Unit(44), Unit(24));
    }

    // La misura dipende solo dai DPI: il ridimensionamento automatico di WinForms la raddoppierebbe
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
    }

    protected override void OnClick(EventArgs e)
    {
        Toggle();
        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space)
        {
            Toggle();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Theme.Current;
        var g = e.Graphics;
        var back = Theme.Behind(this);
        g.Clear(back);
        float unit = DeviceDpi / 96f;
        var track = new RectangleF(Width - 42 * unit, (Height - 20 * unit) / 2f, 40 * unit, 20 * unit);
        float knob = (_hover ? 14 : 12) * unit;
        var state = g.Save();
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (_checked)
        {
            Theme.FillRound(g, _hover ? p.AccentHover : p.Accent, track, track.Height / 2);
            using var dot = new SolidBrush(p.AccentText);
            g.FillEllipse(dot, track.Right - 4 * unit - (12 * unit + knob) / 2, track.Y + (track.Height - knob) / 2, knob, knob);
        }
        else
        {
            if (_hover) Theme.FillRound(g, p.Hover, track, track.Height / 2);
            var outline = RectangleF.Inflate(track, -0.5f, -0.5f);
            Theme.DrawRound(g, Theme.Blend(back, p.Text, 0.55f), outline, outline.Height / 2);
            using var dot = new SolidBrush(Theme.Blend(back, p.Text, 0.75f));
            g.FillEllipse(dot, track.X + 4 * unit + (12 * unit - knob) / 2, track.Y + (track.Height - knob) / 2, knob, knob);
        }
        g.Restore(state);
        if (Focused && ShowFocusCues)
        {
            var ring = RectangleF.Inflate(track, 1.5f * unit, 1.5f * unit);
            Theme.DrawRound(g, p.Text, ring, ring.Height / 2);
        }
        if (_showText)
        {
            var area = new Rectangle(0, 0, (int)(track.X - 8 * unit), Height);
            TextRenderer.DrawText(g, L.T(_checked ? "toggle.on" : "toggle.off"), Font, area, p.Muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SwitchAccessible(this);

    private sealed class SwitchAccessible(ToggleSwitch owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleStates State => base.State | (owner.Checked ? AccessibleStates.Checked : AccessibleStates.None);
        public override string DefaultAction => L.T(owner.Checked ? "toggle.off" : "toggle.on");
        public override void DoDefaultAction() => owner.Toggle();
    }
}

/// <summary>
/// Una voce della navigazione delle impostazioni: quella attiva ha il fondo appena più chiaro e la barretta d'accento
/// (a sinistra nella colonna della finestra, sotto nella riga dello storico).
/// </summary>
internal sealed class NavItem : Control
{
    private readonly string _fullText, _shortText;
    private readonly bool _vertical;
    private readonly Font? _activeFont;
    private int _pad = 18;
    private bool _active, _hover;

    /// <param name="shortText">Nome alternativo più corto, per quando la riga delle sezioni è stretta.</param>
    /// <param name="vertical">Voce della colonna a sinistra (larga quanto la colonna) invece che della riga in alto.</param>
    public NavItem(string text, string? shortText = null, bool vertical = false)
    {
        Text = _fullText = text;
        _shortText = string.IsNullOrEmpty(shortText) ? text : shortText;
        _vertical = vertical;
        Font = SystemFonts.MessageBoxFont;
        // Nella colonna c'è spazio: la voce attiva è in grassetto; nella riga no, perché cambierebbe larghezza
        if (vertical) _activeFont = new Font(Font, FontStyle.Bold);
        Margin = new Padding(1, 1, 1, vertical ? 3 : 1);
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

    public override Size GetPreferredSize(Size proposedSize) =>
        new(WidthFor(Text, _pad), _vertical ? Unit(36) : TextRenderer.MeasureText(Text, Font).Height + Unit(16));

    private int WidthFor(string text, int pad) => TextRenderer.MeasureText(text, Font).Width + Unit(pad);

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
        g.Clear(BackColor);
        float unit = DeviceDpi / 96f;
        var area = new RectangleF(0, 0, Width, Height);
        if (_active) Theme.FillRound(g, p.SelectedOn(BackColor), area, Theme.ControlRadius * unit);
        else if (_hover) Theme.FillRound(g, p.Hover, area, Theme.ControlRadius * unit);
        if (_active && _vertical) Theme.AccentBar(g, area, unit);
        else if (_active)
        {
            float length = Math.Min(16 * unit, Width - 8 * unit);
            Theme.FillRound(g, p.Accent, new RectangleF((Width - length) / 2, Height - 3 * unit, length, 3 * unit), 1.5f * unit);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        if (_vertical)
        {
            int x = Unit(12);
            TextRenderer.DrawText(g, Text, _active ? _activeFont! : Font, new Rectangle(x, 0, Width - x, Height), p.Text, flags | TextFormatFlags.Left);
        }
        else TextRenderer.DrawText(g, Text, Font, ClientRectangle, p.Text, flags | TextFormatFlags.HorizontalCenter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _activeFont?.Dispose();
        base.Dispose(disposing);
    }
}
