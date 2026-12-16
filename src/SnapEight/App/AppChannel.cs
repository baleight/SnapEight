using SnapEight.Native;

namespace SnapEight.App;

/// <summary>
/// Da dove arriva il programma: installer di GitHub (o portable) oppure pacchetto MSIX del Microsoft Store. È lo stesso
/// exe; nel pacchetto cambiano aggiornamenti (li fa lo Store), avvio con Windows, tasto Stamp e modalità portable.
/// </summary>
internal static class AppChannel
{
    /// <summary>true se il processo gira dentro il pacchetto MSIX.</summary>
    public static bool IsStore { get; } = Kernel32.IsPackaged();
}
