using SnapEight.App;
using SnapEight.Localization;

namespace SnapEight.Editor;

/// <summary>Piccole finestre di dialogo dell'editor, costruite in codice.</summary>
internal static class Dialogs
{
    private static Form CreateDialog(string title, int width, int height)
    {
        var form = NewDialog(title, width, height);
        Theme.StyleWindow(form);
        return form;
    }

    private static Form NewDialog(string title, int width, int height) => new()
    {
        Text = title,
        FormBorderStyle = FormBorderStyle.FixedDialog,
        StartPosition = FormStartPosition.CenterParent,
        MinimizeBox = false,
        MaximizeBox = false,
        ShowInTaskbar = false,
        AutoScaleMode = AutoScaleMode.Font,
        AutoScaleDimensions = new SizeF(7f, 15f),
        Font = SystemFonts.MessageBoxFont,
        ClientSize = new Size(width, height),
    };

    private static void AddButtons(Form form, int y)
    {
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(form.ClientSize.Width - 176, y, 80, 27) };
        var cancel = new Button { Text = L.T("dialog.cancel"), DialogResult = DialogResult.Cancel, Bounds = new Rectangle(form.ClientSize.Width - 90, y, 80, 27) };
        Theme.StyleButton(ok, primary: true);
        Theme.StyleButton(cancel);
        form.Controls.Add(ok);
        form.Controls.Add(cancel);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
    }

    private static NumericUpDown AddNumber(Form form, string label, int y, int min, int max, int value)
    {
        form.Controls.Add(new Label { Text = label, Bounds = new Rectangle(12, y + 3, 110, 20) });
        var box = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Bounds = new Rectangle(126, y, 90, 23) };
        form.Controls.Add(box);
        return box;
    }

    /// <summary>Nuova dimensione dell'immagine, con proporzioni bloccate (opzione).</summary>
    public static Size? AskSize(IWin32Window owner, Size current)
    {
        using var form = CreateDialog(L.T("resize.title"), 300, 150);
        var width = AddNumber(form, L.T("resize.width"), 14, 1, 30000, current.Width);
        var height = AddNumber(form, L.T("resize.height"), 46, 1, 30000, current.Height);
        var keep = new CheckBox { Text = L.T("resize.keepRatio"), Checked = true, Bounds = new Rectangle(126, 76, 170, 22) };
        form.Controls.Add(keep);
        AddButtons(form, 112);

        double ratio = current.Width / (double)current.Height;
        bool updating = false;
        width.ValueChanged += (_, _) =>
        {
            if (updating || !keep.Checked) return;
            updating = true;
            height.Value = Math.Clamp((decimal)Math.Round((double)width.Value / ratio), 1, 30000);
            updating = false;
        };
        height.ValueChanged += (_, _) =>
        {
            if (updating || !keep.Checked) return;
            updating = true;
            width.Value = Math.Clamp((decimal)Math.Round((double)height.Value * ratio), 1, 30000);
            updating = false;
        };

        return form.ShowDialog(owner) == DialogResult.OK ? new Size((int)width.Value, (int)height.Value) : null;
    }

    /// <summary>Spessore e colore del bordo da aggiungere attorno all'immagine.</summary>
    public static (int Thickness, Color Color)? AskBorder(IWin32Window owner, Color initial)
    {
        using var form = CreateDialog(L.T("border.title"), 300, 118);
        var thickness = AddNumber(form, L.T("border.thickness"), 14, 1, 100, 2);
        form.Controls.Add(new Label { Text = L.T("border.color"), Bounds = new Rectangle(12, 49, 110, 20) });
        var color = new Button { BackColor = initial, FlatStyle = FlatStyle.Flat, Bounds = new Rectangle(126, 46, 90, 23) };
        color.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = color.BackColor, FullOpen = true };
            if (dialog.ShowDialog(form) == DialogResult.OK) color.BackColor = dialog.Color;
        };
        form.Controls.Add(color);
        AddButtons(form, 80);
        return form.ShowDialog(owner) == DialogResult.OK ? ((int)thickness.Value, color.BackColor) : null;
    }
}
