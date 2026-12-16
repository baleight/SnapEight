using SnapEight.App;

namespace SnapEight.Tests;

public class StoreMigrationTests
{
    private const string Folder = @"C:\Users\prova\AppData\Local\Programs\SnapEight";

    [Fact]
    public void AcceptsInnoUninstallerInsideInstallFolder()
    {
        Assert.Equal(Folder + @"\unins000.exe", StoreMigration.ValidateUninstaller($"\"{Folder}\\unins000.exe\"", Folder + @"\"));
        Assert.Equal(Folder + @"\unins001.exe", StoreMigration.ValidateUninstaller($"\"{Folder}\\UNINS001.exe\"", Folder), ignoreCase: true);
    }

    [Theory]
    [InlineData(null, Folder)]
    [InlineData("", Folder)]
    [InlineData("\"" + Folder + "\\unins000.exe\"", null)]
    [InlineData("\"" + Folder + "\\unins000.exe\"", "")]
    [InlineData(Folder + "\\unins000.exe", Folder)]                                  // senza virgolette
    [InlineData("\"" + Folder + "\\unins000.exe\" /extra", Folder)]                  // argomenti aggiunti
    [InlineData("\"" + Folder + "\\altro.exe\"", Folder)]                            // non è un disinstallatore
    [InlineData("\"" + Folder + "\\unins000.exe.cmd\"", Folder)]
    [InlineData("\"C:\\Windows\\System32\\unins000.exe\"", Folder)]                  // fuori dalla cartella
    [InlineData("\"" + Folder + "\\..\\Altro\\unins000.exe\"", Folder)]              // esce con ..
    [InlineData("\"" + Folder + "\\sub\\unins000.exe\"", Folder)]
    [InlineData("\"\\\\server\\share\\unins000.exe\"", "\\\\server\\share")]         // rete
    [InlineData("\"unins000.exe\"", Folder)]                                         // relativo
    public void RejectsAnythingElse(string? uninstallString, string? installLocation)
    {
        Assert.Null(StoreMigration.ValidateUninstaller(uninstallString, installLocation));
    }
}
