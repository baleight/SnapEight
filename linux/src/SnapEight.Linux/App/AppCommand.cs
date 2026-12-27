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
    /// <summary>Apre o chiude lo storico (clic sull'icona del tray).</summary>
    ToggleHistory,
    History,
    Settings,
    About,
    Exit,
}
