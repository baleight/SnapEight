using System.Diagnostics;
using SnapEight.Capture;
using SnapEight.Capture.Overlay;
using SnapEight.Native;
using SnapEight.Editor;
using SnapEight.Ocr;
using SnapEight.Localization;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.App;

/// <summary>Il centro dell'applicazione: impostazioni, hotkey, tray ed esecuzione dei comandi.</summary>
internal sealed class AppController : ApplicationContext
{
    private readonly HotkeyService _hotkeys = new();
    private readonly TrayApp _tray;
    private readonly CaptureController _capture;
    private readonly System.Windows.Forms.Timer _prewarmTimer = new() { Interval = 1500 };
    private readonly System.Windows.Forms.Timer _trimTimer = new() { Interval = 4000 };
    private bool _settingsOpen;
    private HistoryForm? _history;
    private long _historyClosedAt;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 20000 };
    private readonly System.Windows.Forms.Timer _cleanupTimer = new();
    private static readonly TimeSpan CleanupEvery = TimeSpan.FromHours(6);

    public AppSettings Settings { get; }

    public AppController(AppSettings settings, string[] args)
    {
        Settings = settings;
        _tray = new TrayApp(this);
        _capture = new CaptureController(this);
        RegisterHotkeys(notify: true);
        _prewarmTimer.Tick += (_, _) => Prewarm();
        _trimTimer.Tick += (_, _) => TrimMemory();
        if (args.Length == 0 || args.Contains("--autostart")) _prewarmTimer.Start();
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Stop();
            await CheckForUpdatesAsync();
        };
        if ((args.Length == 0 || args.Contains("--autostart")) && UpdateChecker.IsDue(settings)) _updateTimer.Start();

        if (settings.MoveOldCaptures)
        {
            int moved = CaptureCleanup.MoveOldCaptures(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"), AppSettings.DefaultOutputFolder);
            Log.Info($"Catture spostate da Immagini\\Screenshots a {AppSettings.DefaultOutputFolder}: {moved}");
        }
        _cleanupTimer.Tick += async (_, _) =>
        {
            _cleanupTimer.Stop();
            await CaptureCleanup.RunAsync(Settings);
            ScheduleCleanup(CleanupEvery);
        };
        ScheduleCleanup(TimeSpan.FromMinutes(1));
        HandleArgs(args);
    }

    /// <summary>La prossima pulizia automatica della cartella catture fra <paramref name="delay"/> (poi ogni 6 ore).</summary>
    private void ScheduleCleanup(TimeSpan delay)
    {
        _cleanupTimer.Stop();
        _cleanupTimer.Interval = (int)delay.TotalMilliseconds;
        _cleanupTimer.Start();
    }

    /// <summary>
    /// Chi non ha scelto nell'installer (aggiornamento silenzioso, versione portable) sceglie qui, una volta sola, dopo
    /// quanti giorni le catture vanno nel Cestino: 30 già selezionati. Prima della scelta non si cancella niente.
    /// </summary>
    public void OfferAutoDelete()
    {
        if (Settings.AutoDeleteAsked) return;
        using (var form = new AutoDeleteForm(Settings.EffectiveOutputFolder, Settings.AutoDeleteDays, _tray.AppIcon))
        {
            form.ShowDialog();
            Settings.SetAutoDelete(form.ChosenDays);
        }
        Settings.Save();
        Log.Info("Pulizia automatica scelta all'avvio: " + Settings.AutoDeleteDays + " giorni");
        ScheduleCleanup(TimeSpan.FromSeconds(10));
    }

    /// <summary>Cerca una release più recente; se c'è, avvisa dal tray e al clic scarica e avvia l'installer.</summary>
    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var update = await UpdateChecker.CheckAsync();
            Settings.LastUpdateCheck = DateTime.UtcNow.ToString("O");
            Settings.Save();
            if (update is null)
            {
                Log.Info("Aggiornamenti: nessuna versione nuova");
                return;
            }
            Log.Info("Aggiornamenti: disponibile la versione " + update.Version);
            _tray.ShowBalloon(L.T("update.title"), L.T("update.available", update.Version.ToString()), () => _ = InstallUpdateAsync(update));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            Log.Warn("Controllo aggiornamenti non riuscito: " + ex.Message);
        }
    }

    /// <summary>
    /// Scarica, verifica e avvia l'installer, poi chiude SnapEight. Restituisce null se l'installer è partito, altrimenti il
    /// messaggio d'errore; con <paramref name="balloons"/> avanzamento ed errori compaiono anche dal tray.
    /// </summary>
    internal async Task<string?> InstallUpdateAsync(UpdateChecker.UpdateInfo update, bool balloons = true)
    {
        if (AppChannel.IsStore) return L.T("about.storeUpdates");
        string error;
        try
        {
            if (balloons) _tray.ShowBalloon(L.T("update.title"), L.T("update.downloading"));
            await UpdateChecker.DownloadAndStartAsync(update);
            Execute(AppCommand.Exit);
            return null;
        }
        catch (InvalidDataException ex) when (ex.Message == "firma non valida")
        {
            error = L.T("update.badSignature");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Aggiornamento non riuscito", ex);
            error = L.T("update.failed", ex.Message);
        }
        if (balloons) _tray.ShowBalloon(L.T("update.title"), error, error: true);
        return error;
    }

    public TrayApp Tray => _tray;

    /// <summary>Registra di nuovo tutte le hotkey; restituisce quelle occupate da altri programmi.</summary>
    public List<string> RegisterHotkeys(bool notify)
    {
        _hotkeys.Clear();
        var failed = new List<string>();
        Try(Settings.HotkeyRegion, AppCommand.CaptureRegion);
        Try(Settings.HotkeyWindow, Settings.WindowHotkeyInteractive ? AppCommand.CaptureWindow : AppCommand.CaptureActiveWindow);
        Try(Settings.HotkeyFullScreen, AppCommand.CaptureFullScreen);
        Try(Settings.HotkeyLastRegion, AppCommand.CaptureLastRegion);
        Try(Settings.HotkeyOcr, AppCommand.CaptureText);
        Try(Settings.HotkeyScroll, AppCommand.CaptureScroll);

        if (failed.Count > 0)
        {
            Log.Warn("Hotkey non registrate: " + string.Join(", ", failed));
            if (notify) _tray.ShowBalloon("SnapEight", L.T("hotkey.failed", string.Join(", ", failed)), error: true);
        }
        return failed;

        void Try(string text, AppCommand command)
        {
            var hotkey = Hotkey.Parse(text);
            if (!_hotkeys.Register(hotkey, () => Execute(command))) failed.Add(hotkey.ToDisplay(L.Language));
        }
    }

    /// <summary>Al primo avvio propone di togliere il tasto Stamp allo Strumento di cattura di Windows 11.</summary>
    public void OfferPrintScreenKey()
    {
        if (Settings.AskedPrintScreenKey) return;
        bool usesPrintScreen = new[] { Settings.HotkeyRegion, Settings.HotkeyWindow, Settings.HotkeyFullScreen, Settings.HotkeyLastRegion, Settings.HotkeyOcr, Settings.HotkeyScroll }
            .Any(h => Hotkey.Parse(h).Key == Keys.PrintScreen);
        if (!usesPrintScreen || !Autostart.SnippingToolOwnsPrintScreen) return;

        Settings.AskedPrintScreenKey = true;
        Settings.Save();
        var answer = MessageBox.Show(L.T(AppChannel.IsStore ? "printScreen.questionStore" : "printScreen.question"), "SnapEight",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        try
        {
            // Nel pacchetto dello Store le scritture nel registro restano private dell'app e Windows non le vedrebbe:
            // l'opzione la spegne l'utente, nella pagina delle Impostazioni che si apre qui
            if (AppChannel.IsStore)
            {
                Destinations.OpenWindowsSettings(Destinations.KeyboardSettingsPage);
                return;
            }
            Autostart.ReleasePrintScreenFromSnippingTool();
            MessageBox.Show(L.T("printScreen.done"), "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log.Error("Modifica di PrintScreenKeyForSnippingEnabled fallita", ex);
        }
    }

    /// <summary>Un file che la riga di comando può aprire nell'editor: deve esistere ed essere un'immagine.</summary>
    internal static bool IsOpenableFile(string path) => ImageWriter.IsImageFile(path) && File.Exists(path);

    /// <summary>Argomenti della riga di comando, di questa istanza o inoltrati da una successiva.</summary>
    public void HandleArgs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "--autostart": break;
                case "--region": Execute(AppCommand.CaptureRegion); break;
                case "--window": Execute(AppCommand.CaptureWindow); break;
                case "--activewindow": Execute(AppCommand.CaptureActiveWindow); break;
                case "--last": Execute(AppCommand.CaptureLastRegion); break;
                case "--scroll": Execute(AppCommand.CaptureScroll); break;
                case "--ocr": Execute(AppCommand.CaptureText); break;
                case "--fullscreen": Execute(AppCommand.CaptureFullScreen, null); break;
                case "--monitor": Execute(AppCommand.CaptureFullScreen, Next()); break;
                case "--file" when Next() is { } path:
                    if (IsOpenableFile(path)) Execute(AppCommand.OpenFile, path);
                    else Log.Warn("--file ignorato: non è un'immagine esistente: " + path);
                    break;
                case "--file": Execute(AppCommand.OpenFile); break;
                case "--clipboard": Execute(AppCommand.OpenClipboard); break;
                case "--settings": Execute(AppCommand.Settings); break;
                case "--history": Execute(AppCommand.History); break;
                case "--exit": Execute(AppCommand.Exit); break;
                default:
                    if (IsOpenableFile(args[i])) Execute(AppCommand.OpenFile, args[i]);
                    else Log.Warn("Argomento sconosciuto: " + args[i]);
                    break;
            }
        }
    }

    public void Execute(AppCommand command, string? argument = null)
    {
        try
        {
            Log.Info($"Comando {command} {argument}");
            switch (command)
            {
                case AppCommand.CaptureRegion: Capture(CaptureMode.Region); break;
                case AppCommand.CaptureWindow: Capture(CaptureMode.Window); break;
                case AppCommand.CaptureActiveWindow: Capture(CaptureMode.ActiveWindow); break;
                case AppCommand.CaptureListedWindow: CaptureListedWindow(argument); break;
                case AppCommand.Settings: ShowSettings(); break;
                case AppCommand.CaptureFullScreen: Capture(CaptureMode.FullScreen, argument); break;
                case AppCommand.CaptureLastRegion: Capture(CaptureMode.LastRegion); break;
                case AppCommand.CaptureText: Capture(CaptureMode.Region, ocr: true); break;
                case AppCommand.CaptureScroll: Capture(CaptureMode.Scroll); break;
                case AppCommand.OpenFile: OpenFile(argument); break;
                case AppCommand.OpenClipboard:
                    if (ImageWriter.FromClipboard() is { } pasted) OpenEditor(pasted, "", null);
                    else _tray.ShowBalloon("SnapEight", L.T("clipboard.noImage"));
                    break;
                case AppCommand.OpenFolder:
                    Directory.CreateDirectory(Settings.EffectiveOutputFolder);
                    Destinations.OpenFolder(Settings.EffectiveOutputFolder);
                    break;
                case AppCommand.History: ShowHistory(); break;
                case AppCommand.About:
                    MessageBox.Show(L.T("about.text", Application.ProductVersion), "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
                case AppCommand.Exit:
                    // Ogni editor con modifiche non salvate chiede conferma; se l'utente annulla, non si esce
                    foreach (var editor in Application.OpenForms.OfType<EditorForm>().ToList())
                    {
                        editor.Close();
                        if (!editor.IsDisposed) return;
                    }
                    _history?.Close();
                    ExitThread();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Comando fallito: " + command, ex);
            _tray.ShowBalloon("SnapEight", ex.Message, error: true);
        }
    }

    private async void Capture(CaptureMode mode, string? argument = null, bool ocr = false)
    {
        try
        {
            if (await _capture.RunAsync(mode, argument, ocr) is not { } result) return;
            using var capture = result.Capture;
            await Destinations.DeliverAsync(capture, result.Ocr ? ["Ocr"] : Settings.Destinations, this);
            // Al posto della notifica "Salvato" si apre lo storico con la cattura in cima (non se si è aperto l'editor)
            if (!result.Ocr && capture.FilePath is { } saved && IsInCaptureFolder(saved) &&
                !Settings.Destinations.Contains("Editor", StringComparer.OrdinalIgnoreCase))
            {
                ShowHistory(saved);
            }
            _trimTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Cattura fallita: " + mode, ex);
            _tray.ShowBalloon(L.T("capture.failed"), ex.Message, error: true);
        }
    }

    private void OpenFile(string? path)
    {
        if (path is null)
        {
            using var dialog = new OpenFileDialog { Filter = ImageWriter.OpenFilter };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            path = dialog.FileName;
        }
        byte[] file = File.ReadAllBytes(path);
        string title = Path.GetFileNameWithoutExtension(path);
        // Un PNG salvato dall'editor contiene anche gli oggetti: si riaprono modificabili
        if (EditorProject.TryRead(file) is { } project) OpenEditor(project.Background, title, path, project.Items, project.StepStart);
        else OpenEditor(ImageWriter.Load(file), title, path);
    }

    /// <summary>Apre l'immagine nell'editor, che ne diventa proprietario (anche degli oggetti, se ci sono).</summary>
    public void OpenEditor(Bitmap image, string title, string? filePath, IReadOnlyList<Drawable>? items = null, int stepStart = 1)
    {
        var editor = new EditorForm(this, image, title, filePath, items, stepStart);
        editor.FormClosed += (_, _) => _trimTimer.Start();
        editor.Show();
    }

    private bool IsInCaptureFolder(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Settings.EffectiveOutputFolder).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Apre lo storico delle catture; se è già aperto lo porta in primo piano.</summary>
    /// <param name="select">Il file da mostrare selezionato (la cattura appena salvata).</param>
    private void ShowHistory(string? select = null)
    {
        // Il clic sull'icona toglie il fuoco al pannello aperto e lo chiude: non va riaperto subito
        if (select is null && _history is null && Environment.TickCount64 - _historyClosedAt < 400) return;
        if (_history is not null && select is not null) _history.ShowFile(select);
        if (_history is null)
        {
            var form = new HistoryForm(this, select);
            form.FormClosed += (_, _) =>
            {
                _history = null;
                _historyClosedAt = Environment.TickCount64;
                form.Dispose();
                _trimTimer.Start();
            };
            _history = form;
            form.Show();
        }
        _history.Activate();
    }

    /// <summary>Porta in primo piano una finestra scelta dall'elenco del tray e la cattura.</summary>
    private async void CaptureListedWindow(string? argument)
    {
        if (!long.TryParse(argument, out long handle)) return;
        User32.SetForegroundWindow((IntPtr)handle);
        await Task.Delay(350);
        Capture(CaptureMode.ActiveWindow);
    }

    private void ShowSettings()
    {
        if (!BeginSettingsEdit()) return;
        try
        {
            using var form = new SettingsForm(Settings, _tray.AppIcon, u => InstallUpdateAsync(u, balloons: false));
            if (form.ShowDialog() == DialogResult.OK) EndSettingsEdit(form.Panel);
        }
        finally
        {
            EndSettingsEdit(null);
        }
    }

    /// <summary>Inizia a modificare le impostazioni (finestra o pannello dello storico); false se è già in corso.</summary>
    public bool BeginSettingsEdit()
    {
        if (_settingsOpen) return false;
        _settingsOpen = true;
        // Le hotkey si sospendono: altrimenti premere Stamp nella casella avvierebbe una cattura
        _hotkeys.Clear();
        return true;
    }

    /// <summary>Conclude la modifica: con un pannello salva le impostazioni, con null le scarta. Chiamarla due volte non fa nulla.</summary>
    public void EndSettingsEdit(SettingsPanel? save)
    {
        if (!_settingsOpen) return;
        _settingsOpen = false;
        if (save is not null)
        {
            save.ApplyChanges();
            Settings.Save();
            if (L.Language != Settings.Language) L.Load(Settings.Language);
            Theme.Apply(Settings.Theme);
            _tray.Rebuild();
            ScheduleCleanup(TimeSpan.FromSeconds(5));   // giorni o cartella possono essere cambiati
        }
        var failed = RegisterHotkeys(notify: false);
        if (failed.Count > 0)
        {
            MessageBox.Show(L.T("hotkey.failed", string.Join(", ", failed)), "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        _trimTimer.Start();
    }

    /// <summary>
    /// Poco dopo l'avvio esegue una volta, senza mostrare nulla, il codice di cattura, overlay ed editor:
    /// così la prima cattura vera non paga il caricamento iniziale.
    /// </summary>
    private void Prewarm()
    {
        _prewarmTimer.Stop();
        try
        {
            var timer = Stopwatch.StartNew();
            var area = new Rectangle(0, 0, 64, 64);
            using (var screen = ScreenGrabber.CaptureVirtualScreen(area))
            using (var cursor = ScreenGrabber.CaptureCursor())
            using (var overlay = new SelectionOverlay(screen, area, WindowFinder.Snapshot(SystemInformation.VirtualScreen), cursor, false, true, true, false))
            {
                overlay.Prewarm();
            }
            using (var editor = new EditorForm(this, new Bitmap(64, 64), "", null))
            {
                _ = editor.Handle;
            }
            Log.Info($"Pre-riscaldamento in {timer.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            Log.Error("Pre-riscaldamento fallito", ex);
        }
        _trimTimer.Start();
    }

    /// <summary>A riposo nel tray: libera la memoria delle bitmap appena usate e restituisce le pagine a Windows.</summary>
    private void TrimMemory()
    {
        _trimTimer.Stop();
        if (Application.OpenForms.Count > 0) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        using var process = Process.GetCurrentProcess();
        User32.SetProcessWorkingSetSize(process.Handle, -1, -1);
    }

    /// <summary>Riconosce il testo dell'immagine e lo copia negli appunti.</summary>
    public async Task RecognizeTextAsync(Bitmap image)
    {
        try
        {
            var timer = Stopwatch.StartNew();
            string text = await WindowsOcr.RecognizeAsync(image, Settings.OcrLanguage);
            Log.Info($"OCR {image.Width}x{image.Height}: {text.Length} caratteri in {timer.ElapsedMilliseconds} ms");
            if (text.Length == 0)
            {
                _tray.ShowBalloon(L.T("ocr.title"), L.T("ocr.nothing"));
                return;
            }
            Clipboard.SetText(text);
            string preview = text.Length > 200 ? text[..200] + "…" : text;
            _tray.ShowBalloon(L.T("ocr.copied"), preview);
        }
        catch (OcrUnavailableException ex)
        {
            _tray.ShowBalloon(L.T("ocr.title"), ex.Message, error: true);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _prewarmTimer.Dispose();
            _trimTimer.Dispose();
            _hotkeys.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }
}
