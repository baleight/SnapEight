using System.Runtime.InteropServices;

namespace ScreenShootEight.Native;

internal static partial class Kernel32
{
    private const int AppModelErrorNoPackage = 15700;
    private const int ErrorInsufficientBuffer = 122;

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetCurrentPackageFullName(ref uint packageFullNameLength, char* packageFullName);

    /// <summary>true se il processo gira dentro un pacchetto MSIX (per esempio installato dal Microsoft Store).</summary>
    public static unsafe bool IsPackaged()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        return result != AppModelErrorNoPackage && (result == ErrorInsufficientBuffer || result == 0);
    }
}
