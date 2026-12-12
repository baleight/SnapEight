using Microsoft.Win32;

namespace ScreenShootEight.App;

/// <summary>Avvio con Windows (HKCU\...\Run) e opzione di Windows 11 che assegna Stamp allo Strumento di cattura.</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ScreenShootEight";
    private const string KeyboardKey = @"Control Panel\Keyboard";
    private const string SnippingValue = "PrintScreenKeyForSnippingEnabled";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --autostart");
            else key.DeleteValue(ValueName, false);
        }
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
