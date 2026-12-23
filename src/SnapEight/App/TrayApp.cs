using System.Drawing.Drawing2D;
using SnapEight.Localization;
using SnapEight.Native;

namespace SnapEight.App;

/// <summary>Icona nell'area di notifica con il menu dei comandi.</summary>
internal sealed class TrayApp : IDisposable
{
    private readonly AppController _app;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _clickTimer = new();
    private ToolStripMenuItem _monitors = null!;
    private Action? _balloonClick;

    /// <summary>L'icona dell'applicazione, usata anche dalle finestre.</summary>
    public Icon AppIcon { get; } = CreateIcon(32);

    public TrayApp(AppController app)
    {
        _app = app;
        BuildMenu();

        _icon = new NotifyIcon
        {
            Icon = CreateIcon(SystemInformation.SmallIconSize.Width),
            Text = "SnapEight",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.MouseClick += OnMouseClick;
        _icon.MouseDoubleClick += OnMouseDoubleClick;
        _icon.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();

        // Il clic singolo apre lo storico (il menu resta sul tasto destro); aspetta il tempo del doppio clic,
        // altrimenti lo storico si aprirebbe anche al doppio clic
        _clickTimer.Interval = SystemInformation.DoubleClickTime;
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            _app.Execute(AppCommand.History);
        };
    }

    public void Rebuild() => BuildMenu();

    public void ShowBalloon(string title, string text, Action? onClick = null, bool error = false)
    {
        _balloonClick = onClick;
        _icon.ShowBalloonTip(4000, title, text, error ? ToolTipIcon.Error : ToolTipIcon.Info);
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        var s = _app.Settings;
        string lang = L.Language;

        Add("tray.region", AppCommand.CaptureRegion, Hotkey.Parse(s.HotkeyRegion).ToDisplay(lang));
        // L'OCR subito dopo la regione: è una delle funzioni più usate
        Add("tray.text", AppCommand.CaptureText, Hotkey.Parse(s.HotkeyOcr).ToDisplay(lang));
        Add("tray.scroll", AppCommand.CaptureScroll, Hotkey.Parse(s.HotkeyScroll).ToDisplay(lang));
        Add("tray.lastRegion", AppCommand.CaptureLastRegion, Hotkey.Parse(s.HotkeyLastRegion).ToDisplay(lang));
        Add("tray.window", AppCommand.CaptureWindow, s.WindowHotkeyInteractive ? Hotkey.Parse(s.HotkeyWindow).ToDisplay(lang) : "");
        _monitors = new ToolStripMenuItem(L.T("tray.fullScreen")) { ShortcutKeyDisplayString = Hotkey.Parse(s.HotkeyFullScreen).ToDisplay(lang) };
        _monitors.DropDownItems.Add(new ToolStripMenuItem("…"));
        _monitors.DropDownOpening += (_, _) => FillMonitors();
        _menu.Items.Add(_monitors);
        var windows = new ToolStripMenuItem(L.T("tray.windowList"));
        windows.DropDownItems.Add(new ToolStripMenuItem("…"));
        windows.DropDownOpening += (_, _) =>
        {
            windows.DropDownItems.Clear();
            foreach (var window in Capture.WindowFinder.Snapshot(SystemInformation.VirtualScreen).Where(w => w.Title.Length > 0).Take(25))
            {
                string title = window.Title.Length > 60 ? window.Title[..60] + "…" : window.Title;
                var item = new ToolStripMenuItem(title.Replace("&", "&&"));
                long handle = window.Handle;
                item.Click += (_, _) => _app.Execute(AppCommand.CaptureListedWindow, handle.ToString());
                windows.DropDownItems.Add(item);
            }
            if (windows.DropDownItems.Count == 0) windows.DropDownItems.Add(new ToolStripMenuItem("—") { Enabled = false });
        };
        _menu.Items.Add(windows);
        _menu.Items.Add(new ToolStripSeparator());
        Add("tray.history", AppCommand.History);
        Add("tray.openFile", AppCommand.OpenFile);
        Add("tray.openClipboard", AppCommand.OpenClipboard);
        Add("tray.openFolder", AppCommand.OpenFolder);
        _menu.Items.Add(new ToolStripSeparator());
        Add("tray.settings", AppCommand.Settings);
        Add("tray.about", AppCommand.About);
        Add("tray.exit", AppCommand.Exit);
    }

    private void Add(string key, AppCommand command, string shortcut = "")
    {
        var item = new ToolStripMenuItem(L.T(key)) { ShortcutKeyDisplayString = shortcut };
        item.Click += (_, _) => _app.Execute(command);
        _menu.Items.Add(item);
    }

    private void FillMonitors()
    {
        _monitors.DropDownItems.Clear();
        AddMonitor(L.T("tray.monitorUnderMouse"), "mouse");
        AddMonitor(L.T("tray.monitorAll"), "all");
        var screens = Screen.AllScreens;
        if (screens.Length < 2) return;
        _monitors.DropDownItems.Add(new ToolStripSeparator());
        for (int i = 0; i < screens.Length; i++)
        {
            var b = screens[i].Bounds;
            AddMonitor(L.T("tray.monitorN", i + 1, b.Width, b.Height), (i + 1).ToString());
        }
    }

    private void AddMonitor(string text, string argument)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => _app.Execute(AppCommand.CaptureFullScreen, argument);
        _monitors.DropDownItems.Add(item);
    }

    private void OnMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _clickTimer.Stop();
        _clickTimer.Start();
    }

    private void OnMouseDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _clickTimer.Stop();
        switch (_app.Settings.TrayDoubleClick)
        {
            case "Region": _app.Execute(AppCommand.CaptureRegion); break;
            case "Settings": _app.Execute(AppCommand.Settings); break;
            case "OpenFolder": _app.Execute(AppCommand.OpenFolder); break;
        }
    }

    /// <summary>L'icona dell'app (risorsa incorporata <c>app.ico</c>) nella dimensione più vicina a quella chiesta.</summary>
    internal static Icon CreateIcon(int size)
    {
        using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico")
            ?? throw new InvalidOperationException("Icona app.ico mancante nelle risorse");
        return new Icon(stream, size, size);
    }

    public void Dispose()
    {
        _clickTimer.Dispose();
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        AppIcon.Dispose();
        _icon.Dispose();
        _menu.Dispose();
    }
}
