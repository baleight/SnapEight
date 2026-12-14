using SnapEight.Localization;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class SettingsNavTests
{
    /// <summary>Esegue <paramref name="test"/> su un thread STA, come vogliono i controlli WinForms.</summary>
    private static void RunSta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void CompactSectionsStayOnOneRow(string language)
    {
        RunSta(() =>
        {
            string previous = L.Language;
            L.Load(language);
            try
            {
                // Larghezza del pannello dello storico (380 px a 96 dpi)
                using var form = new Form { ClientSize = new Size(380, 500) };
                var panel = new SettingsPanel(new AppSettings(), compact: true);
                form.Controls.Add(panel);
                form.CreateControl();
                form.PerformLayout();
                panel.PerformLayout();

                var items = panel.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<NavItem>().ToList();
                Assert.Equal(6, items.Count);
                Assert.All(items, i => Assert.Equal(items[0].Top, i.Top));
                Assert.True(items[^1].Right <= panel.ClientSize.Width, $"l'ultima voce esce: {items[^1].Right} > {panel.ClientSize.Width}");
            }
            finally
            {
                L.Load(previous);
            }
        });
    }
}
