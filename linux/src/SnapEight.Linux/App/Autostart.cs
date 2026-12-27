namespace SnapEight.App;

/// <summary>Avvio con la sessione: un file <c>.desktop</c> in <c>~/.config/autostart</c>, lo standard dei desktop Linux.</summary>
internal static class Autostart
{
    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart", "snapeight.desktop");

    public static bool Enabled
    {
        get => File.Exists(FilePath);
        set
        {
            if (value == Enabled) return;
            if (!value)
            {
                File.Delete(FilePath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, Content(Environment.ProcessPath ?? "snapeight"));
        }
    }

    internal static string Content(string program) =>
        $"""
        [Desktop Entry]
        Type=Application
        Name=SnapEight
        Exec={Quote(program)} --autostart
        Icon=snapeight
        X-GNOME-Autostart-enabled=true

        """;

    /// <summary>Le regole di Exec: virgolette, con ", `, $ e \ preceduti da una barra e % raddoppiato.</summary>
    private static string Quote(string path)
    {
        var text = new System.Text.StringBuilder("\"");
        foreach (char c in path) text.Append(c switch { '"' or '`' or '$' => "\\\\" + c, '\\' => "\\\\\\\\", '%' => "%%", _ => c.ToString() });
        return text.Append('"').ToString();
    }
}
