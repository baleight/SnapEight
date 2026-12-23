using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class CaptureCleanupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "SnapEightCleanup_" + Guid.NewGuid().ToString("N"));

    public CaptureCleanupTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private string Touch(string name, int daysOld, string? folder = null)
    {
        string path = Path.Combine(folder ?? _folder, name);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
        return path;
    }

    [Fact]
    public void FindsOnlyOldImages()
    {
        string old = Touch("2026-01-01_120000_a.png", 40);
        string oldPdf = Touch("vecchio.pdf", 31);
        Touch("2026-12-01_120000_b.png", 10);
        Touch("note.txt", 400);
        Directory.CreateDirectory(Path.Combine(_folder, "sotto"));
        Touch("dentro.png", 400, Path.Combine(_folder, "sotto"));

        var expired = CaptureCleanup.FindExpired(_folder, 30, DateTime.UtcNow);
        Assert.Equal(new[] { old, oldPdf }.Order(), expired.Order());
    }

    [Fact]
    public void NeverMeansNothing()
    {
        Touch("a.png", 1000);
        Assert.Empty(CaptureCleanup.FindExpired(_folder, 0, DateTime.UtcNow));
    }

    [Fact]
    public void NothingIsDeletedBeforeTheUserChooses()
    {
        string path = Touch("a.png", 1000);
        var settings = new AppSettings { OutputFolder = _folder, AutoDeleteDays = 30, AutoDeleteAsked = false };
        Assert.Equal(0, CaptureCleanup.Run(settings, DateTime.UtcNow));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void SharedFoldersAreNeverCleaned()
    {
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Assert.False(CaptureCleanup.IsSafeFolder(pictures));
        Assert.False(CaptureCleanup.IsSafeFolder(pictures + "\\"));
        Assert.False(CaptureCleanup.IsSafeFolder(Path.Combine(pictures, "Screenshots")));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.False(CaptureCleanup.IsSafeFolder(@"C:\"));
        Assert.False(CaptureCleanup.IsSafeFolder(@"\\server\share\catture"));
        Assert.True(CaptureCleanup.IsSafeFolder(AppSettings.DefaultOutputFolder));
        Assert.True(CaptureCleanup.IsSafeFolder(_folder));
    }

    [Fact]
    public void MovesOnlySnapEightCaptures()
    {
        string from = Path.Combine(_folder, "Screenshots");
        string to = Path.Combine(_folder, "SnapEight");
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        Touch("2026-12-14_101500_Chrome.png", 1, from);
        Touch("2026-12-14_101600_.jpg", 1, from);
        Touch("Screenshot 2026-12-14 101700.png", 1, from);   // di Windows: resta
        Touch("2026-12-14_101800_doppio.png", 1, from);
        Touch("2026-12-14_101800_doppio.png", 1, to);         // già presente: non si sovrascrive

        Assert.Equal(2, CaptureCleanup.MoveOldCaptures(from, to));
        Assert.True(File.Exists(Path.Combine(to, "2026-12-14_101500_Chrome.png")));
        Assert.True(File.Exists(Path.Combine(to, "2026-12-14_101600_.jpg")));
        Assert.True(File.Exists(Path.Combine(from, "Screenshot 2026-12-14 101700.png")));
        Assert.True(File.Exists(Path.Combine(from, "2026-12-14_101800_doppio.png")));
    }

    [Fact]
    public void OldSettingsMoveCapturesOnlyWithDefaultFolder()
    {
        string path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{ "DefaultsVersion": 1 }""");
        var settings = AppSettings.LoadFrom(path);
        Assert.True(settings.MoveOldCaptures);
        Assert.False(settings.AutoDeleteAsked);
        Assert.Equal(30, settings.AutoDeleteDays);

        // Una cartella scelta dall'utente non si tocca; e una volta migrato non si ripete
        File.WriteAllText(path, """{ "DefaultsVersion": 1, "OutputFolder": "D:\\Catture" }""");
        Assert.False(AppSettings.LoadFrom(path).MoveOldCaptures);
        Assert.False(AppSettings.LoadFrom(path).MoveOldCaptures);

        // Portable (prove): nessuno spostamento
        File.WriteAllText(path, """{ "DefaultsVersion": 1 }""");
        Assert.False(AppSettings.LoadFrom(path, portable: true).MoveOldCaptures);
    }

    [Fact]
    public void Tray_double_click_no_longer_opens_the_folder()
    {
        string path = Path.Combine(_folder, "settings.json");
        Assert.Equal("None", new AppSettings().TrayDoubleClick);
        File.WriteAllText(path, """{ "DefaultsVersion": 2, "TrayDoubleClick": "OpenFolder" }""");
        Assert.Equal("None", AppSettings.LoadFrom(path).TrayDoubleClick);

        // Le altre scelte restano, e anche la cartella se scelta dopo la migrazione
        File.WriteAllText(path, """{ "DefaultsVersion": 2, "TrayDoubleClick": "Region" }""");
        Assert.Equal("Region", AppSettings.LoadFrom(path).TrayDoubleClick);
        File.WriteAllText(path, """{ "DefaultsVersion": 3, "TrayDoubleClick": "OpenFolder" }""");
        Assert.Equal("OpenFolder", AppSettings.LoadFrom(path).TrayDoubleClick);
    }
}
