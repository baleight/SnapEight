using SnapEight.App;
using SnapEight.Localization;
using SnapEight.Output;

namespace SnapEight.Settings;

/// <summary>
/// La domanda sulla pulizia automatica, una volta sola, a chi non l'ha già scelta nell'installer
/// (per esempio dopo un aggiornamento silenzioso). 30 giorni già selezionati.
/// </summary>
internal sealed class AutoDeleteForm : Form
{
    private readonly ComboBox _days = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };

    public int ChosenDays => CaptureCleanup.DayChoices[Math.Max(0, _days.SelectedIndex)];

    public AutoDeleteForm(string folder, int current, Icon icon)
    {
        Text = L.T("autoDelete.title");
        Icon = icon;
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Font;
        AutoScaleDimensions = new SizeF(7f, 15f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Theme.StyleWindow(this);

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(16, 14, 16, 10), Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = L.T("autoDelete.question", folder), AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(3, 0, 3, 10) });
        foreach (int days in CaptureCleanup.DayChoices) _days.Items.Add(DayName(days));
        int index = Array.IndexOf(CaptureCleanup.DayChoices, current);
        _days.SelectedIndex = index >= 0 ? index : Array.IndexOf(CaptureCleanup.DayChoices, 30);
        layout.Controls.Add(_days);
        layout.Controls.Add(new Label { Text = L.T("autoDelete.hint"), AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = Theme.Current.Muted, Margin = new Padding(3, 10, 3, 6) });

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, Anchor = AnchorStyles.Right, MinimumSize = new Size(80, 0) };
        layout.Controls.Add(ok);
        Controls.Add(layout);
        AcceptButton = ok;
        Theme.StyleControls(this, ok);
    }

    /// <summary>"Mai" o "N giorni", come nelle impostazioni.</summary>
    public static string DayName(int days) => days <= 0 ? L.T("settings.autoDeleteNever") : L.T("settings.autoDeleteDays", days);
}
