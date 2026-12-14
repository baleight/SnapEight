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
    public bool AskedPrintScreenKey { get; set; }
    public string TrayDoubleClick { get; set; } = "OpenFolder";
    /// <summary>System (segue Windows) | Light | Dark</summary>
    public string Theme { get; set; } = "System";

    // Hotkey
    public string HotkeyRegion { get; set; } = "PrintScreen";
    public string HotkeyWindow { get; set; } = "Alt+PrintScreen";
    public string HotkeyFullScreen { get; set; } = "Ctrl+PrintScreen";
    public string HotkeyLastRegion { get; set; } = "Shift+PrintScreen";
    public string HotkeyOcr { get; set; } = "Ctrl+Shift+PrintScreen";

    // Cattura
    public bool CaptureMousePointer { get; set; }
    public int CaptureDelayMs { get; set; }
    public bool PlayCameraSound { get; set; }
    public bool ShowMagnifier { get; set; } = true;
    /// <summary>UnderMouse | All</summary>
    public string FullScreenMode { get; set; } = "UnderMouse";
    /// <summary>true: Alt+Stamp apre l'overlay in modalità finestra; false: cattura subito la finestra attiva.</summary>
    public bool WindowHotkeyInteractive { get; set; }
    public List<string> TitleCleanupPatterns { get; set; } =
    [
        @" [-–—] Google Chrome$", @" [-–—] Microsoft​? ?Edge$", @" [-–—] Mozilla Firefox$",
    ];
    public int[]? LastRegion { get; set; }

    // Output
    /// <summary>Picker | Editor | File | SaveAs | Clipboard | Ocr</summary>
    public List<string> Destinations { get; set; } = [.. DefaultDestinations];
    /// <summary>Destinazioni predefinite: salva nella cartella catture (quella dello storico) e copia negli appunti.</summary>
    [JsonIgnore] public static readonly string[] DefaultDestinations = ["File", "Clipboard"];
    public string OutputFolder { get; set; } = "";
    public string FileNameTemplate { get; set; } = "{yyyy}-{MM}-{dd}_{HH}{mm}{ss}_{title}";
    /// <summary>png | jpg | bmp | gif | tiff</summary>
    public string Format { get; set; } = "png";
    public int JpegQuality { get; set; } = 80;
    /// <summary>Number | Overwrite | Ask</summary>
    public string FileExists { get; set; } = "Number";
    public bool CopyPathToClipboard { get; set; }
    public int Counter { get; set; } = 1;

    // OCR
    /// <summary>Tag della lingua (it-IT, en-US…); vuoto = lingue del profilo utente.</summary>
    public string OcrLanguage { get; set; } = "";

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

    /// <summary>Controlla all'avvio (al massimo una volta al giorno) se c'è una versione nuova.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public string LastUpdateCheck { get; set; } = "";

    /// <summary>Versione dei valori predefiniti già applicati: serve a migrare una volta sola le configurazioni vecchie.</summary>
    public int DefaultsVersion { get; set; }
    private const int CurrentDefaultsVersion = 1;

    [JsonIgnore] public string FilePath { get; private set; } = "";
    [JsonIgnore] public bool Portable { get; private set; }

    /// <summary>La cartella dei timbri personali, accanto al file delle impostazioni (anche in modalità portable).</summary>
    [JsonIgnore] public string StampsFolder => Path.Combine(Path.GetDirectoryName(FilePath) ?? AppContext.BaseDirectory, "Stamps");

    [JsonIgnore]
    public string EffectiveOutputFolder => string.IsNullOrWhiteSpace(OutputFolder)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots")
        : Environment.ExpandEnvironmentVariables(OutputFolder);

    public static AppSettings Load()
    {
        string portablePath = Path.Combine(AppContext.BaseDirectory, "settings.json");
        bool portable = File.Exists(portablePath);
        string path = portable
            ? portablePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapEight", "settings.json");
        if (!portable) MigrateOldDataFolder(Path.GetDirectoryName(path)!);
        return LoadFrom(path, portable);
    }

    /// <summary>Il programma si chiamava ScreenShootEight: impostazioni e timbri dell'utente passano alla cartella nuova.</summary>
    private static void MigrateOldDataFolder(string newFolder)
    {
        try
        {
            string oldFolder = Path.Combine(Path.GetDirectoryName(newFolder)!, "ScreenShootEight");
            if (Directory.Exists(oldFolder) && !Directory.Exists(newFolder)) Directory.Move(oldFolder, newFolder);
        }
        catch (Exception ex)
        {
            Log.Error("Migrazione della cartella dati dal vecchio nome fallita", ex);
        }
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

        // Un file nuovo nasce già con i valori predefiniti attuali: niente da migrare
        settings ??= new AppSettings { DefaultsVersion = CurrentDefaultsVersion };
        settings.FilePath = path;
        settings.Portable = portable;
        settings.JpegQuality = Math.Clamp(settings.JpegQuality, 1, 100);
        settings.StampScale = Math.Clamp(settings.StampScale, 50, 300);
        if (settings.Destinations.Count == 0) settings.Destinations.AddRange(DefaultDestinations);
        if (settings.MigrateDefaults()) settings.Save();
        return settings;
    }

    /// <summary>Versione 1: chi aveva ancora solo il menu di scelta passa a salva + copia, e il puntatore non si cattura più di default.</summary>
    internal bool MigrateDefaults()
    {
        if (DefaultsVersion >= CurrentDefaultsVersion) return false;
        if (DefaultsVersion < 1)
        {
            if (Destinations is [var only] && only.Equals("Picker", StringComparison.OrdinalIgnoreCase)) Destinations = [.. DefaultDestinations];
            CaptureMousePointer = false;
        }
        DefaultsVersion = CurrentDefaultsVersion;
        return true;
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
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(ProjectData))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
