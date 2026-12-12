using System.Diagnostics;
using ScreenShootEight.Capture;
using ScreenShootEight.Capture.Overlay;
using ScreenShootEight.Native;
using ScreenShootEight.Editor;
using ScreenShootEight.Ocr;
using ScreenShootEight.Localization;
using ScreenShootEight.Output;
using ScreenShootEight.Settings;

namespace ScreenShootEight.App;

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
        HandleArgs(args);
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

        if (failed.Count > 0)
        {
            Log.Warn("Hotkey non registrate: " + string.Join(", ", failed));
            if (notify) _tray.ShowBalloon("ScreenShootEight", L.T("hotkey.failed", string.Join(", ", failed)), error: true);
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
        bool usesPrintScreen = new[] { Settings.HotkeyRegion, Settings.HotkeyWindow, Settings.HotkeyFullScreen, Settings.HotkeyLastRegion, Settings.HotkeyOcr }
            .Any(h => Hotkey.Parse(h).Key == Keys.PrintScreen);
        if (!usesPrintScreen || !Autostart.SnippingToolOwnsPrintScreen) return;

        Settings.AskedPrintScreenKey = true;
        Settings.Save();
        var answer = MessageBox.Show(L.T("printScreen.question"), "ScreenShootEight", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        try
        {
            Autostart.ReleasePrintScreenFromSnippingTool();
            MessageBox.Show(L.T("printScreen.done"), "ScreenShootEight", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            Log.Error("Modifica di PrintScreenKeyForSnippingEnabled fallita", ex);
        }
    }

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
                case "--ocr": Execute(AppCommand.CaptureText); break;
                case "--fullscreen": Execute(AppCommand.CaptureFullScreen, null); break;
                case "--monitor": Execute(AppCommand.CaptureFullScreen, Next()); break;
                case "--file": Execute(AppCommand.OpenFile, Next()); break;
                case "--clipboard": Execute(AppCommand.OpenClipboard); break;
                case "--settings": Execute(AppCommand.Settings); break;
                case "--history": Execute(AppCommand.History); break;
                case "--exit": Execute(AppCommand.Exit); break;
                default:
                    if (File.Exists(args[i])) Execute(AppCommand.OpenFile, args[i]);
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
                case AppCommand.OpenFile: OpenFile(argument); break;
                case AppCommand.OpenClipboard:
                    if (ImageWriter.FromClipboard() is { } pasted) OpenEditor(pasted, "", null);
                    else _tray.ShowBalloon("ScreenShootEight", L.T("clipboard.noImage"));
                    break;
                case AppCommand.OpenFolder:
                    Directory.CreateDirectory(Settings.EffectiveOutputFolder);
                    Process.Start(new ProcessStartInfo(Settings.EffectiveOutputFolder) { UseShellExecute = true });
                    break;
                case AppCommand.History: ShowHistory(); break;
                case AppCommand.About:
                    MessageBox.Show(L.T("about.text", Application.ProductVersion), "ScreenShootEight", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            _tray.ShowBalloon("ScreenShootEight", ex.Message, error: true);
        }
    }

    private async void Capture(CaptureMode mode, string? argument = null, bool ocr = false)
    {
        try
        {
            if (await _capture.RunAsync(mode, argument, ocr) is not { } result) return;
            using var capture = result.Capture;
            await Destinations.DeliverAsync(capture, result.Ocr ? ["Ocr"] : Settings.Destinations, this);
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
        OpenEditor(ImageWriter.Load(path), Path.GetFileNameWithoutExtension(path), path);
    }

    /// <summary>Apre l'immagine nell'editor, che ne diventa proprietario.</summary>
    public void OpenEditor(Bitmap image, string title, string? filePath)
    {
        var editor = new EditorForm(this, image, title, filePath);
        editor.FormClosed += (_, _) => _trimTimer.Start();
        editor.Show();
    }

    /// <summary>Apre lo storico delle catture; se è già aperto lo porta in primo piano.</summary>
    private void ShowHistory()
    {
        if (_history is null)
        {
            var form = new HistoryForm(this);
            form.FormClosed += (_, _) =>
            {
                _history = null;
                form.Dispose();
                _trimTimer.Start();
            };
            _history = form;
            form.Show();
        }
        else if (_history.WindowState == FormWindowState.Minimized)
        {
            _history.WindowState = FormWindowState.Normal;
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
        if (_settingsOpen) return;
        _settingsOpen = true;
        // Le hotkey si sospendono: altrimenti premere Stamp nella casella avvierebbe una cattura
        _hotkeys.Clear();
        try
        {
            using var form = new SettingsForm(Settings, _tray.AppIcon);
            if (form.ShowDialog() != DialogResult.OK) return;
            form.ApplyChanges();
            Settings.Save();
            if (L.Language != Settings.Language) L.Load(Settings.Language);
            _tray.Rebuild();
        }
        finally
        {
            _settingsOpen = false;
            var failed = RegisterHotkeys(notify: false);
            if (failed.Count > 0)
            {
                MessageBox.Show(L.T("hotkey.failed", string.Join(", ", failed)), "ScreenShootEight", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            _trimTimer.Start();
        }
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
