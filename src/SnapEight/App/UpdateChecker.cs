using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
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

    internal sealed record UpdateInfo(Version Version, string InstallerUrl);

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

        var installer = release.Assets.FirstOrDefault(a =>
            a.Name.StartsWith("SnapEight-Setup", StringComparison.OrdinalIgnoreCase) &&
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal));
        return installer is null ? null : new UpdateInfo(latest, installer.Url);
    }

    /// <summary>Scarica l'installer nella cartella temporanea e lo avvia in modo guidato ma senza domande.</summary>
    public static async Task DownloadAndStartAsync(UpdateInfo update)
    {
        string path = Path.Combine(Path.GetTempPath(), $"SnapEight-Setup-{update.Version}.exe");
        using (var http = CreateClient())
        {
            await using var source = await http.GetStreamAsync(update.InstallerUrl);
            await using var target = File.Create(path);
            await source.CopyToAsync(target);
        }
        Log.Info("Installer scaricato: " + path);
        Process.Start(new ProcessStartInfo(path, "/SILENT") { UseShellExecute = true });
    }

    public static bool IsDue(AppSettings settings) =>
        settings.CheckForUpdates &&
        (!DateTime.TryParse(settings.LastUpdateCheck, null, System.Globalization.DateTimeStyles.RoundtripKind, out var last) ||
         DateTime.UtcNow - last >= TimeSpan.FromDays(1));
}
