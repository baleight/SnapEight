using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SnapEight.App;
using SnapEight.Capture;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Ocr;
using SnapEight.Output;
using Color = System.Drawing.Color;

namespace SnapEight.Settings;

/// <summary>Una riga delle impostazioni: nome e descrizione a sinistra, controllo a destra oppure sotto.</summary>
internal sealed class SettingCard : Border
{
    private readonly TextBlock _description;

    public SettingCard(string title, string description, Control? editor, bool stacked)
    {
        var p = AppTheme.Current;
        Background = AppTheme.Brush(p.Card);
        BorderBrush = AppTheme.Brush(p.Line);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(AppTheme.ControlRadius);
        Padding = new Thickness(16, 10);
        MinHeight = 52;
        _description = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = AppTheme.Brush(p.Muted), Margin = new Thickness(0, title.Length > 0 ? 3 : 0, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (title.Length > 0) texts.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        texts.Children.Add(_description);
        Describe(description);
        if (editor is null) Child = texts;
        else if (stacked)
        {
            editor.Margin = new Thickness(0, 8, 0, 0);
            Child = new StackPanel { Children = { texts, editor } };
        }
        else
        {
            editor.Margin = new Thickness(16, 0, 0, 0);
            Child = new DockPanel { Children = { editor.Docked(Dock.Right), texts } };
        }
    }

    public void Describe(string text, bool error = false)
    {
        _description.Text = text;
        _description.IsVisible = text.Length > 0;
        _description.Foreground = AppTheme.Brush(error ? AppTheme.Current.Danger : AppTheme.Current.Muted);
    }
}

/// <summary>
/// Finestra delle impostazioni: sezioni a sinistra, schede a destra, Annulla e Salva in basso. Le modifiche valgono solo
/// dopo Salva; Invio e Ctrl+S salvano, Esc annulla, Ctrl+Tab cambia sezione.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private static readonly string[] DestinationIds = ["Picker", "Editor", "File", "SaveAs", "Clipboard"];
    private const string GitHubUrl = "https://github.com/baleight/SnapEight", AuthorEmail = "baleight2@gmail.com";

    private readonly AppSettings _settings;
    private readonly StackPanel _nav = new() { Width = 184, Margin = new Thickness(8, 12, 8, 8), Spacing = 4 };
    private readonly Panel _host = new();
    private readonly List<(UiButton Item, ScrollViewer Page)> _pages = [];
    private readonly List<Action> _apply = [];
    private readonly CancellationTokenSource _ocrInstall = new();
    private StackPanel _page = null!;

    /// <summary>Vero se l'utente ha scelto Salva.</summary>
    public bool Accepted { get; private set; }

