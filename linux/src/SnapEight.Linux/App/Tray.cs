using Avalonia.Controls;
using SnapEight.Capture;
using SnapEight.Localization;

namespace SnapEight.App;

/// <summary>Icona nell'area di notifica (StatusNotifierItem) con il menu dei comandi; il clic apre e chiude lo storico.</summary>
internal sealed class Tray : IDisposable
{
    private readonly AppController _app;
    private readonly TrayIcon _icon;
    private NativeMenuItem _windows = null!, _monitors = null!;

    public Tray(AppController app)
    {
        _app = app;
        _icon = new TrayIcon { Icon = SnapApp.Icon, ToolTipText = "SnapEight" };
        _icon.Clicked += (_, _) => _app.Execute(AppCommand.ToggleHistory);
        Rebuild();
        // Senza questa registrazione Avalonia non la mostra
        TrayIcon.SetIcons(Avalonia.Application.Current!, [_icon]);
    }

    /// <summary>Rifà il menu, anche dopo un cambio di lingua.</summary>
    public void Rebuild()
    {
        var menu = new NativeMenu();
        void Add(string key, AppCommand command) => menu.Items.Add(Item(L.T(key), command));
        Add("tray.region", AppCommand.CaptureRegion);
        // L'OCR subito dopo la regione: è una delle funzioni più usate
        Add("tray.text", AppCommand.CaptureText);
        Add("tray.scroll", AppCommand.CaptureScroll);
        Add("tray.lastRegion", AppCommand.CaptureLastRegion);
        if (Compositor.IsNiri) Add("tray.window", AppCommand.CaptureWindow);
        menu.Items.Add(_monitors = new NativeMenuItem(L.T("tray.fullScreen")) { Menu = [] });
        _windows = new NativeMenuItem(L.T("tray.windowList")) { Menu = [] };
        if (Compositor.IsNiri) menu.Items.Add(_windows);
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("tray.history", AppCommand.History);
        Add("tray.openFile", AppCommand.OpenFile);
        Add("tray.openClipboard", AppCommand.OpenClipboard);
        Add("tray.openFolder", AppCommand.OpenFolder);
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("tray.settings", AppCommand.Settings);
        Add("tray.about", AppCommand.About);
        Add("tray.exit", AppCommand.Exit);
        // Monitor e finestre cambiano: si rileggono ogni volta che il menu si apre
        menu.NeedsUpdate += (_, _) => _ = FillAsync();
        _icon.Menu = menu;
        _ = FillAsync();
    }

    private NativeMenuItem Item(string text, AppCommand command, string? argument = null)
    {
        // "_" nel testo indicherebbe la lettera da sottolineare
        var item = new NativeMenuItem(text.Replace("_", "__"));
        item.Click += (_, _) => _app.Execute(command, argument);
        return item;
    }

    private async Task FillAsync()
    {
        var outputs = await Compositor.OutputsAsync();
        List<NativeMenuItemBase> monitors = [Item(L.T("tray.monitorUnderMouse"), AppCommand.CaptureFullScreen, "mouse"), Item(L.T("tray.monitorAll"), AppCommand.CaptureFullScreen, "all")];
        if (outputs.Count > 1)
        {
            monitors.Add(new NativeMenuItemSeparator());
            for (int i = 0; i < outputs.Count; i++)
            {
                var o = outputs[i].Logical!;
                monitors.Add(Item(L.T("tray.monitorN", i + 1, (int)Math.Round(o.Width * o.Scale), (int)Math.Round(o.Height * o.Scale)), AppCommand.CaptureFullScreen, outputs[i].Name));
            }
        }
        Replace(_monitors.Menu!, monitors);

        if (!Compositor.IsNiri) return;
        var windows = (await Compositor.WindowsAsync()).Where(w => !string.IsNullOrWhiteSpace(w.Title)).Take(25)
            .Select(w => (NativeMenuItemBase)Item(w.Title!.Length > 60 ? w.Title[..60] + "…" : w.Title, AppCommand.CaptureListedWindow, w.Id.ToString())).ToList();
        if (windows.Count == 0) windows.Add(new NativeMenuItem("—") { IsEnabled = false });
        Replace(_windows.Menu!, windows);
    }

    private static void Replace(NativeMenu menu, List<NativeMenuItemBase> items)
    {
        // Se non è cambiato nulla non si tocca: ogni modifica fa ridisegnare il menu aperto
        static string Key(IEnumerable<NativeMenuItemBase> list) => string.Join('\n', list.Select(i => (i as NativeMenuItem)?.Header ?? "-"));
        if (Key(menu.Items) == Key(items)) return;
        menu.Items.Clear();
        foreach (var item in items) menu.Items.Add(item);
    }

    public void Dispose()
    {
        if (Avalonia.Application.Current is { } application) TrayIcon.SetIcons(application, null);
        _icon.Dispose();
    }
}
