using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SnapEight.App;

namespace SnapEight.Tests;

/// <summary>Spostare l'editor su un monitor con un'altra scala non deve cambiarne le dimensioni.</summary>
public class WindowDpiTests
{
    private const int WmDpiChanged = 0x02E0;

    private sealed class TestForm : Form
    {
        public void Send(ref Message m) => WndProc(ref m);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    /// <summary>Simula ciò che manda Windows quando la finestra passa a un monitor con DPI diversi.</summary>
    private static void SimulateDpiChange(TestForm form, int newDpi, Size suggested)
    {
        var rect = new Rect { Left = form.Left, Top = form.Top, Right = form.Left + suggested.Width, Bottom = form.Top + suggested.Height };
        IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<Rect>());
        try
        {
            Marshal.StructureToPtr(rect, pointer, false);
            var message = Message.Create(form.Handle, WmDpiChanged, (newDpi << 16) | newDpi, pointer);
            form.Send(ref message);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    [Fact]
    public void Window_and_children_keep_their_size_when_the_dpi_changes()
    {
        using var form = new TestForm { AutoScaleMode = AutoScaleMode.Dpi, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 100, 900, 700) };
        var child = new Panel { Size = new Size(400, 300) };
        form.Controls.Add(child);
        WindowDpi.KeepSizeOnDpiChange(form);
        _ = form.Handle;
        int dpi = form.DeviceDpi;
        int other = dpi == 96 ? 144 : 96;

        SimulateDpiChange(form, other, new Size(900 * other / dpi, 700 * other / dpi));

        Assert.Equal(new Size(900, 700), form.Size);
        Assert.Equal(new Size(400, 300), child.Size);
    }
}
