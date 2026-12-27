using System.Text;
using System.Text.RegularExpressions;

namespace SnapEight.Output;

/// <summary>I dati che il modello del nome file può usare.</summary>
internal sealed record FileNameContext(DateTime Time, string Title, string Process, int Width, int Height, int Counter);

/// <summary>Modello del nome file: {yyyy} {MM} {dd} {HH} {mm} {ss} {title} {process} {num:000} {user} {machine} {w} {h}.</summary>
internal static partial class FileNameTemplate
{
    public const int MaxNameLength = 80;
    private const string Invalid = "\\/:*?\"<>|";

    [GeneratedRegex(@"\{(\w+)(?::([^}]*))?\}")]
    private static partial Regex Variable();

    public static bool UsesCounter(string template) => template.Contains("{num", StringComparison.OrdinalIgnoreCase);

    /// <summary>Il percorso relativo senza estensione; un "\" nel modello crea una sottocartella.</summary>
    public static string Expand(string template, FileNameContext context)
    {
        if (string.IsNullOrWhiteSpace(template)) template = "{yyyy}-{MM}-{dd}_{HH}{mm}{ss}";

        var parts = template.Split('\\', '/')
            .Select(segment => Sanitize(Variable().Replace(segment, match => Sanitize(Value(match, context)))))
            // "." e ".." (o solo punti e spazi) porterebbero il file fuori dalla cartella delle catture
            .Where(segment => segment.Trim('.', ' ').Length > 0)
            .ToList();
        if (parts.Count == 0) parts.Add(context.Time.ToString("yyyy-MM-dd_HHmmss"));
        return Path.Combine([.. parts]);
    }

    private static string Value(Match match, FileNameContext c)
    {
        string name = match.Groups[1].Value;
        string format = match.Groups[2].Value;
        return name switch
        {
            "yyyy" or "yy" or "MM" or "dd" or "HH" or "mm" or "ss" => c.Time.ToString(name),
            "title" => c.Title,
            "process" => c.Process,
            "num" => c.Counter.ToString(format.Length > 0 && format.All(ch => ch == '0') ? format : "0"),
            "user" => Environment.UserName,
            "machine" => Environment.MachineName,
            "w" => c.Width.ToString(),
            "h" => c.Height.ToString(),
            _ => match.Value,
        };
    }

    /// <summary>I caratteri non ammessi diventano "_"; al massimo 80 caratteri, senza spazi, punti o "_" ai bordi.</summary>
    public static string Sanitize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            sb.Append(Invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        }
        string result = sb.ToString().Trim(' ', '.', '_');
        if (result.Length > MaxNameLength) result = result[..MaxNameLength].Trim(' ', '.', '_');
        return result;
    }

    /// <summary>Se il file esiste già e non si deve sovrascrivere: "nome (2).png", "nome (3).png"…</summary>
    public static string NextFreePath(string path, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (!exists(path)) return path;
        string folder = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(folder, $"{name} ({i}){extension}");
            if (!exists(candidate)) return candidate;
        }
    }
}
