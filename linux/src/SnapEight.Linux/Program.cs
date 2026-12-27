using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using SnapEight.App;

namespace SnapEight;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var startup = Stopwatch.StartNew();
        // I percorsi relativi valgono per la cartella di chi lancia il comando, non per l'istanza già attiva
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--") && File.Exists(args[i])) args[i] = Path.GetFullPath(args[i]);
        }

        using var instance = SingleInstance.Acquire(args);
        if (instance is null) return 0;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Eccezione non gestita", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("Eccezione in un'operazione in background", e.Exception);
        App.Theme.AskDesktop();
        SnapApp.Startup = (instance, args);
        Log.Info($"Avvio, {startup.ElapsedMilliseconds} ms fino all'interfaccia");
        int code = BuildApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        Log.Info("Chiuso");
        return code;
    }

    private static AppBuilder BuildApp()
    {
        var builder = AppBuilder.Configure<SnapApp>().UseSkia().UseHarfBuzz();
        // SNAPEIGHT_X11=1 passa da XWayland, se il supporto Wayland di Avalonia (recente) desse problemi
        return Environment.GetEnvironmentVariable("SNAPEIGHT_X11") == "1" ? builder.UseX11() : builder.UseX11().UseWaylandWithFallback();
    }
}
