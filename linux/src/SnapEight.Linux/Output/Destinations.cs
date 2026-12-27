using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SnapEight.App;
using SnapEight.Capture;
using SnapEight.Editor;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Settings;

namespace SnapEight.Output;

/// <summary>Una destinazione della cattura: identificativo usato nelle impostazioni, lettera rapida nel Picker e azione.</summary>
internal sealed record Destination(string Id, Key Shortcut, Func<CaptureResult, AppController, Task> Export)
{
    public string Name => L.T("dest." + Id);
}

internal static class Destinations
{
    public static readonly Destination[] All =
    [
        new("Editor", Key.E, (c, app) => { app.OpenEditor(new Bitmap(c.Image), c.Title, c.FilePath); return Task.CompletedTask; }),
        new("File", Key.S, (c, app) => SaveToFolderAsync(c, app)),
        new("SaveAs", Key.N, (c, app) => SaveAsAsync(c.Image, DefaultName(c, app.Settings), app, c)),
        new("Clipboard", Key.C, (c, _) => CopyImageAsync(c.Image)),
        new("Ocr", Key.T, (c, app) => app.RecognizeTextAsync(c.Image)),
    ];

    public static Destination? Find(string id) =>
        All.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Esegue in sequenza le destinazioni configurate; "Picker" fa scegliere all'utente.</summary>
    public static async Task DeliverAsync(CaptureResult capture, IEnumerable<string> ids, AppController app)
    {
        foreach (string id in ids)
        {
            try
            {
                var destination = id.Equals("Picker", StringComparison.OrdinalIgnoreCase) ? await PickAsync() : Find(id);
                if (destination is not null) await destination.Export(capture, app);
            }
            catch (Exception ex)
            {
                Log.Error("Destinazione fallita: " + id, ex);
                Notifier.Show(L.T("dest.failed"), ex.Message, error: true);
            }
        }
    }

