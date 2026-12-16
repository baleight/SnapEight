using Microsoft.Win32;
using Windows.ApplicationModel;

namespace SnapEight.App;

/// <summary>Avvio con Windows (HKCU\...\Run) e opzione di Windows 11 che assegna Stamp allo Strumento di cattura.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SnapEight";
    private const string KeyboardKey = @"Control Panel\Keyboard";
    private const string SnippingValue = "PrintScreenKeyForSnippingEnabled";

    // Nel pacchetto MSIX (Microsoft Store) la chiave Run non vale: l'avvio con Windows è l'attività dichiarata nel manifest.
    private const string StartupTaskId = "SnapEightStartup";

    public static bool Enabled
    {
        get
        {
            if (AppChannel.IsStore) return IsPackagedTaskEnabled();
            return RunKeyPresent;
        }
        set
        {
            if (AppChannel.IsStore)
            {
                SetPackagedTask(value);
                return;
            }
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.DeleteValue("ScreenShootEight", false); // voce del vecchio nome del programma
            if (value) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            else key.DeleteValue(ValueName, false);
        }
    }

    /// <summary>La voce Run della versione installata con l'installer (letta anche dal pacchetto, per <see cref="StoreMigration"/>).</summary>
    internal static bool RunKeyPresent
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    // Le chiamate WinRT asincrone si attendono fuori dal thread dell'interfaccia, per non bloccarlo
    private static bool IsPackagedTaskEnabled()
    {
        var task = Task.Run(async () => await StartupTask.GetAsync(StartupTaskId)).GetAwaiter().GetResult();
        return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
    }

    private static void SetPackagedTask(bool enable)
    {
        Task.Run(async () =>
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (enable) await task.RequestEnableAsync();
            else task.Disable();
        }).GetAwaiter().GetResult();
    }

    /// <summary>true se Windows apre lo Strumento di cattura con il tasto Stamp (default di Windows 11 quando il valore manca).</summary>
    public static bool SnippingToolOwnsPrintScreen
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyboardKey);
            return key?.GetValue(SnippingValue) is not int value || value != 0;
        }
    }

    public static void ReleasePrintScreenFromSnippingTool()
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyboardKey);
        key.SetValue(SnippingValue, 0, RegistryValueKind.DWord);
    }
}
