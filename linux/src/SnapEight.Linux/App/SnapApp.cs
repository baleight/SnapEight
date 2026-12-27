using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SnapEight.Localization;
using SnapEight.Settings;

namespace SnapEight.App;

/// <summary>L'applicazione Avalonia: stili, tema e il <see cref="AppController"/>, che vive finché il programma è nel tray.</summary>
internal sealed class SnapApp : Application
{
    /// <summary>L'icona dell'applicazione, usata dal tray e dalle finestre.</summary>
    public static WindowIcon Icon => field ??= new WindowIcon(typeof(SnapApp).Assembly.GetManifestResourceStream("app.png")!);

    /// <summary>Istanza e argomenti del processo; null nei test.</summary>
    public static (SingleInstance Instance, string[] Args)? Startup { get; set; }

    public override void Initialize()
    {
        Name = "SnapEight";
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml") });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Startup is var (instance, args))
        {
            var settings = AppSettings.Load();
            L.Load(settings.Language);
            Theme.Apply(settings.Theme);
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Log.Error("Errore non gestito", e.Exception);
                Notifier.Show("SnapEight", L.T("error.unhandled", e.Exception.Message, Log.FilePath), error: true);
                e.Handled = true;
            };
            var app = new AppController(settings, () => desktop.Shutdown());
            instance.Listen(received => Dispatcher.UIThread.Post(() => app.HandleArgs(received)));
            Dispatcher.UIThread.Post(() => app.Start(args));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
