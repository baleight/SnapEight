namespace ScreenShootEight.App;

/// <summary>Le azioni che si possono avviare da hotkey, tray o riga di comando.</summary>
internal enum AppCommand
{
    CaptureRegion,
    CaptureWindow,
    CaptureActiveWindow,
    CaptureListedWindow,
    CaptureFullScreen,
    CaptureLastRegion,
    CaptureText,
    OpenFile,
    OpenClipboard,
    OpenFolder,
    History,
    Settings,
    About,
    Exit,
}
