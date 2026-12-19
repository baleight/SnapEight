namespace SnapEight.App;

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
    CaptureScroll,
    OpenFile,
    OpenClipboard,
    OpenFolder,
    History,
    Settings,
    About,
    Exit,
}
