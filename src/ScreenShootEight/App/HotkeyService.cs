using ScreenShootEight.Native;

namespace ScreenShootEight.App;

/// <summary>Hotkey globali con RegisterHotKey su una finestra nascosta: nessun hook, nessun costo su ogni tasto.</summary>
internal sealed class HotkeyService : NativeWindow, IDisposable
{
    private const int WmHotkey = 0x0312;
    private readonly Dictionary<int, Action> _actions = [];
    private int _nextId = 1;

    public HotkeyService()
    {
        CreateHandle(new CreateParams { Caption = "ScreenShootEight.Hotkeys" });
    }

    /// <summary>false se la combinazione è già usata da un altro programma.</summary>
    public bool Register(Hotkey hotkey, Action action)
    {
        if (hotkey.IsEmpty) return true;
        uint modifiers = User32.MOD_NOREPEAT;
        if (hotkey.Alt) modifiers |= User32.MOD_ALT;
        if (hotkey.Ctrl) modifiers |= User32.MOD_CONTROL;
        if (hotkey.Shift) modifiers |= User32.MOD_SHIFT;
        if (hotkey.Win) modifiers |= User32.MOD_WIN;

        int id = _nextId++;
        if (!User32.RegisterHotKey(Handle, id, modifiers, (uint)hotkey.Key)) return false;
        _actions[id] = action;
        return true;
    }

    public void Clear()
    {
        foreach (int id in _actions.Keys) User32.UnregisterHotKey(Handle, id);
        _actions.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && _actions.TryGetValue((int)m.WParam, out var action))
        {
            try { action(); }
            catch (Exception ex) { Log.Error("Errore nell'azione della hotkey", ex); }
            return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        Clear();
        DestroyHandle();
    }
}