    /// <summary>Piccola finestra con tutte le destinazioni e la loro lettera (su Wayland un menu ha bisogno di una finestra).</summary>
    private static async Task<Destination?> PickAsync()
    {
        Destination? chosen = null;
        var list = new StackPanel { Margin = new Thickness(6), Spacing = 2 };
        var window = new Window { Title = "SnapEight", Content = list, CanResize = false, SizeToContent = SizeToContent.WidthAndHeight };
        Ui.StyleWindow(window);
        void Choose(Destination? destination)
        {
            chosen = destination;
            window.Close();
        }
        foreach (var destination in All)
        {
            var row = new DockPanel { Width = 240 };
            row.Children.Add(Ui.Text(destination.Shortcut.ToString(), AppTheme.Current.Muted).Docked(Dock.Right));
            row.Children.Add(Ui.Text(destination.Name));
            list.Children.Add(new UiButton(row, null, () => Choose(destination)) { Height = 34, Padding = new Thickness(12, 0) });
        }
        list.Children.Add(new UiButton(null, L.T("dest.cancel"), () => Choose(null)) { Height = 34, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch });
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Choose(null);
            else if (Array.Find(All, d => d.Shortcut == e.Key) is { } destination) Choose(destination);
        };
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        await closed.Task;
        return chosen;
    }

    private static string DefaultName(CaptureResult c, AppSettings s) =>
        FileNameTemplate.Expand(s.FileNameTemplate, new FileNameContext(c.Time, c.Title, c.Process, c.Image.Width, c.Image.Height, s.Counter));

    /// <summary>Salva senza chiedere, nella cartella e con il nome delle impostazioni. La codifica avviene fuori dal thread dell'interfaccia.</summary>
    /// <param name="project">Gli oggetti dell'editor, da conservare nel PNG.</param>
    /// <param name="png">Salva in PNG qualunque sia il formato delle impostazioni (salvataggi dall'editor).</param>
    public static async Task<string?> SaveToFolderAsync(CaptureResult capture, AppController app, byte[]? project = null, bool png = false, Window? owner = null)
    {
        var s = app.Settings;
        string format = png || project is not null ? "png" : ImageWriter.NormalizeFormat(s.Format);
        string path = InsideFolder(s.EffectiveOutputFolder, DefaultName(capture, s) + "." + format);
        if (File.Exists(path))
        {
            if (s.FileExists == "Number") path = FileNameTemplate.NextFreePath(path);
            else if (s.FileExists == "Ask" && !await Dialogs.ConfirmAsync(owner, L.T("file.overwrite", path)))
                return await SaveAsAsync(capture.Image, DefaultName(capture, s), app, capture, project, owner);
        }

        if (FileNameTemplate.UsesCounter(s.FileNameTemplate))
        {
            s.Counter++;
            s.Save();
        }

        using var copy = new Bitmap(capture.Image);
        int quality = s.JpegQuality;
        await Task.Run(() => ImageWriter.Save(copy, path, quality, project));
        capture.FilePath = path;
        await AfterSaveAsync(path, app);
        return path;
    }

    /// <summary>Dialogo "Salva con nome"; restituisce il percorso o null se annullato.</summary>
    /// <param name="project">Gli oggetti dell'editor; si conservano solo se l'utente sceglie PNG.</param>
    public static async Task<string?> SaveAsAsync(Bitmap image, string suggestedName, AppController app, CaptureResult? capture, byte[]? project = null, Window? owner = null)
    {
        var s = app.Settings;
        using var copy = new Bitmap(image);
        string name = Path.GetFileName(suggestedName);
        string? path = await Dialogs.WithOwnerAsync(owner, w => Dialogs.SaveImageAsync(w, s.EffectiveOutputFolder, name, ImageWriter.NormalizeFormat(s.Format)));
        if (path is null) return null;
        int quality = s.JpegQuality;
        await Task.Run(() => ImageWriter.Save(copy, path, quality, project));
        if (capture is not null) capture.FilePath = path;
        await AfterSaveAsync(path, app);
        return path;
    }

    private static async Task AfterSaveAsync(string path, AppController app)
    {
        Log.Info("Salvato " + path);
        if (app.Settings.CopyPathToClipboard) await Clipboard.SetTextAsync(path);
    }

    public static async Task CopyImageAsync(Bitmap image)
    {
        await ImageWriter.CopyToClipboardAsync(image);
        Log.Info($"Copiato negli appunti {image.Width}x{image.Height}");
    }

    /// <summary>
    /// Copia un file immagine nella cartella col suo nome (numerato se esiste già) e lo data adesso,
    /// così compare in cima allo storico. Un file che è già nella cartella resta com'è.
    /// </summary>
    public static string ImportFile(string source, string folder)
    {
        string full = Path.GetFullPath(source);
        if (Path.GetDirectoryName(full) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))) return full;
        Directory.CreateDirectory(folder);
        string target = FileNameTemplate.NextFreePath(Path.Combine(folder, Path.GetFileName(full)));
        File.Copy(full, target);
        File.SetLastWriteTime(target, DateTime.Now);
        Log.Info($"Importato nello storico: {full} -> {target}");
        return target;
    }

    /// <summary>
    /// Il percorso del file dentro la cartella delle catture. Se il nome (dal modello) portasse fuori dalla cartella,
    /// si usa solo il nome del file, ripulito.
    /// </summary>
    internal static string InsideFolder(string folder, string relativeName)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(root, relativeName = relativeName.Replace('\\', '/')));
        if (full.StartsWith(root, StringComparison.Ordinal)) return full;
        Log.Warn("Nome di file fuori dalla cartella delle catture: " + relativeName);
        string name = FileNameTemplate.Sanitize(Path.GetFileName(relativeName));
        return Path.Combine(root, name.Trim('.', ' ').Length > 0 ? name : "capture" + Path.GetExtension(relativeName));
    }

    /// <summary>Mostra un file selezionato nel gestore dei file; se il desktop non lo permette apre la sua cartella.</summary>
    public static async Task ShowInFolderAsync(string path)
    {
        if (!File.Exists(path)) return;
        string uri = new Uri(Path.GetFullPath(path)).AbsoluteUri.Replace("'", "%27");
        var result = await Tools.RunAsync("gdbus", ["call", "--session", "--dest", "org.freedesktop.FileManager1", "--object-path", "/org/freedesktop/FileManager1",
            "--method", "org.freedesktop.FileManager1.ShowItems", $"['{uri}']", ""]);
        if (result.ExitCode != 0) OpenFolder(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    /// <summary>Apre una cartella nel gestore dei file. Solo cartelle esistenti: un file delle impostazioni non fa mai partire un programma.</summary>
    public static void OpenFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            Log.Warn("Cartella da aprire inesistente: " + folder);
            return;
        }
        Tools.Start("xdg-open", Path.GetFullPath(folder));
    }
}
