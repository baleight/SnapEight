using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnapEight.Settings;

namespace SnapEight.App;

internal sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
    [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = [];
}

internal sealed class GitHubAsset
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("browser_download_url")] public string Url { get; set; } = "";
}

/// <summary>Controllo degli aggiornamenti: l'ultima release pubblicata su GitHub, senza inviare dati personali.</summary>
internal static class UpdateChecker
{
    private const string Repo = "baleight/SnapEight";
    private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    private const long MaxInstallerBytes = 300L * 1024 * 1024;

    /// <summary>
    /// Chiave pubblica (ECDSA P-256) che firma gli installer: si avvia solo un installer con una firma valida, anche se
    /// qualcuno pubblicasse una release con l'account GitHub. La privata è fuori dal repository (tools/SignRelease).
    /// </summary>
    internal const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEAk3f5X4XPr3MJVzcZbSd3kSbgZOFzJiDUSjoh+dDhkHneaTMgFNsp2qcRCLisDGsQYFvNdgmWGqECGeNbxVd0Q==";

    internal sealed record UpdateInfo(Version Version, string InstallerUrl, string SignatureUrl);

    /// <summary>Dove si scaricano gli aggiornamenti: una cartella dell'utente, non la %TEMP% condivisa con tutti i programmi.</summary>
    private static string UpdatesFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapEight", "Updates");

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapEight-update-check");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>Versione in esecuzione, a tre numeri (0.1.1.0 e 0.1.1 si confrontano come uguali).</summary>
    public static Version CurrentVersion()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Restituisce l'aggiornamento se esiste una release più recente con un installer, altrimenti null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken token = default)
    {
        using var http = CreateClient();
        http.Timeout = TimeSpan.FromSeconds(15);
        await using var stream = await http.GetStreamAsync($"https://api.github.com/repos/{Repo}/releases/latest", token);
        var release = await JsonSerializer.DeserializeAsync(stream, AppJsonContext.Default.GitHubRelease, token);
        if (release is null || !Version.TryParse(release.TagName.TrimStart('v', 'V'), out var parsed)) return null;
        var latest = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        if (latest <= CurrentVersion()) return null;

        return FindInstaller(release, latest);
    }

    /// <summary>L'installer della release e la sua firma (<c>.sig</c>), tutti e due scaricabili solo da questo repository.</summary>
    internal static UpdateInfo? FindInstaller(GitHubRelease release, Version version)
    {
        var installer = release.Assets.FirstOrDefault(a =>
            a.Name.StartsWith("SnapEight-Setup", StringComparison.OrdinalIgnoreCase) &&
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal));
        if (installer is null) return null;
        var signature = release.Assets.FirstOrDefault(a =>
            a.Name.Equals(installer.Name + ".sig", StringComparison.OrdinalIgnoreCase) &&
            a.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal));
        if (signature is null)
        {
            Log.Warn("Aggiornamento " + version + " senza firma: ignorato");
            return null;
        }
        return new UpdateInfo(version, installer.Url, signature.Url);
    }

    /// <summary>Vero se <paramref name="signature"/> è la firma del file fatta con la chiave privata di <paramref name="publicKey"/>.</summary>
    internal static bool VerifyInstaller(string file, byte[] signature, string publicKey = PublicKey)
    {
        if (signature.Length == 0) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            using var stream = File.OpenRead(file);
            return key.VerifyData(stream, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// Scarica installer e firma in una cartella nuova, verifica la firma e solo allora avvia l'installer in modo guidato ma
    /// senza domande. Firma mancante o sbagliata: il file si cancella e si lancia <see cref="InvalidDataException"/>.
    /// </summary>
    public static async Task DownloadAndStartAsync(UpdateInfo update)
    {
        // Nel pacchetto del Microsoft Store aggiorna lo Store: l'installer creerebbe una seconda copia del programma
        if (AppChannel.IsStore) throw new InvalidOperationException("Aggiornamento dall'installer richiesto dentro il pacchetto dello Store");
        CleanOldDownloads();
        string folder = Path.Combine(UpdatesFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"SnapEight-Setup-{update.Version}.exe");
        byte[] signature;
        using (var http = CreateClient())
        {
            signature = await DownloadAsync(http, update.SignatureUrl, 1024);
            await using var target = File.Create(path);
            await using var source = new MemoryStream(await DownloadAsync(http, update.InstallerUrl, MaxInstallerBytes));
            await source.CopyToAsync(target);
        }
        if (!VerifyInstaller(path, signature))
        {
            TryDelete(folder);
            Log.Error("Firma dell'aggiornamento " + update.Version + " non valida: installer cancellato, non avviato");
            throw new InvalidDataException("firma non valida");
        }
        Log.Info("Installer scaricato e firma verificata: " + path);
        Process.Start(new ProcessStartInfo(path, "/SILENT") { UseShellExecute = true });
    }

    /// <summary>Scarica al massimo <paramref name="limit"/> byte; l'indirizzo finale (dopo i reindirizzamenti) deve essere HTTPS.</summary>
    private static async Task<byte[]> DownloadAsync(HttpClient http, string url, long limit)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("download non HTTPS");
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("file troppo grande");
        await using var source = await response.Content.ReadAsStreamAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > limit) throw new InvalidDataException("file troppo grande");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>Cancella i download degli aggiornamenti precedenti (l'installer avviato l'ultima volta ha già finito).</summary>
    private static void CleanOldDownloads()
    {
        if (!Directory.Exists(UpdatesFolder)) return;
        foreach (string dir in Directory.EnumerateDirectories(UpdatesFolder)) TryDelete(dir);
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Pulizia aggiornamenti: " + ex.Message); }
    }

    public static bool IsDue(AppSettings settings) =>
        !AppChannel.IsStore && settings.CheckForUpdates &&
        (!DateTime.TryParse(settings.LastUpdateCheck, null, System.Globalization.DateTimeStyles.RoundtripKind, out var last) ||
         DateTime.UtcNow - last >= TimeSpan.FromDays(1));
}
