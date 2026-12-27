using System.Text.Json;
using System.Text.Json.Serialization;
using SnapEight.App;
using SnapEight.Editor;

namespace SnapEight.Settings;

/// <summary>Tutte le impostazioni dell'applicazione, salvate in un solo file JSON.</summary>
internal sealed class AppSettings
{
    // Generale
    public string Language { get; set; } = "it";
    /// <summary>System (segue il desktop) | Light | Dark</summary>
    public string Theme { get; set; } = "System";

    // Cattura
    public bool CaptureMousePointer { get; set; }
    public int CaptureDelayMs { get; set; }
    public bool PlayCameraSound { get; set; }
    public bool ShowMagnifier { get; set; } = true;
    /// <summary>Altezza massima della cattura a scorrimento, in pixel.</summary>
    public int ScrollMaxHeight { get; set; } = 30000;
    /// <summary>UnderMouse | All</summary>
    public string FullScreenMode { get; set; } = "UnderMouse";
    public List<string> TitleCleanupPatterns { get; set; } =
    [
        @" [-–—] Google Chrome$", @" [-–—] Microsoft​? ?Edge$", @" [-–—] Mozilla Firefox$",
    ];
    /// <summary>Ultima regione: x, y, larghezza e altezza in pixel del monitor <see cref="LastRegionOutput"/>.</summary>
    public int[]? LastRegion { get; set; }
    public string LastRegionOutput { get; set; } = "";

    // Output
    /// <summary>Picker | Editor | File | SaveAs | Clipboard | Ocr</summary>
    public List<string> Destinations { get; set; } = [.. DefaultDestinations];
    /// <summary>Destinazioni predefinite: salva nella cartella catture (quella dello storico) e copia negli appunti.</summary>
    [JsonIgnore] public static readonly string[] DefaultDestinations = ["File", "Clipboard"];
    public string OutputFolder { get; set; } = "";
    public string FileNameTemplate { get; set; } = "{yyyy}-{MM}-{dd}_{HH}{mm}{ss}_{title}";
    /// <summary>png | jpg | bmp | webp</summary>
    public string Format { get; set; } = "png";
    public int JpegQuality { get; set; } = 80;
    /// <summary>Number | Overwrite | Ask</summary>
    public string FileExists { get; set; } = "Number";
    public bool CopyPathToClipboard { get; set; }
    public int Counter { get; set; } = 1;
    /// <summary>Le immagini della cartella catture più vecchie di tanti giorni vanno nel Cestino; 0 = mai.</summary>
    public int AutoDeleteDays { get; set; } = 30;
    /// <summary>L'utente ha scelto (dalla domanda all'avvio o dalle impostazioni): prima non si cancella niente.</summary>
    public bool AutoDeleteAsked { get; set; }

    // OCR
    /// <summary>Tag della lingua (it-IT, en-US…); vuoto = lingue del profilo utente.</summary>
    public string OcrLanguage { get; set; } = "";
    /// <summary>Riconoscimento migliorato con PP-OCRv5 (modelli scaricati a parte, vedi <c>Ocr/PaddleModels.cs</c>).</summary>
    public bool OcrEnhanced { get; set; }

    // Editor
    public bool EditorFitWindowToImage { get; set; } = true;
    public Dictionary<string, Dictionary<string, string>> ToolDefaults { get; set; } = [];
    /// <summary>Stili rapidi per strumento; uno strumento che manca usa quelli di fabbrica.</summary>
    public Dictionary<string, List<Dictionary<string, string>>> ToolPresets { get; set; } = [];
    public List<string> RecentColors { get; set; } = [];
    /// <summary>Dimensione iniziale dei timbri, in percentuale.</summary>
    public int StampScale { get; set; } = 100;
    /// <summary>Timbri usati di recente, nella forma di <c>StampRef.Encode</c>.</summary>
    public List<string> RecentStamps { get; set; } = [];

    [JsonIgnore] public string FilePath { get; private set; } = "";
    [JsonIgnore] public bool Portable { get; private set; }

    /// <summary>La cartella dei timbri personali, accanto al file delle impostazioni (anche in modalità portable).</summary>
    [JsonIgnore] public string StampsFolder => Path.Combine(Path.GetDirectoryName(FilePath) ?? AppContext.BaseDirectory, "Stamps");

    /// <summary>Cartella catture predefinita: Immagini/SnapEight, solo nostra (in Immagini/Screenshots salva anche il desktop).</summary>
    [JsonIgnore]
    public static string DefaultOutputFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnapEight");

    [JsonIgnore]
    public string EffectiveOutputFolder => string.IsNullOrWhiteSpace(OutputFolder) ? DefaultOutputFolder : ExpandPath(OutputFolder);

    /// <summary>Espande <c>~</c> e le variabili d'ambiente scritte <c>%NOME%</c>.</summary>
    internal static string ExpandPath(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim());
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path == "~" ? home : path.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, path[2..]) : path;
    }

    /// <summary>Vero per le cartelle montate dalla rete (NFS, SMB, sshfs…).</summary>
    internal static bool IsNetworkPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(ExpandPath(path)) + "/";
            // Il punto di montaggio più lungo che contiene la cartella
            string? type = File.ReadLines("/proc/mounts").Select(line => line.Split(' '))
                .Where(f => f.Length > 2 && full.StartsWith(f[1].Replace("\\040", " ").TrimEnd('/') + "/", StringComparison.Ordinal))
                .MaxBy(f => f[1].Length)?[2];
            return type is not null && (type.StartsWith("nfs", StringComparison.Ordinal) || type is "cifs" or "smb3" or "fuse.sshfs" or "fuse.rclone" or "davfs" or "9p");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return true;   // percorso strano: meglio considerarlo non sicuro
        }
    }

    public static AppSettings Load()
    {
        string portablePath = Path.Combine(AppContext.BaseDirectory, "settings.json");
        bool portable = File.Exists(portablePath);
        string path = portable
            ? portablePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapEight", "settings.json");
        return LoadFrom(path, portable);
    }

    /// <summary>Registra la scelta della pulizia automatica.</summary>
    public void SetAutoDelete(int days)
    {
        AutoDeleteDays = Math.Clamp(days, 0, 3650);
        AutoDeleteAsked = true;
    }

    internal static AppSettings LoadFrom(string path, bool portable = false)
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(json))
                    settings = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Impostazioni illeggibili, uso i valori predefiniti: " + path, ex);
        }

        settings ??= new AppSettings();
        settings.FilePath = path;
        settings.Portable = portable;
        settings.JpegQuality = Math.Clamp(settings.JpegQuality, 1, 100);
        settings.StampScale = Math.Clamp(settings.StampScale, 50, 300);
        settings.AutoDeleteDays = Math.Clamp(settings.AutoDeleteDays, 0, 3650);
        if (settings.Destinations.Count == 0) settings.Destinations.AddRange(DefaultDestinations);
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, AppJsonContext.Default.AppSettings));
            File.Move(temp, FilePath, true);
        }
        catch (Exception ex)
        {
            Log.Error("Salvataggio impostazioni fallito: " + FilePath, ex);
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(ProjectData))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
