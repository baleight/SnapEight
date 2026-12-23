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
    /// <summary>None (non fa nulla) | OpenFolder | Region | Settings</summary>
    public string TrayDoubleClick { get; set; } = "None";
    /// <summary>System (segue Windows) | Light | Dark</summary>
    public string Theme { get; set; } = "System";

    // Hotkey
    public string HotkeyRegion { get; set; } = "PrintScreen";
    public string HotkeyWindow { get; set; } = "Alt+PrintScreen";
    public string HotkeyFullScreen { get; set; } = "Ctrl+PrintScreen";
    public string HotkeyLastRegion { get; set; } = "Shift+PrintScreen";
    public string HotkeyOcr { get; set; } = "Ctrl+Shift+PrintScreen";
    /// <summary>Cattura a scorrimento: vuota di default.</summary>
    public string HotkeyScroll { get; set; } = "";

    // Cattura
    public bool CaptureMousePointer { get; set; }
    public int CaptureDelayMs { get; set; }
    public bool PlayCameraSound { get; set; }
    public bool ShowMagnifier { get; set; } = true;
    /// <summary>Altezza massima della cattura a scorrimento, in pixel.</summary>
    public int ScrollMaxHeight { get; set; } = 30000;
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
    /// <summary>Le immagini della cartella catture più vecchie di tanti giorni vanno nel Cestino; 0 = mai.</summary>
    public int AutoDeleteDays { get; set; } = 30;
    /// <summary>L'utente ha scelto (dall'installer, dalla domanda all'avvio o dalle impostazioni): prima non si cancella niente.</summary>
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

    /// <summary>Controlla all'avvio (al massimo una volta al giorno) se c'è una versione nuova.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public string LastUpdateCheck { get; set; } = "";
    /// <summary>Il pacchetto dello Store ha già chiesto se disinstallare la versione di GitHub (<c>StoreMigration</c>).</summary>
    public bool StoreMigrationAsked { get; set; }

    /// <summary>Versione dei valori predefiniti già applicati: serve a migrare una volta sola le configurazioni vecchie.</summary>
    public int DefaultsVersion { get; set; }
    private const int CurrentDefaultsVersion = 3;

    /// <summary>Migrazione 2: le catture della vecchia cartella predefinita (Immagini\Screenshots) vanno spostate nella nuova.</summary>
    [JsonIgnore] internal bool MoveOldCaptures { get; private set; }

    [JsonIgnore] public string FilePath { get; private set; } = "";
    [JsonIgnore] public bool Portable { get; private set; }

    /// <summary>La cartella dei timbri personali, accanto al file delle impostazioni (anche in modalità portable).</summary>
    [JsonIgnore] public string StampsFolder => Path.Combine(Path.GetDirectoryName(FilePath) ?? AppContext.BaseDirectory, "Stamps");

    /// <summary>Cartella catture predefinita: Immagini\SnapEight, solo nostra (in Immagini\Screenshots salva anche Windows).</summary>
    [JsonIgnore]
    public static string DefaultOutputFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnapEight");

    [JsonIgnore]
    public string EffectiveOutputFolder => string.IsNullOrWhiteSpace(OutputFolder) || OutputFolderBlocked
        ? DefaultOutputFolder
        : Environment.ExpandEnvironmentVariables(OutputFolder);

    /// <summary>
    /// La cartella di rete di un settings.json portable non scelta dall'utente su questo PC: si usa la cartella predefinita.
    /// Uno zip con l'exe e un settings.json preparato non può così mandare le catture sul server di qualcun altro.
    /// </summary>
    [JsonIgnore] internal bool OutputFolderBlocked { get; private set; }

    private const string TrustKey = @"Software\SnapEight";
    private const string TrustValue = "TrustedOutputFolder";

    /// <summary>Vero per cartelle di rete: \\server\condivisione, \\?\UNC\…, percorsi di dispositivo e unità di rete.</summary>
    internal static bool IsNetworkPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (expanded.StartsWith(@"\\?\", StringComparison.Ordinal) && expanded.Length > 6 && char.IsAsciiLetter(expanded[4]) && expanded[5] == ':')
            expanded = expanded[4..];   // \\?\C:\… è un percorso locale lungo
        if (expanded.StartsWith(@"\\", StringComparison.Ordinal) || expanded.StartsWith("//", StringComparison.Ordinal)) return true;
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(expanded));
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return true;   // percorso strano: meglio considerarlo non fidato
        }
    }

    /// <summary>La cartella scelta dall'utente nelle impostazioni di questo PC (registro dell'utente).</summary>
    private static string? TrustedOutputFolder()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(TrustKey);
        return key?.GetValue(TrustValue) as string;
    }

    /// <summary>Chiamato quando l'utente sceglie la cartella dalle impostazioni: una cartella di rete diventa fidata su questo PC.</summary>
    public void SetOutputFolder(string folder)
    {
        OutputFolder = folder;
        OutputFolderBlocked = false;
        if (!IsNetworkPath(folder)) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(TrustKey);
            key.SetValue(TrustValue, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Registrazione della cartella fidata fallita", ex);
        }
    }

    public static AppSettings Load()
    {
        string portablePath = Path.Combine(AppContext.BaseDirectory, "settings.json");
        // Nel pacchetto dello Store la cartella dell'exe è di sola lettura: niente modalità portable
        bool portable = !AppChannel.IsStore && File.Exists(portablePath);
        string path = portable
            ? portablePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapEight", "settings.json");
        if (!portable) MigrateOldDataFolder(Path.GetDirectoryName(path)!);
        var settings = LoadFrom(path, portable);
        // Lo Store non ha la pagina dell'installer: lì la pulizia automatica la chiede AutoDeleteForm all'avvio
        if (!portable && !AppChannel.IsStore) settings.ApplySetupChoice();
        return settings;
    }

    private const string SetupAutoDeleteValue = "SetupAutoDeleteDays";
    private const string AutoDeleteConfiguredValue = "AutoDeleteConfigured";

    /// <summary>
    /// L'installer scrive in HKCU\Software\SnapEight la scelta della pagina "Pulizia automatica": la si prende una volta
    /// e si cancella, così una reinstallazione successiva non sovrascrive quello che l'utente ha cambiato poi.
    /// </summary>
    private void ApplySetupChoice()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(TrustKey, writable: true);
            if (key?.GetValue(SetupAutoDeleteValue) is not int days) return;
            key.DeleteValue(SetupAutoDeleteValue, throwOnMissingValue: false);
            Log.Info("Pulizia automatica scelta nell'installer: " + days + " giorni");
            SetAutoDelete(days);
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Lettura della scelta dell'installer fallita", ex);
        }
    }

    /// <summary>Registra la scelta della pulizia automatica; l'installer non ripropone più la sua pagina.</summary>
    public void SetAutoDelete(int days)
    {
        AutoDeleteDays = Math.Clamp(days, 0, 3650);
        AutoDeleteAsked = true;
        if (Portable) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(TrustKey);
            key.SetValue(AutoDeleteConfiguredValue, 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("Registrazione della scelta di pulizia fallita", ex);
        }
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

    /// <param name="trustedFolder">La cartella fidata di questo PC; null = letta dal registro (i test la passano).</param>
    internal static AppSettings LoadFrom(string path, bool portable = false, Func<string?>? trustedFolder = null)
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
        if (portable && IsNetworkPath(settings.OutputFolder) &&
            !string.Equals((trustedFolder ?? TrustedOutputFolder)()?.Trim(), settings.OutputFolder.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            settings.OutputFolderBlocked = true;
            Log.Warn("Cartella catture di rete nel settings.json portable ignorata (non scelta su questo PC): " + settings.OutputFolder);
        }
        settings.JpegQuality = Math.Clamp(settings.JpegQuality, 1, 100);
        settings.StampScale = Math.Clamp(settings.StampScale, 50, 300);
        settings.AutoDeleteDays = Math.Clamp(settings.AutoDeleteDays, 0, 3650);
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
        // Versione 2: la cartella predefinita passa da Immagini\Screenshots a Immagini\SnapEight (non in portable: sono prove)
        if (DefaultsVersion < 2 && string.IsNullOrWhiteSpace(OutputFolder) && !Portable) MoveOldCaptures = true;
        // Versione 3: il doppio clic sull'icona non apre più la cartella (era il valore predefinito); chi vuole lo riattiva
        if (DefaultsVersion < 3 && TrayDoubleClick == "OpenFolder") TrayDoubleClick = "None";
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
