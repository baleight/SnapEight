namespace SnapEight.App;

/// <summary>Comportamento delle finestre quando passano a un monitor con un'altra scala (es. 100% → 150%).</summary>
internal static class WindowDpi
{
    /// <summary>
    /// La finestra resta della stessa grandezza quando si sposta su un monitor con DPI diversi.
    /// Il ridimensionamento automatico di WinForms cambiava la finestra e i controlli figli (anche la tela dell'editor),
    /// ma non le icone né l'immagine, preparate in pixel all'apertura: rispetto alla finestra sembravano ingrandite o rimpicciolite.
    /// </summary>
    public static void KeepSizeOnDpiChange(Form form) => form.DpiChanged += (_, e) =>
    {
        e.Cancel = true;
        Log.Info($"DPI cambiati da {e.DeviceDpiOld} a {e.DeviceDpiNew}: la finestra mantiene la sua grandezza");
    };
}
