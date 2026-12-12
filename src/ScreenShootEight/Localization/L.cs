using System.Text.Json;
using ScreenShootEight.Settings;

namespace ScreenShootEight.Localization;

/// <summary>Testi dell'interfaccia: un file JSON incorporato per lingua (it, en).</summary>
internal static class L
{
    private static Dictionary<string, string> _current = [];
    private static Dictionary<string, string> _fallback = [];

    public static string Language { get; private set; } = "it";

    public static void Load(string language)
    {
        _fallback = Read("it");
        _current = language == "it" ? _fallback : Read(language);
        Language = language;
    }

    /// <summary>Il testo per la chiave; se manca, quello italiano; se manca anche quello, la chiave.</summary>
    public static string T(string key) =>
        _current.TryGetValue(key, out var text) ? text
        : _fallback.TryGetValue(key, out text) ? text
        : key;

    public static string T(string key, params object?[] args) => string.Format(T(key), args);

    private static Dictionary<string, string> Read(string language)
    {
        try
        {
            using var stream = typeof(L).Assembly.GetManifestResourceStream($"lang.{language}.json");
            if (stream is null) return [];
            return JsonSerializer.Deserialize(stream, AppJsonContext.Default.DictionaryStringString) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
