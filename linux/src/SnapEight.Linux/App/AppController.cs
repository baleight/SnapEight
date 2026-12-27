using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using SnapEight.Capture;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Ocr;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.App;

/// <summary>Il centro dell'applicazione: impostazioni, tray ed esecuzione dei comandi. Vive sul thread dell'interfaccia.</summary>
internal sealed class AppController
{
    private static readonly TimeSpan CleanupEvery = TimeSpan.FromHours(6);

    private readonly Action _shutdown;
    private readonly CaptureController _capture;
    private readonly DispatcherTimer _cleanupTimer = new();
    private readonly List<EditorWindow> _editors = [];
    private Tray? _tray;
    private HistoryWindow? _history;
    private SettingsWindow? _settingsWindow;

    public AppSettings Settings { get; }

    public AppController(AppSettings settings, Action shutdown)
    {
        Settings = settings;
        _shutdown = shutdown;
        _capture = new CaptureController(this);
        _cleanupTimer.Tick += async (_, _) =>
        {
            _cleanupTimer.Stop();
            await CaptureCleanup.RunAsync(Settings, DateTime.UtcNow);
            ScheduleCleanup(CleanupEvery);
        };
    }

    /// <summary>Tray, domanda del primo avvio e comandi della riga di comando.</summary>
    public void Start(string[] args)
    {
        try
        {
            _tray = new Tray(this);
        }
        catch (Exception ex)
        {
            // Senza un'area di notifica restano la riga di comando e i tasti del compositor
            Log.Error("Icona del tray non disponibile", ex);
        }
        ScheduleCleanup(TimeSpan.FromMinutes(1));
        Log.Info($"Avviato (impostazioni: {Settings.FilePath})");
        HandleArgs(args);
        if (!Settings.AutoDeleteAsked && (args.Length == 0 || args.Contains("--autostart"))) _ = OfferAutoDeleteAsync();
    }

    /// <summary>La prossima pulizia automatica della cartella catture fra <paramref name="delay"/> (poi ogni 6 ore).</summary>
    private void ScheduleCleanup(TimeSpan delay)
    {
        _cleanupTimer.Stop();
        _cleanupTimer.Interval = delay;
        _cleanupTimer.Start();
    }

