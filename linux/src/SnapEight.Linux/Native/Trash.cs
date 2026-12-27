using SnapEight.App;

namespace SnapEight.Native;

/// <summary>Il Cestino del desktop, con <c>gio trash</c>: i file si possono ripristinare.</summary>
internal static class Trash
{
    /// <summary>Sposta i file nel Cestino; falso se almeno uno è rimasto dov'era. Non cancella mai in modo definitivo.</summary>
    public static async Task<bool> SendAsync(IReadOnlyList<string> files)
    {
        bool ok = true;
        // A gruppi: la riga di comando ha una lunghezza massima
        foreach (string[] group in files.Chunk(100))
        {
            var result = await Tools.RunAsync("gio", ["trash", "--", .. group.Select(Path.GetFullPath)]).ConfigureAwait(false);
            if (result.ExitCode == 0) continue;
            ok = false;
            Log.Error("gio trash: " + result.Error);
        }
        return ok;
    }
}
