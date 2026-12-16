using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SnapEight.Localization;
using SnapEight.Settings;

namespace SnapEight.App;

/// <summary>
/// Passaggio dalla versione installata con l'installer di GitHub a quella del Microsoft Store: la prima volta che il
/// pacchetto parte e trova ancora l'altra, propone di disinstallarla. Impostazioni e catture restano dove sono.
/// </summary>
internal static partial class StoreMigration
{
    // AppId dell'installer (installer\SnapEight.iss): Inno Setup registra la disinstallazione sotto questo nome
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1D2B7E-4C5A-4E0B-9A63-5B8E2C7D1F44}_is1";

    [GeneratedRegex(@"^unins\d{3}\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UninstallerName();

    /// <summary>Il disinstallatore della versione di GitHub (per l'utente o per tutti), o null se non è installata.</summary>
    public static string? FindUninstaller()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(UninstallKey);
                if (key is null) continue;
                string? path = ValidateUninstaller(key.GetValue("UninstallString") as string, key.GetValue("InstallLocation") as string);
                if (path is not null && File.Exists(path)) return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Log.Warn("Ricerca della versione di GitHub: " + ex.Message);
            }
        }
        return null;
    }

    /// <summary>
    /// Il percorso da avviare, solo se è proprio un disinstallatore di Inno Setup (unins000.exe) dentro la cartella di
    /// installazione registrata: nessun altro programma scritto in quella chiave viene mai eseguito.
    /// </summary>
    internal static string? ValidateUninstaller(string? uninstallString, string? installLocation)
    {
        if (string.IsNullOrWhiteSpace(uninstallString) || string.IsNullOrWhiteSpace(installLocation)) return null;
        string path = uninstallString.Trim();
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"') return null;   // Inno scrive solo il percorso tra virgolette
        path = path[1..^1];
        if (path.Contains('"') || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installLocation.Trim()));
            if (!UninstallerName().IsMatch(Path.GetFileName(full))) return null;
            return string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Chiede una volta sola se togliere la versione di GitHub. Va chiamato prima di prendere l'istanza singola: il
    /// disinstallatore chiude l'istanza attiva con --exit, e a quel punto deve essere quella vecchia, non questa.
    /// </summary>
    public static void Offer(AppSettings settings, string uninstaller)
    {
        if (settings.StoreMigrationAsked) return;
        settings.StoreMigrationAsked = true;
        settings.Save();
        if (MessageBox.Show(L.T("store.migrateQuestion"), "SnapEight", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            Log.Info("Versione di GitHub lasciata installata accanto a quella dello Store");
            return;
        }

        // La voce Run sparisce con la disinstallazione: chi aveva l'avvio con Windows lo ritrova nel pacchetto
        bool hadAutostart = Autostart.RunKeyPresent;
        try
        {
            // Con la shell: un'installazione "per tutti" chiede da sola i permessi di amministratore
            using var process = Process.Start(new ProcessStartInfo(uninstaller, "/SILENT") { UseShellExecute = true });
            process?.WaitForExit(120_000);
            for (int i = 0; i < 20 && File.Exists(uninstaller); i++) Thread.Sleep(250);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error("Avvio del disinstallatore della versione di GitHub fallito", ex);
        }

        if (File.Exists(uninstaller))
        {
            Log.Warn("La versione di GitHub è ancora installata: " + uninstaller);
            MessageBox.Show(L.T("store.migrateFailed"), "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Log.Info("Versione di GitHub disinstallata");
        if (!hadAutostart) return;
        try { Autostart.Enabled = true; }
        catch (Exception ex) { Log.Error("Avvio con Windows del pacchetto non attivato", ex); }
    }
}
