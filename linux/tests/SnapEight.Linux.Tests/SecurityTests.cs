using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SnapEight.App;
using SnapEight.Editor;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class LocalInputTests
{
    [Fact]
    public void Forwarded_message_keeps_at_most_the_allowed_arguments()
    {
        byte[] message = Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(0, 100).Select(i => "--history")));
        Assert.Equal(SingleInstance.MaxArgs, SingleInstance.ParseMessage(message).Length);
        Assert.Equal(["--region", "C:\\a.png"], SingleInstance.ParseMessage(Encoding.UTF8.GetBytes("--region\nC:\\a.png\n")));
    }

    [Fact]
    public void Only_existing_images_open_from_the_command_line()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"snap8-args-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string png = Path.Combine(folder, "a.png"), bat = Path.Combine(folder, "a.bat");
            File.WriteAllBytes(png, [0]);
            File.WriteAllText(bat, "echo");
            Assert.True(AppController.IsOpenableFile(png));
            Assert.False(AppController.IsOpenableFile(bat));
            Assert.False(AppController.IsOpenableFile(Path.Combine(folder, "missing.png")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void File_names_stay_inside_the_capture_folder()
    {
        var context = new FileNameContext(new DateTime(2026, 12, 14, 10, 0, 0), "titolo", "app", 10, 10, 1);
        string expanded = FileNameTemplate.Expand(@"..\..\Startup\{yyyy}", context);
        Assert.DoesNotContain("..", expanded);

        string folder = Path.Combine(Path.GetTempPath(), "snap8-captures");
        string inside = Destinations.InsideFolder(folder, @"..\..\evil.png");
        Assert.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, inside);
        Assert.Equal("evil.png", Path.GetFileName(inside));
        Assert.Equal(Path.Combine(Path.GetFullPath(folder), "sub", "a.png"), Destinations.InsideFolder(folder, @"sub\a.png"));
    }
}

public class UntrustedDataLimitTests
{
    [Theory]
    [InlineData(40000, 10)]
    [InlineData(20000, 20000)]
    [InlineData(0, 10)]
    public void Oversized_images_are_rejected(int width, int height) =>
        Assert.Throws<InvalidDataException>(() => ImageWriter.CheckSize(width, height));

    [Fact]
    public void Normal_images_pass() => ImageWriter.CheckSize(7680, 4320);

    [Fact]
    public void Project_with_too_many_objects_is_ignored()
    {
        using var background = new Bitmap(10, 10);
        string encoded;
        using (var stream = new MemoryStream())
        {
            background.Save(stream, ImageFormat.Png);
            encoded = Convert.ToBase64String(stream.ToArray());
        }
        var data = new ProjectData
        {
            Version = 1, Width = 10, Height = 10, Background = encoded,
            Items = [.. Enumerable.Range(0, 10_001).Select(_ => new ItemData { Kind = "Rect", Bounds = [0, 0, 1, 1] })],
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data, AppJsonContext.Default.ProjectData);
        using var zipped = new MemoryStream();
        using (var zip = new ZLibStream(zipped, CompressionLevel.Fastest, true)) zip.Write(json);
        byte[] png = EditorProject.EncodePng(background, background, [], 1);
        Assert.Null(EditorProject.TryRead(PngChunks.Insert(png, EditorProject.ChunkType, zipped.ToArray())));
    }
}
