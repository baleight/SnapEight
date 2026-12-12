using System.Text;

namespace ScreenShootEight.App;

/// <summary>Log su file di testo con rotazione (1 MB × 3) in %LOCALAPPDATA%\ScreenShootEight.</summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private const int Keep = 3;
    private static readonly object Gate = new();
    private static string? _path;

    public static string Directory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenShootEight");

    public static string FilePath => _path ??= Path.Combine(Directory, "log.txt");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : message + Environment.NewLine + ex);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                Rotate();
                File.AppendAllText(FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // Il log non deve mai far cadere l'applicazione
        }
    }

    private static void Rotate()
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists || info.Length < MaxBytes) return;
        for (int i = Keep - 1; i >= 1; i--)
        {
            string from = FilePath + "." + i;
            if (File.Exists(from)) File.Move(from, FilePath + "." + (i + 1), true);
        }
        File.Move(FilePath, FilePath + ".1", true);
    }
}
