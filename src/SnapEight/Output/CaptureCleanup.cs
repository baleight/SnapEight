using System.Text.RegularExpressions;
using SnapEight.App;
using SnapEight.Native;
using SnapEight.Settings;

namespace SnapEight.Output;

/// <summary>
/// Pulizia automatica della cartella catture: le immagini più vecchie dei giorni scelti vanno nel Cestino.
/// Solo i file della cartella (non le sottocartelle) e mai in cartelle condivise con altro (Immagini, Desktop, Documenti…).
/// </summary>
internal static partial class CaptureCleanup
{
    /// <summary>Le scelte offerte da installer, domanda all'avvio e impostazioni; 0 = mai.</summary>
    public static readonly int[] DayChoices = [0, 7, 14, 30, 60, 90];

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".pdf"];

    /// <summary>Il nome che il modello predefinito dà alle catture: 2026-12-14_153012_…</summary>
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}_\d{6}")]
    private static partial Regex DefaultName();

    private static bool IsImage(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Le immagini di <paramref name="folder"/> modificate l'ultima volta prima di <paramref name="days"/> giorni fa.</summary>
    internal static List<string> FindExpired(string folder, int days, DateTime nowUtc)
    {
        if (days <= 0 || !Directory.Exists(folder)) return [];
        var limit = nowUtc - TimeSpan.FromDays(days);
        return [.. Directory.EnumerateFiles(folder).Where(f => IsImage(f) && File.GetLastWriteTimeUtc(f) < limit)];
    }

    /// <summary>
    /// Falso per le cartelle in cui una pulizia toglierebbe file non nostri: radici dei dischi, profilo, Immagini, Desktop,
    /// Documenti, Download, Video, Musica, la cartella degli screenshot di Windows, cartelle di sistema e di rete.
    /// </summary>
    internal static bool IsSafeFolder(string folder)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (AppSettings.IsNetworkPath(full)) return false;
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? ""), full, StringComparison.OrdinalIgnoreCase)) return false;

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string[] shared =
        [
            profile, pictures, Path.Combine(pictures, "Screenshots"), Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ];
        return !shared.Any(s => s.Length > 0 && string.Equals(Path.TrimEndingDirectorySeparator(s), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Manda nel Cestino le catture scadute; restituisce quante. Non fa nulla finché l'utente non ha scelto.</summary>
    public static int Run(AppSettings settings, DateTime nowUtc)
    {
        if (!settings.AutoDeleteAsked || settings.AutoDeleteDays <= 0) return 0;
        string folder = settings.EffectiveOutputFolder;
        if (!IsSafeFolder(folder))
        {
            Log.Warn("Pulizia automatica saltata: la cartella catture è condivisa con altri file (" + folder + ")");
            return 0;
        }
        var files = FindExpired(folder, settings.AutoDeleteDays, nowUtc);
        if (files.Count == 0) return 0;
        bool ok = Shell32.SendToRecycleBin(files);
        Log.Info($"Pulizia automatica: {files.Count} catture più vecchie di {settings.AutoDeleteDays} giorni nel Cestino" + (ok ? "" : " (con errori)"));
        return files.Count;
    }

    /// <summary>Esegue <see cref="Run"/> su un thread STA a parte (le operazioni della shell lo vogliono e non bloccano l'interfaccia).</summary>
    public static Task<int> RunAsync(AppSettings settings)
    {
        var done = new TaskCompletionSource<int>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(Run(settings, DateTime.UtcNow)); }
            catch (Exception ex)
            {
                Log.Error("Pulizia automatica fallita", ex);
                done.SetResult(0);
            }
        }) { IsBackground = true, Name = "Pulizia catture" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>
    /// Sposta da <paramref name="from"/> a <paramref name="to"/> le immagini col nome delle catture di SnapEight
    /// (gli altri file, come gli screenshot di Windows, restano dove sono). Un nome già presente non si sovrascrive.
    /// </summary>
    internal static int MoveOldCaptures(string from, string to)
    {
        if (!Directory.Exists(from)) return 0;
        int moved = 0;
        foreach (string file in Directory.EnumerateFiles(from).ToList())
        {
            string name = Path.GetFileName(file);
            if (!IsImage(file) || !DefaultName().IsMatch(name)) continue;
            string target = Path.Combine(to, name);
            if (File.Exists(target)) continue;
            try
            {
                Directory.CreateDirectory(to);
                File.Move(file, target);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Spostamento della cattura non riuscito: " + name + " (" + ex.Message + ")");
            }
        }
        return moved;
    }
}
