using System.Runtime.InteropServices;

namespace SnapEight.Native;

internal static partial class Shell32
{
    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    // Se un file non può andare nel Cestino (troppo grande, unità senza Cestino) Windows chiede invece di cancellarlo per sempre
    private const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShFileOpStruct
    {
        public nint Hwnd;
        public uint Func;
        public nint From;
        public nint To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(ref ShFileOpStruct operation);

    /// <summary>
    /// Sposta i file nel Cestino in una sola operazione, senza conferme. Restituisce true se Windows non ha segnalato errori
    /// e l'operazione non è stata annullata.
    /// </summary>
    public static bool SendToRecycleBin(IReadOnlyCollection<string> files)
    {
        if (files.Count == 0) return true;
        // Elenco di percorsi separati da \0 e chiuso da un doppio \0
        string list = string.Join('\0', files) + "\0\0";
        nint from = Marshal.StringToHGlobalUni(list);
        try
        {
            var operation = new ShFileOpStruct
            {
                Func = FoDelete,
                From = from,
                Flags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning,
            };
            return SHFileOperationW(ref operation) == 0 && operation.AnyOperationsAborted == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }
}
