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
    public async Task NothingIsDeletedBeforeTheUserChooses()
    {
        string path = Touch("a.png", 1000);
        var settings = new AppSettings { OutputFolder = _folder, AutoDeleteDays = 30, AutoDeleteAsked = false };
        Assert.Equal(0, await CaptureCleanup.RunAsync(settings, DateTime.UtcNow));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void SharedFoldersAreNeverCleaned()
    {
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Assert.False(CaptureCleanup.IsSafeFolder(pictures));
        Assert.False(CaptureCleanup.IsSafeFolder(pictures + "/"));
        Assert.False(CaptureCleanup.IsSafeFolder(Path.Combine(pictures, "Screenshots")));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.False(CaptureCleanup.IsSafeFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.False(CaptureCleanup.IsSafeFolder("/"));
        Assert.True(CaptureCleanup.IsSafeFolder(AppSettings.DefaultOutputFolder));
        Assert.True(CaptureCleanup.IsSafeFolder(_folder));
    }
}
