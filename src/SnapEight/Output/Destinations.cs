using System.Diagnostics;
using SnapEight.App;
using SnapEight.Capture;
using SnapEight.Localization;
using SnapEight.Native;
using SnapEight.Settings;

namespace SnapEight.Output;

/// <summary>Una destinazione della cattura: identificativo usato nelle impostazioni, lettera rapida nel Picker e azione.</summary>
internal sealed record Destination(string Id, char Shortcut, Func<CaptureResult, AppController, Task> Export)
{
    public string Name => L.T("dest." + Id);
}

internal static class Destinations
{
    public static readonly Destination[] All =
    [
        new("Editor", 'E', (c, app) => { app.OpenEditor(new Bitmap(c.Image), c.Title, c.FilePath); return Task.CompletedTask; }),
        new("File", 'S', async (c, app) => { await SaveToFolderAsync(c, app); }),
        new("SaveAs", 'N', async (c, app) => { await SaveAsAsync(c.Image, DefaultName(c, app.Settings), app, null); }),
        new("Clipboard", 'C', (c, app) => { CopyImage(c.Image, app); return Task.CompletedTask; }),
        new("Ocr", 'T', (c, app) => app.RecognizeTextAsync(c.Image)),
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
                app.Tray.ShowBalloon(L.T("dest.failed"), ex.Message, error: true);
            }
        }
    }

    /// <summary>Menu a comparsa accanto al cursore con tutte le destinazioni e la loro lettera.</summary>
    private static Task<Destination?> PickAsync()
    {
        var completion = new TaskCompletionSource<Destination?>();
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        Destination? chosen = null;
        foreach (var destination in All)
        {
            var item = new ToolStripMenuItem($"&{destination.Shortcut}   {destination.Name}");
            item.Click += (_, _) => chosen = destination;
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(L.T("dest.cancel")));
        menu.Closed += (_, _) =>
        {
            // Closed arriva prima di Click: il risultato si legge dopo che il clic è stato elaborato
            menu.BeginInvoke(() =>
            {
                completion.TrySetResult(chosen);
                menu.Dispose();
            });
        };
        User32.SetForegroundWindow(menu.Handle);
        menu.Show(Cursor.Position);
        return completion.Task;
    }

    private static string DefaultName(CaptureResult c, AppSettings s) =>
        FileNameTemplate.Expand(s.FileNameTemplate, new FileNameContext(c.Time, c.Title, c.Process, c.Image.Width, c.Image.Height, s.Counter));

    /// <summary>Salva senza chiedere, nella cartella e con il nome delle impostazioni. La codifica avviene fuori dal thread dell'interfaccia.</summary>
    /// <param name="project">Gli oggetti dell'editor, da conservare nel PNG.</param>
    /// <param name="png">Salva in PNG qualunque sia il formato delle impostazioni (salvataggi dall'editor).</param>
    public static async Task<string?> SaveToFolderAsync(CaptureResult capture, AppController app, byte[]? project = null, bool png = false)
    {
        var s = app.Settings;
        string format = png || project is not null ? "png" : ImageWriter.NormalizeFormat(s.Format);
        string path = InsideFolder(s.EffectiveOutputFolder, DefaultName(capture, s) + "." + format);
        if (File.Exists(path))
        {
            if (s.FileExists == "Number") path = FileNameTemplate.NextFreePath(path);
            else if (s.FileExists == "Ask" &&
                     MessageBox.Show(L.T("file.overwrite", path), "SnapEight", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return await SaveAsAsync(capture.Image, DefaultName(capture, s), app, capture, project);
            }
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
        AfterSave(path, app);
        return path;
    }

    /// <summary>Dialogo "Salva con nome"; restituisce il percorso o null se annullato.</summary>
    /// <param name="project">Gli oggetti dell'editor; si conservano solo se l'utente sceglie PNG.</param>
    public static async Task<string?> SaveAsAsync(Bitmap image, string suggestedName, AppController app, CaptureResult? capture, byte[]? project = null)
    {
        var s = app.Settings;
        string format = ImageWriter.NormalizeFormat(s.Format);
        using var dialog = new SaveFileDialog
        {
            Filter = ImageWriter.SaveFilter,
            FilterIndex = Array.IndexOf(ImageWriter.Formats, format) + 1,
            FileName = Path.GetFileName(suggestedName),
            InitialDirectory = Directory.Exists(s.EffectiveOutputFolder) ? s.EffectiveOutputFolder : "",
            AddExtension = true,
            DefaultExt = format,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != DialogResult.OK) return null;

        string path = dialog.FileName;
        using var copy = new Bitmap(image);
        int quality = s.JpegQuality;
        await Task.Run(() => ImageWriter.Save(copy, path, quality, project));
        if (capture is not null) capture.FilePath = path;
        AfterSave(path, app);
        return path;
    }

    private static void AfterSave(string path, AppController app)
    {
        Log.Info("Salvato " + path);
        if (app.Settings.CopyPathToClipboard) Clipboard.SetText(path);
        // Nessuna notifica "Salvato": dopo una cattura si apre lo storico (AppController.Capture), l'editor lo scrive nella barra di stato
    }

    public static void CopyImage(Bitmap image, AppController app)
    {
        ImageWriter.CopyToClipboard(image);
        Log.Info($"Copiato negli appunti {image.Width}x{image.Height}");
    }

    /// <summary>
    /// Copia un file immagine nella cartella col suo nome (numerato se esiste già) e lo data adesso,
    /// così compare in cima allo storico. Un file che è già nella cartella resta com'è.
    /// </summary>
    public static string ImportFile(string source, string folder)
    {
        string full = Path.GetFullPath(source);
        if (string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return full;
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
        string full = Path.GetFullPath(Path.Combine(root, relativeName));
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full;
        Log.Warn("Nome di file fuori dalla cartella delle catture: " + relativeName);
        string name = FileNameTemplate.Sanitize(Path.GetFileName(relativeName));
        return Path.Combine(root, name.Trim('.', ' ').Length > 0 ? name : "capture" + Path.GetExtension(relativeName));
    }

    /// <summary>Esplora file di Windows, col percorso completo: mai un explorer.exe trovato in un'altra cartella.</summary>
    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    public static void ShowInExplorer(string path)
    {
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo(Explorer, $"/select,\"{Path.GetFullPath(path)}\"") { UseShellExecute = false });
    }

    /// <summary>Impostazioni di Windows → Accessibilità → Tastiera (dove si toglie il tasto Stamp allo Strumento di cattura).</summary>
    public const string KeyboardSettingsPage = "easeofaccess-keyboard";

    /// <summary>Apre una pagina delle Impostazioni di Windows; il nome può contenere solo lettere e trattini.</summary>
    public static void OpenWindowsSettings(string page)
    {
        if (page.Length == 0 || !page.All(c => char.IsAsciiLetter(c) || c == '-')) throw new ArgumentException("Pagina delle impostazioni non valida", nameof(page));
        Process.Start(new ProcessStartInfo(Explorer, "ms-settings:" + page) { UseShellExecute = false });
    }

    /// <summary>
    /// Apre una cartella in Esplora file. Solo cartelle esistenti e senza "aprire" il percorso con la shell: un percorso
    /// delle impostazioni che puntasse a un programma non viene mai eseguito.
    /// </summary>
    public static void OpenFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            Log.Warn("Cartella da aprire inesistente: " + folder);
            return;
        }
        // "C:\" diventa "C:\." perché la barra finale non chiuda le virgolette dell'argomento
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (full.EndsWith(Path.DirectorySeparatorChar)) full += ".";
        Process.Start(new ProcessStartInfo(Explorer, $"\"{full}\"") { UseShellExecute = false });
    }
}
