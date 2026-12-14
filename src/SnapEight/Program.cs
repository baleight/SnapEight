using System.Diagnostics;
using System.Runtime.InteropServices;
using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Settings;

// Le DLL di Windows chiamate con LibraryImport si caricano solo da System32: una DLL con lo stesso nome messa accanto
// all'exe (per esempio nella cartella Download) non viene mai usata.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SnapEight;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var startup = Stopwatch.StartNew();

        // I percorsi relativi valgono per la cartella di chi lancia il comando, non per l'istanza già attiva
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--") && File.Exists(args[i])) args[i] = Path.GetFullPath(args[i]);
        }

        using var instance = SingleInstance.Acquire(args);
        if (instance is null) return;

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Eccezione non gestita", e.ExceptionObject as Exception);

        var settings = AppSettings.Load();
        L.Load(settings.Language);
        Theme.Apply(settings.Theme);

        using var app = new AppController(settings, args);
        instance.Listen(SynchronizationContext.Current!, app.HandleArgs);
        Log.Info($"Avviato in {startup.ElapsedMilliseconds} ms (impostazioni: {settings.FilePath})");

        if (!args.Contains("--autostart")) app.OfferPrintScreenKey();
        if (!args.Contains("--exit")) app.OfferAutoDelete();
        Application.Run(app);
        Log.Info("Chiuso");
    }

    private static void ReportCrash(Exception ex)
    {
        Log.Error("Errore non gestito", ex);
        MessageBox.Show(L.T("error.unhandled", ex.Message, Log.FilePath), "SnapEight", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
