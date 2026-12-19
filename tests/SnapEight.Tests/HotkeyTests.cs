using System.Windows.Forms;
using SnapEight.App;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("PrintScreen", Keys.PrintScreen, false, false, false)]
    [InlineData("Alt+PrintScreen", Keys.PrintScreen, false, true, false)]
    [InlineData("ctrl + shift + stamp", Keys.PrintScreen, true, false, true)]
    [InlineData("Ctrl+F9", Keys.F9, true, false, false)]
    public void Parse_reads_modifiers_and_key(string text, Keys key, bool ctrl, bool alt, bool shift)
    {
        var hotkey = Hotkey.Parse(text);
        Assert.Equal(new Hotkey(key, ctrl, alt, shift), hotkey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Nonsense")]
    public void Parse_returns_empty_for_invalid_text(string text) => Assert.True(Hotkey.Parse(text).IsEmpty);

    [Fact]
    public void ToString_round_trips()
    {
        var hotkey = new Hotkey(Keys.PrintScreen, Ctrl: true, Shift: true);
        Assert.Equal("Ctrl+Shift+PrintScreen", hotkey.ToString());
        Assert.Equal(hotkey, Hotkey.Parse(hotkey.ToString()));
    }

    [Fact]
    public void Settings_round_trip_through_json()
    {
        string path = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = AppSettings.LoadFrom(path);
            Assert.Equal("PrintScreen", settings.HotkeyRegion);
            settings.JpegQuality = 55;
            settings.LastRegion = [10, 20, 300, 200];
            settings.Save();

            var loaded = AppSettings.LoadFrom(path);
            Assert.Equal(55, loaded.JpegQuality);
            Assert.Equal([10, 20, 300, 200], loaded.LastRegion!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Scroll_settings_have_defaults_and_round_trip()
    {
        string path = Path.Combine(Path.GetTempPath(), "sse-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = AppSettings.LoadFrom(path);
            Assert.Equal("", settings.HotkeyScroll);
            Assert.Equal(30000, settings.ScrollMaxHeight);
            settings.HotkeyScroll = "Ctrl+Alt+S";
            settings.ScrollMaxHeight = 12000;
            settings.Save();

            var loaded = AppSettings.LoadFrom(path);
            Assert.Equal("Ctrl+Alt+S", loaded.HotkeyScroll);
            Assert.Equal(12000, loaded.ScrollMaxHeight);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
