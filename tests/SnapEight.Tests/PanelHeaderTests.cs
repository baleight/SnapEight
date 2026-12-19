using SnapEight.App;
using SnapEight.Localization;

namespace SnapEight.Tests;

public class PanelHeaderTests
{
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

    /// <summary>Monta l'intestazione in una finestra larga quanto il pannello dello storico (380 px a 96 dpi).</summary>
    private static void InHistoryWidth(string language, string title, Action<PanelHeader> fill, Action<PanelHeader> check)
    {
        RunSta(() =>
        {
            string previous = L.Language;
            L.Load(language);
            try
            {
                using var form = new Form { ClientSize = new Size(380, 300), Font = SystemFonts.MessageBoxFont };
                var header = new PanelHeader(L.T(title), form.Font, 96);
                fill(header);
                form.Controls.Add(header);
                form.CreateControl();
                header.PerformLayout();
                check(header);
            }
            finally
            {
                L.Load(previous);
            }
        });
    }

    private static Bitmap Icon(PanelHeader h) => new(h.ImageScalingSize.Width, h.ImageScalingSize.Height);

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void History_header_fits_on_one_row(string language) => InHistoryWidth(language, "history.heading", h =>
    {
        h.AddIcon("history.close", Icon(h), () => { }, "Esc");
        h.AddIcon("history.settings", Icon(h), () => { });
        h.AddIcon("history.refresh", Icon(h), () => { }, "F5");
        h.AddIcon("history.openFolder", Icon(h), () => { });
        h.AddText("history.ocr", () => { }, ThemedRenderer.Outlined, "Ctrl+T", Icon(h));
    }, h => Assert.All(h.Items.Cast<ToolStripItem>(), item => Assert.Equal(ToolStripItemPlacement.Main, item.Placement)));

    [Theory]
    [InlineData("it")]
    [InlineData("en")]
    public void Settings_header_has_cancel_then_save_then_close(string language) => InHistoryWidth(language, "settings.title", h =>
    {
        h.AddIcon("history.close", Icon(h), () => { }, "Esc");
        h.AddText("settings.save", () => { }, ThemedRenderer.Primary, "Ctrl+S");
        h.AddText("dialog.cancel", () => { }, shortcut: "Esc");
    }, h =>
    {
        Assert.All(h.Items.Cast<ToolStripItem>(), item => Assert.Equal(ToolStripItemPlacement.Main, item.Placement));
        var cancel = h.Items["dialog.cancel"]!;
        var save = h.Items["settings.save"]!;
        var close = h.Items["history.close"]!;
        // Da sinistra: titolo, Annulla, Salva (principale), X
        Assert.True(h.Title.Bounds.Right <= cancel.Bounds.Left);
        Assert.True(cancel.Bounds.Right <= save.Bounds.Left);
        Assert.True(save.Bounds.Right <= close.Bounds.Left);
        Assert.Same(ThemedRenderer.Primary, save.Tag);
        Assert.Equal($"{L.T("settings.save")} (Ctrl+S)", save.ToolTipText);
    });
}
