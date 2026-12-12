using System.Text;

namespace ScreenShootEight.App;

/// <summary>Una combinazione di tasti, scritta nelle impostazioni come "Ctrl+Shift+PrintScreen".</summary>
internal readonly record struct Hotkey(Keys Key, bool Ctrl = false, bool Alt = false, bool Shift = false, bool Win = false)
{
    public bool IsEmpty => Key == Keys.None;

    public static Hotkey Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        bool ctrl = false, alt = false, shift = false, win = false;
        Keys key = Keys.None;
        foreach (string raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift" or "maiusc": shift = true; break;
                case "win": win = true; break;
                case "stamp" or "prtsc" or "printscreen": key = Keys.PrintScreen; break;
                default:
                    if (!Enum.TryParse(raw, true, out key) || (key & Keys.Modifiers) != 0) return default;
                    break;
            }
        }
        return key == Keys.None ? default : new Hotkey(key, ctrl, alt, shift, win);
    }

    public static Hotkey FromKeyData(Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.None) return default;
        return new Hotkey(key, (keyData & Keys.Control) != 0, (keyData & Keys.Alt) != 0, (keyData & Keys.Shift) != 0);
    }

    public override string ToString()
    {
        if (IsEmpty) return "";
        var sb = new StringBuilder();
        if (Ctrl) sb.Append("Ctrl+");
        if (Alt) sb.Append("Alt+");
        if (Shift) sb.Append("Shift+");
        if (Win) sb.Append("Win+");
        sb.Append(Key == Keys.PrintScreen ? "PrintScreen" : Key.ToString());
        return sb.ToString();
    }

    /// <summary>Testo per l'utente, con "Stamp" al posto di PrintScreen in italiano.</summary>
    public string ToDisplay(string language) =>
        language == "it" ? ToString().Replace("PrintScreen", "Stamp").Replace("Shift", "Maiusc") : ToString();
}
