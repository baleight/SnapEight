using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SnapEight.App;
using SnapEight.Editor;
using SnapEight.Output;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class UpdateSignatureTests
{
    private const string Prefix = "https://github.com/baleight/SnapEight/releases/download/v9.9.9/";

    private static (string File, byte[] Signature, string PublicKey) SignedFile(byte[] content)
    {
        string file = Path.Combine(Path.GetTempPath(), $"snap8-sig-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(file, content);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (file, key.SignData(content, HashAlgorithmName.SHA256), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void Signed_installer_is_accepted_and_any_change_is_rejected()
    {
        var (file, signature, publicKey) = SignedFile(Encoding.ASCII.GetBytes("installer di prova"));
        try
        {
            Assert.True(UpdateChecker.VerifyInstaller(file, signature, publicKey));

            File.WriteAllBytes(file, Encoding.ASCII.GetBytes("installer di provA"));
            Assert.False(UpdateChecker.VerifyInstaller(file, signature, publicKey));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Signature_of_another_key_or_empty_or_garbage_is_rejected()
    {
        var (file, signature, _) = SignedFile([1, 2, 3]);
        try
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string otherKey = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());
            Assert.False(UpdateChecker.VerifyInstaller(file, signature, otherKey));
            Assert.False(UpdateChecker.VerifyInstaller(file, [], otherKey));
            // La chiave vera del programma: si legge e rifiuta una firma qualsiasi senza eccezioni
            Assert.False(UpdateChecker.VerifyInstaller(file, signature));
            Assert.False(UpdateChecker.VerifyInstaller(file, [9, 9, 9]));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static GitHubRelease Release(params (string Name, string Url)[] assets) =>
        new() { TagName = "v9.9.9", Assets = [.. assets.Select(a => new GitHubAsset { Name = a.Name, Url = a.Url })] };

    [Fact]
    public void Release_needs_installer_and_signature_from_this_repository()
    {
        var version = new Version(9, 9, 9);
        const string exe = "SnapEight-Setup-9.9.9.exe";
        Assert.Null(UpdateChecker.FindInstaller(Release((exe, Prefix + exe)), version));
        Assert.Null(UpdateChecker.FindInstaller(Release((exe, Prefix + exe), (exe + ".sig", "https://evil.example/" + exe + ".sig")), version));
        Assert.Null(UpdateChecker.FindInstaller(Release((exe, "https://evil.example/" + exe), (exe + ".sig", Prefix + exe + ".sig")), version));

        var update = UpdateChecker.FindInstaller(Release((exe, Prefix + exe), (exe + ".sig", Prefix + exe + ".sig")), version);
        Assert.NotNull(update);
        Assert.Equal(Prefix + exe + ".sig", update.SignatureUrl);
    }
}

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

    [Theory]
    [InlineData(@"\\server\share\shots", true)]
    [InlineData(@"\\?\UNC\server\share", true)]
    [InlineData("//server/share", true)]
    [InlineData(@"\\?\C:\Users\me\Pictures", false)]
    [InlineData(@"C:\Users\me\Pictures", false)]
    [InlineData("", false)]
    public void Network_paths_are_recognized(string path, bool network) =>
        Assert.Equal(network, AppSettings.IsNetworkPath(path));

    [Fact]
    public void Portable_settings_cannot_redirect_captures_to_an_untrusted_network_folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"snap8-portable-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "settings.json");
        const string share = @"\\attacker\loot";
        try
        {
            File.WriteAllText(path, $$"""{ "OutputFolder": "{{share.Replace(@"\", @"\\")}}", "DefaultsVersion": 1 }""");
            string defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

            var untrusted = AppSettings.LoadFrom(path, portable: true, trustedFolder: () => null);
            Assert.True(untrusted.OutputFolderBlocked);
            Assert.Equal(defaultFolder, untrusted.EffectiveOutputFolder);

            var trusted = AppSettings.LoadFrom(path, portable: true, trustedFolder: () => share);
            Assert.Equal(share, trusted.EffectiveOutputFolder);

            var installed = AppSettings.LoadFrom(path, portable: false, trustedFolder: () => null);
            Assert.Equal(share, installed.EffectiveOutputFolder);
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