    /// <summary>
    /// Una volta sola si chiede dopo quanti giorni le catture vanno nel Cestino: 30 già selezionati. Prima della scelta non
    /// si cancella niente; chi chiude la finestra senza rispondere la ritrova al prossimo avvio.
    /// </summary>
    private async Task OfferAutoDeleteAsync()
    {
        if (await Dialogs.AskAutoDeleteAsync(Settings.EffectiveOutputFolder, Settings.AutoDeleteDays) is not { } days) return;
        Settings.SetAutoDelete(days);
        Settings.Save();
        Log.Info("Pulizia automatica scelta all'avvio: " + days + " giorni");
        ScheduleCleanup(TimeSpan.FromSeconds(10));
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
                case "--fullscreen": Execute(AppCommand.CaptureFullScreen); break;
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

    public async void Execute(AppCommand command, string? argument = null)
    {
        try
        {
            Log.Info($"Comando {command} {argument}");
            switch (command)
            {
                case AppCommand.CaptureRegion: await CaptureAsync(CaptureMode.Region); break;
                case AppCommand.CaptureWindow: await CaptureAsync(CaptureMode.Window); break;
                case AppCommand.CaptureActiveWindow: await CaptureAsync(CaptureMode.ActiveWindow); break;
                case AppCommand.CaptureListedWindow: await CaptureAsync(CaptureMode.ActiveWindow, argument); break;
                case AppCommand.CaptureFullScreen: await CaptureAsync(CaptureMode.FullScreen, argument); break;
                case AppCommand.CaptureLastRegion: await CaptureAsync(CaptureMode.LastRegion); break;
                case AppCommand.CaptureText: await CaptureAsync(CaptureMode.Region, ocr: true); break;
                case AppCommand.CaptureScroll: await CaptureAsync(CaptureMode.Scroll); break;
                case AppCommand.Settings: ShowSettings(); break;
                case AppCommand.OpenFile: await OpenFileAsync(argument); break;
                case AppCommand.OpenClipboard:
                    if (await Clipboard.GetImageAsync() is { } pasted) OpenEditor(pasted, "", null);
                    else Notifier.Show("SnapEight", L.T("clipboard.noImage"));
                    break;
                case AppCommand.OpenFolder:
                    Directory.CreateDirectory(Settings.EffectiveOutputFolder);
                    Destinations.OpenFolder(Settings.EffectiveOutputFolder);
                    break;
                case AppCommand.ToggleHistory: await ToggleHistoryAsync(); break;
                case AppCommand.History: ShowHistory(); break;
                case AppCommand.About: ShowSettings(about: true); break;
                case AppCommand.Exit: await ExitAsync(); break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Comando fallito: " + command, ex);
            Notifier.Show("SnapEight", ex.Message, error: true);
        }
    }

    /// <summary>Ogni editor salva le sue modifiche; se uno resta aperto (salvataggio non riuscito) non si esce.</summary>
    private async Task ExitAsync()
    {
        foreach (var editor in _editors.ToList())
        {
            if (!await editor.SaveThenCloseAsync()) return;
        }
        _tray?.Dispose();
        _shutdown();
    }

    private async Task CaptureAsync(CaptureMode mode, string? argument = null, bool ocr = false)
    {
        try
        {
            if (await _capture.RunAsync(mode, argument, ocr) is not { } result) return;
            using var capture = result.Capture;
            await Destinations.DeliverAsync(capture, result.Ocr ? ["Ocr"] : Settings.Destinations, this);
            // Si apre lo storico con la cattura in cima (non se si è aperto l'editor)
            if (!result.Ocr && capture.FilePath is { } saved && IsInCaptureFolder(saved) &&
                !Settings.Destinations.Contains("Editor", StringComparer.OrdinalIgnoreCase))
            {
                ShowHistory(saved);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Cattura fallita: " + mode, ex);
            Notifier.Show(L.T("capture.failed"), ex.Message, error: true);
        }
    }

    private async Task OpenFileAsync(string? path)
    {
        path ??= (await Dialogs.WithOwnerAsync(null, w => Dialogs.OpenImagesAsync(w, false))).FirstOrDefault();
        if (path is null) return;
        byte[] file = await File.ReadAllBytesAsync(path);
        string title = Path.GetFileNameWithoutExtension(path);
        // Un PNG salvato dall'editor contiene anche gli oggetti: si riaprono modificabili
        if (EditorProject.TryRead(file) is { } project) OpenEditor(project.Background, title, path, project.Items, project.StepStart);
        else OpenEditor(ImageWriter.Load(file), title, path);
    }

    /// <summary>Apre l'immagine nell'editor, che ne diventa proprietario (anche degli oggetti, se ci sono).</summary>
    public void OpenEditor(Bitmap image, string title, string? filePath, IReadOnlyList<Drawable>? items = null, int stepStart = 1)
    {
        var timer = Stopwatch.StartNew();
        var editor = new EditorWindow(this, image, title, filePath, items, stepStart);
        _editors.Add(editor);
        editor.Opened += (_, _) => Log.Info($"Editor aperto in {timer.ElapsedMilliseconds} ms");
        editor.Closed += (_, _) =>
        {
            _editors.Remove(editor);
            TrimMemory();
        };
        editor.Show();
    }

    private bool IsInCaptureFolder(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Settings.EffectiveOutputFolder));

    /// <summary>Apre lo storico delle catture; se è già aperto lo porta in primo piano.</summary>
    /// <param name="select">Il file da mostrare selezionato (la cattura appena salvata).</param>
    private void ShowHistory(string? select = null)
    {
        if (_history is { } open)
        {
            if (select is not null) open.ShowFile(select);
            else open.Activate();
            return;
        }
        _history = new HistoryWindow(this, select);
        _history.Closed += (_, _) =>
        {
            _history = null;
            TrimMemory();
        };
        _history.Show();
    }

    private bool _togglingHistory;

    /// <summary>Clic sull'icona del tray: lo storico scende dalla barra come una tendina, un altro clic lo chiude.</summary>
    private async Task ToggleHistoryAsync()
    {
        // Un doppio clic non deve aprirlo e chiuderlo subito
        if (_togglingHistory) return;
        _togglingHistory = true;
        try
        {
            if (_history is { } open)
            {
                // Rimasto aperto su un'altra area di lavoro: si riapre qui
                bool shown = await Compositor.IsShownAsync(open.Title ?? "");
                open.Close();
                if (shown) return;
            }
            var place = Compositor.IsNiri ? await OverlayHelper.PointerAsync() : null;
            ShowHistory();
            if (place is var (pointer, screen)) await Compositor.MoveOwnWindowAsync(_history!.Title ?? "", HistoryWindow.DropDownPosition(pointer, screen));
        }
        finally
        {
            await Task.Delay(150);
            _togglingHistory = false;
        }
    }

    private void ShowSettings(bool about = false)
    {
        if (_settingsWindow is { } open)
        {
            if (about) open.ShowPage(open.PageCount - 1);
            open.Activate();
            return;
        }
        var window = _settingsWindow = new SettingsWindow(Settings, about);
        window.Closed += (_, _) =>
        {
            _settingsWindow = null;
            if (window.Accepted) ApplySettings(window);
            TrimMemory();
        };
        window.Show();
    }

    private void ApplySettings(SettingsWindow window)
    {
        string language = L.Language;
        var palette = Theme.Current;
        window.ApplyChanges();
        Settings.Save();
        L.Load(Settings.Language);
        Theme.Apply(Settings.Theme);
        _tray?.Rebuild();
        if (Settings.AutoDeleteAsked) ScheduleCleanup(TimeSpan.FromMinutes(1));
        Log.Info("Impostazioni salvate");
        // Lingua o tema cambiati: lo storico aperto si rifà
        if (_history is null || (language == L.Language && palette == Theme.Current)) return;
        _history.Close();
        ShowHistory();
    }

    /// <summary>Con le finestre chiuse la memoria delle immagini torna al sistema.</summary>
    public void TrimMemory() => Dispatcher.UIThread.Post(() =>
    {
        if (_editors.Count == 0 && _history is null) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }, DispatcherPriority.ApplicationIdle);

    /// <summary>Riconosce il testo dell'immagine e lo copia negli appunti.</summary>
    public async Task RecognizeTextAsync(Bitmap image)
    {
        try
        {
            var timer = Stopwatch.StartNew();
            string text = await TextRecognizer.RecognizeAsync(image, Settings);
            Log.Info($"OCR {image.Width}x{image.Height}: {text.Length} caratteri in {timer.ElapsedMilliseconds} ms");
            if (text.Length == 0)
            {
                Notifier.Show(L.T("ocr.title"), L.T("ocr.nothing"));
                return;
            }
            await Clipboard.SetTextAsync(text);
            Notifier.Show(L.T("ocr.copied"), text.Length > 200 ? text[..200] + "…" : text);
        }
        catch (OcrUnavailableException ex)
        {
            Notifier.Show(L.T("ocr.title"), ex.Message, error: true);
        }
    }
}