    public SettingsWindow(AppSettings settings, bool about = false)
    {
        _settings = settings;
        Title = L.T("settings.title") + " - SnapEight";
        Ui.StyleWindow(this);
        Ui.FixSize(this, 780, 580);

        BuildGeneral();
        BuildCapture();
        BuildHotkeys();
        BuildOutput();
        BuildOcr();
        BuildAbout();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 24, 12) };
        buttons.Children.Add(new UiButton(null, L.T("dialog.cancel"), Close, ButtonKind.Standard) { MinWidth = 96 });
        buttons.Children.Add(new UiButton(null, L.T("settings.save"), Save, ButtonKind.Primary) { MinWidth = 96 });
        Content = new DockPanel { Children = { buttons.Docked(Dock.Bottom), _nav.Docked(Dock.Left), _host } };
        ShowPage(about ? _pages.Count - 1 : 0);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter || (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)) Save();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Tab || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _pages.Count - 1 : 1;
            ShowPage((_pages.FindIndex(p => p.Item.Checked) + step) % _pages.Count);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Closed += (_, _) => _ocrInstall.Cancel();
    }

    private void Save()
    {
        Accepted = true;
        Close();
    }

    /// <summary>Copia i valori dei controlli nelle impostazioni (da chiamare dopo Salva).</summary>
    public void ApplyChanges() => _apply.ForEach(apply => apply());

    internal int PageCount => _pages.Count;

    internal void ShowPage(int index)
    {
        for (int i = 0; i < _pages.Count; i++) _pages[i].Page.IsVisible = _pages[i].Item.Checked = i == index;
    }

    // ---- costruzione delle sezioni ------------------------------------------------------------

    private void NewPage(string key)
    {
        _page = new StackPanel { Spacing = 4, Margin = new Thickness(16, 10, 24, 8) };
        _page.Children.Add(new TextBlock { Text = L.T(key), FontSize = 20, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 10) });
        int index = _pages.Count;
        var label = new TextBlock { Text = L.T(key), Margin = new Thickness(14, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        var item = new UiButton(label, null, () => ShowPage(index), back: AppTheme.Current.Background, bar: true)
        {
            Height = 36, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        _nav.Children.Add(item);
        var scroll = new ScrollViewer { Content = _page };
        _host.Children.Add(scroll);
        _pages.Add((item, scroll));
    }

    private SettingCard AddCard(string labelKey, Control? editor, string description = "", bool stacked = false)
    {
        var card = new SettingCard(labelKey.Length > 0 ? L.T(labelKey) : "", description, editor, stacked);
        _page.Children.Add(card);
        return card;
    }

    private void AddNote(string text) => _page.Children.Add(new SelectableTextBlock
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = AppTheme.Brush(AppTheme.Current.Muted), Margin = new Thickness(4, 8, 4, 4),
    });

    private static ToggleSwitch Toggle(bool value) => new() { IsChecked = value, OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };

    private void AddCheck(string key, bool value, Action<bool> apply)
    {
        var toggle = Toggle(value);
        Avalonia.Automation.AutomationProperties.SetName(toggle, L.T(key));
        AddCard(key, toggle);
        _apply.Add(() => apply(toggle.IsChecked == true));
    }

    private ComboBox AddChoice(string labelKey, string[] ids, string[] names, string value, Action<string> apply, string description = "")
    {
        var combo = Ui.Combo(names, 200);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(ids, id => id.Equals(value, StringComparison.OrdinalIgnoreCase)));
        AddCard(labelKey, combo, description);
        _apply.Add(() => apply(ids[Math.Max(0, combo.SelectedIndex)]));
        return combo;
    }

    private void AddNumber(string labelKey, int min, int max, int value, int increment, Action<int> apply)
    {
        var box = Ui.Number(min, max, value, increment, 130);
        AddCard(labelKey, box);
        _apply.Add(() => apply((int)(box.Value ?? value)));
    }

    private void BuildGeneral()
    {
        NewPage("settings.general");
        AddChoice("settings.language", ["it", "en"], ["Italiano", "English"], _settings.Language, v => _settings.Language = v);
        AddChoice("settings.theme", ["System", "Light", "Dark"], [L.T("settings.themeSystem"), L.T("settings.themeLight"), L.T("settings.themeDark")],
            _settings.Theme, v => _settings.Theme = v);
        AddCheck("settings.autostart", Autostart.Enabled, v =>
        {
            try { Autostart.Enabled = v; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Impostazione dell'avvio automatico fallita", ex); }
        });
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
    }

    // ---- tasti rapidi: li gestisce il compositor -----------------------------------------------

    /// <summary>Il comando da scrivere nella configurazione: il solo nome se è nel PATH.</summary>
    private static string Program => Tools.Find("snapeight") is not null ? "snapeight" : Environment.ProcessPath ?? "snapeight";

    // "Mod" con Stamp: niri usa già Stamp da solo, con Ctrl e con Alt, e un tasto ripetuto blocca la sua configurazione
    private static readonly (string Keys, string Argument)[] Binds =
    [
        ("Mod+Print", "--region"), ("Mod+Shift+Print", "--ocr"), ("Mod+Ctrl+Print", "--window"), ("Mod+Alt+Print", "--fullscreen"),
        ("Mod+Ctrl+Shift+Print", "--scroll"), ("Mod+Alt+Shift+Print", "--last"),
    ];

    private static string KdlText(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    internal static string NiriBinds(string program) =>
        string.Join('\n', Binds.Select(b => $"{b.Keys} {{ spawn {KdlText(program)} {KdlText(b.Argument)}; }}"));

    internal static string NiriRule(string historyTitle) =>
        $$"""
        window-rule {
            match app-id="^snapeight$" title={{KdlText("^" + System.Text.RegularExpressions.Regex.Escape(historyTitle).Replace("\\ ", " ").Replace("\\-", "-") + "$")}}
            open-floating true
            default-floating-position x=12 y=44 relative-to="top-right"
        }
        """;

    private void AddCopyable(string labelKey, string note, string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, FontFamily = new Avalonia.Media.FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.NoWrap, Padding = new Thickness(10, 8) };
        UiButton copy = null!;
        copy = new UiButton(null, L.T("settings.bindsCopy"), async () =>
        {
            await Output.Clipboard.SetTextAsync(text);
            copy.Label!.Text = L.T("settings.copied");
        }, ButtonKind.Standard) { HorizontalAlignment = HorizontalAlignment.Left };
        AddCard(labelKey, new StackPanel { Spacing = 8, Children = { box, copy } }, note, stacked: true);
    }

    private void BuildHotkeys()
    {
        NewPage("settings.hotkeys");
        if (Compositor.IsNiri)
        {
            AddCopyable("settings.binds", L.T("settings.bindsNote"), NiriBinds(Program));
            AddCopyable("settings.rules", L.T("settings.rulesNote"), NiriRule(L.T("history.title")));
        }
        string Line(string key, string argument) => $"{Program} {argument,-13} # {L.T(key)}";
        AddCopyable("settings.commands", L.T("settings.commandsNote"), string.Join('\n',
            Line("tray.region", "--region"), Line("tray.text", "--ocr"), Line("tray.scroll", "--scroll"), Line("tray.lastRegion", "--last"),
            Line("tray.fullScreen", "--fullscreen"), Line("tray.history", "--history"), Line("tray.openClipboard", "--clipboard")));
    }

    // ---- output -------------------------------------------------------------------------------

    private void BuildOutput()
    {
        NewPage("settings.output");
        var checks = DestinationIds.Select(id => new CheckBox
        {
            Content = id == "Picker" ? L.T("settings.picker") : L.T("dest." + id), MinHeight = 28,
            IsChecked = _settings.Destinations.Contains(id, StringComparer.OrdinalIgnoreCase),
        }).ToArray();
        var destinations = new StackPanel();
        destinations.Children.AddRange(checks);
        AddCard("settings.destinations", destinations);
        _apply.Add(() =>
        {
            var chosen = DestinationIds.Where((_, i) => checks[i].IsChecked == true).ToList();
            _settings.Destinations = chosen.Count > 0 ? chosen : [.. AppSettings.DefaultDestinations];
        });

        var folder = new TextBox { Text = _settings.OutputFolder, PlaceholderText = _settings.EffectiveOutputFolder };
        var browse = new UiButton(null, L.T("settings.browse"), async () =>
        {
            string current = string.IsNullOrWhiteSpace(folder.Text) ? _settings.EffectiveOutputFolder : AppSettings.ExpandPath(folder.Text);
            if (await Dialogs.FolderAsync(this, current) is { } chosen) folder.Text = chosen;
        }, ButtonKind.Standard) { Margin = new Thickness(8, 0, 0, 0) };
        AddCard("settings.folder", new DockPanel { Children = { browse.Docked(Dock.Right), folder } }, stacked: true);
        _apply.Add(() => _settings.OutputFolder = folder.Text?.Trim() ?? "");

        var template = new TextBox { Text = _settings.FileNameTemplate };
        var templateCard = AddCard("settings.template", template, stacked: true);
        _apply.Add(() => _settings.FileNameTemplate = string.IsNullOrWhiteSpace(template.Text) ? new AppSettings().FileNameTemplate : template.Text.Trim());
        void UpdatePreview()
        {
            var context = new FileNameContext(DateTime.Now, L.T("settings.sampleTitle"), "app", 1280, 720, _settings.Counter);
            templateCard.Describe(FileNameTemplate.Expand(template.Text ?? "", context) + ".png\n{yyyy} {MM} {dd} {HH} {mm} {ss} {title} {process} {num:000} {user} {machine} {w} {h}");
        }
        template.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        AddChoice("settings.format", ImageWriter.Formats, [.. ImageWriter.Formats.Select(f => f == "jpg" ? "JPEG" : f.ToUpperInvariant())],
            ImageWriter.NormalizeFormat(_settings.Format), v => _settings.Format = v);
        AddNumber("settings.jpegQuality", 1, 100, _settings.JpegQuality, 5, v => _settings.JpegQuality = v);
        AddChoice("settings.fileExists", ["Number", "Overwrite", "Ask"], [L.T("settings.existsNumber"), L.T("settings.existsOverwrite"), L.T("settings.existsAsk")],
            _settings.FileExists, v => _settings.FileExists = v);
        AddCheck("settings.copyPath", _settings.CopyPathToClipboard, v => _settings.CopyPathToClipboard = v);

        string[] days = [.. CaptureCleanup.DayChoices.Select(d => d.ToString(CultureInfo.InvariantCulture))];
        string current = _settings.AutoDeleteDays.ToString(CultureInfo.InvariantCulture);
        bool touched = _settings.AutoDeleteAsked;
        var delete = AddChoice("settings.autoDelete", days, [.. CaptureCleanup.DayChoices.Select(Dialogs.DayName)], days.Contains(current) ? current : "30", v =>
        {
            // Finché l'utente non ha mai scelto, un salvataggio che non tocca questa voce non attiva la pulizia
            if (touched) _settings.SetAutoDelete(int.Parse(v, CultureInfo.InvariantCulture));
        }, L.T("settings.autoDeleteNote"));
        delete.SelectionChanged += (_, _) => touched = true;
    }

    // ---- OCR ----------------------------------------------------------------------------------

    private void BuildOcr()
    {
        NewPage("settings.ocr");
        string[] ids = [""];
        var language = Ui.Combo([L.T("settings.ocrAuto")], 260);
        language.SelectedIndex = 0;
        AddCard("settings.ocrLanguage", language);
        bool ready = false;
        string Selected() => ready ? ids[Math.Max(0, language.SelectedIndex)] : _settings.OcrLanguage;
        _apply.Add(() => _settings.OcrLanguage = Selected());
        BuildEnhancedOcr(Selected, language);
        AddNote(L.T(SystemOcr.IsPresent ? "settings.ocrNote" : "ocr.noEngine"));
        _ = FillAsync();

        async Task FillAsync()
        {
            if (!SystemOcr.IsPresent) return;
            var languages = await SystemOcr.AvailableLanguagesAsync();
            ids = ["", .. languages.Select(l => l.Tag)];
            language.ItemsSource = (string[])[L.T("settings.ocrAuto"), .. languages.Select(l => $"{l.Name} ({l.Tag})")];
            language.SelectedIndex = Math.Max(0, Array.FindIndex(ids, id => id.Equals(_settings.OcrLanguage, StringComparison.OrdinalIgnoreCase)));
            ready = true;
        }
    }

    /// <summary>
    /// La scheda del riconoscimento migliorato (PP-OCRv5). Attivandolo scarica i modelli per la lingua scelta, li prova su
    /// questo PC e dice com'è andata; se non funziona l'interruttore torna spento. Spento e salvato, i modelli si tolgono.
    /// </summary>
    private void BuildEnhancedOcr(Func<string> selectedLanguage, ComboBox language)
    {
        string folder = PaddleModels.Folder(_settings);
        string hardware = L.T("ocrPlus.hardware", OcrHardware.CpuName(), OcrHardware.Threads, Math.Round(OcrHardware.RamGb));
        bool present = OnnxRuntime.IsPresent;
        var toggle = Toggle(_settings.OcrEnhanced && present);
        toggle.IsEnabled = present;
        var card = AddCard("ocrPlus.title", toggle);
        bool busy = false, reverting = false;

        string Idle()
        {
            if (!present) return L.T("ocrPlus.noRuntime");
            long bytes = PaddleModels.DownloadSize(folder, PaddleModels.ForLanguage(selectedLanguage()));
            string estimate = L.T(OcrHardware.Estimate() == OcrSpeed.VerySlow ? "ocrPlus.estimateVerySlow" : "ocrPlus.estimateSlower");
            string download = bytes > 0 ? L.T("ocrPlus.download", Math.Max(1, (int)Math.Round(bytes / 1048576d))) : L.T("ocrPlus.downloaded");
            return L.T("ocrPlus.about") + " " + download + "\n" + hardware + " " + estimate;
        }

        async Task EnsureAsync()
        {
            if (busy) return;
            busy = true;
            toggle.IsEnabled = language.IsEnabled = false;
            var model = PaddleModels.ForLanguage(selectedLanguage());
            try
            {
                var progress = new Progress<double>(value => card.Describe(L.T("ocrPlus.downloading", (int)Math.Round(value * 100))));
                if (!PaddleModels.IsInstalled(folder, model))
                {
                    card.Describe(L.T("ocrPlus.downloading", 0));
                    await PaddleModels.InstallAsync(folder, model, progress, _ocrInstall.Token);
                }
                card.Describe(L.T("ocrPlus.testing"));
                var result = await OcrHardware.BenchmarkAsync(folder, model, selectedLanguage());
                string verdict = L.T(OcrHardware.Classify(result.EnhancedMs) switch
                {
                    OcrSpeed.Fast => "ocrPlus.fast",
                    OcrSpeed.Slower => "ocrPlus.slower",
                    _ => "ocrPlus.verySlow",
                });
                string times = result.SystemMs > 0
                    ? L.T("ocrPlus.times", Seconds(result.EnhancedMs), Seconds(result.SystemMs))
                    : L.T("ocrPlus.time", Seconds(result.EnhancedMs));
                Log.Info($"PP-OCRv5 ({model.Id}) provato: {result.EnhancedMs} ms, Tesseract {result.SystemMs} ms, ONNX Runtime {OnnxRuntime.Version}");
                card.Describe(verdict + " " + times + "\n" + hardware);
            }
            catch (OperationCanceledException) when (_ocrInstall.IsCancellationRequested)
            {
                // Le impostazioni si sono chiuse durante lo scaricamento
            }
            catch (Exception ex)
            {
                Log.Error("Riconoscimento migliorato non installato", ex);
                string reason = ex is HttpRequestException or TaskCanceledException ? L.T("ocrPlus.noNetwork") : ex.Message;
                reverting = true;
                toggle.IsChecked = false;
                reverting = false;
                card.Describe(L.T("ocrPlus.failed", reason), error: true);
            }
            finally
            {
                busy = false;
                toggle.IsEnabled = language.IsEnabled = true;
            }
        }

        card.Describe(toggle.IsChecked == true && PaddleModels.IsInstalled(folder, PaddleModels.ForLanguage(selectedLanguage()))
            ? L.T("ocrPlus.active") + "\n" + hardware
            : Idle());
        toggle.IsCheckedChanged += async (_, _) =>
        {
            if (reverting) return;
            if (toggle.IsChecked == true) await EnsureAsync();
            else card.Describe(Idle());
        };
        // Un'altra lingua può volere un altro modello
        language.SelectionChanged += async (_, _) =>
        {
            if (language.SelectedIndex < 0 || PaddleModels.IsInstalled(folder, PaddleModels.ForLanguage(selectedLanguage()))) return;
            if (toggle.IsChecked == true) await EnsureAsync();
            else card.Describe(Idle());
        };
        _apply.Add(() =>
        {
            _settings.OcrEnhanced = toggle.IsChecked == true && present;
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

    private static string Seconds(long milliseconds) => (milliseconds / 1000d).ToString("0.0", CultureInfo.CurrentCulture);

    private void BuildAbout()
    {
        NewPage("settings.about");
        AddNote("SnapEight\n" + L.T("about.tagline"));
        AddCard("about.version", Ui.Text(typeof(SettingsWindow).Assembly.GetName().Version!.ToString(3), AppTheme.Current.Muted));
        AddCard("about.author", Ui.Text("baleight", AppTheme.Current.Muted));
        AddCard("about.email", Link(AuthorEmail, "mailto:" + AuthorEmail));
        AddCard("about.github", Link("github.com/baleight/SnapEight", GitHubUrl));
        AddCard("about.releases", Link(L.T("about.releasesLink"), GitHubUrl + "/releases"));
    }

    private static UiButton Link(string text, string target)
    {
        var button = new UiButton(null, text, () => Tools.Start("xdg-open", target));
        button.Label!.Foreground = AppTheme.Brush(AppTheme.Current.Accent);
        button.Cursor = new Cursor(StandardCursorType.Hand);
        return button;
    }
}
