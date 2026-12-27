using System.Net.Sockets;
using System.Text;

namespace SnapEight.App;

/// <summary>
/// Istanza singola: un file bloccato e un socket nella cartella privata dell'utente (<c>$XDG_RUNTIME_DIR</c>, permessi 0700);
/// la seconda istanza passa i propri argomenti alla prima.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>Limiti di un messaggio inoltrato: gli argomenti di una riga di comando stanno larghi.</summary>
    internal const int MaxMessageBytes = 64 * 1024, MaxArgs = 32;

    private readonly FileStream _lock;
    private readonly string _socketPath;
    private readonly CancellationTokenSource _cts = new();
    private Socket? _server;

    private SingleInstance(FileStream file, string socketPath) => (_lock, _socketPath) = (file, socketPath);

    /// <summary>La cartella privata per socket e file temporanei delle catture.</summary>
    public static string RuntimeFolder { get; } = CreateRuntimeFolder();

    private static string CreateRuntimeFolder()
    {
        string? root = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        // Senza XDG_RUNTIME_DIR si usa la cache dell'utente: mai /tmp, che è di tutti
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) root = Log.Directory;
        string folder = Path.Combine(root, "snapeight");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    /// <summary>null se un'altra istanza è già attiva (gli argomenti le sono stati inoltrati) o se il comando è --exit e non c'è nulla da chiudere.</summary>
    public static SingleInstance? Acquire(string[] args, string? folder = null)
    {
        folder ??= RuntimeFolder;
        string socket = Path.Combine(folder, "socket");
        try
        {
            var file = new FileStream(Path.Combine(folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (!args.Contains("--exit")) return new SingleInstance(file, socket);
            file.Dispose();
            return null;
        }
        catch (IOException)
        {
            Forward(args, socket);
            return null;
        }
    }

    private static void Forward(string[] args, string path)
    {
        // Avviato di nuovo dal menu delle applicazioni: si mostra lo storico, altrimenti sembrerebbe non succedere nulla
        if (args.Length == 0) args = ["--history"];
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                client.Connect(new UnixDomainSocketEndPoint(path));
                client.Send(Encoding.UTF8.GetBytes(string.Join('\n', args)));
                client.Shutdown(SocketShutdown.Send);
                return;
            }
            catch (SocketException) when (attempt < 30)
            {
                // L'altra istanza sta ancora partendo
                Thread.Sleep(100);
            }
            catch (SocketException ex)
            {
                Log.Error("Inoltro degli argomenti all'istanza attiva fallito", ex);
                return;
            }
        }
    }

    /// <summary>Ascolta gli argomenti delle istanze successive; <paramref name="onArgs"/> è chiamato su un altro thread.</summary>
    public void Listen(Action<string[]> onArgs)
    {
        File.Delete(_socketPath);
        var server = _server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        server.Bind(new UnixDomainSocketEndPoint(_socketPath));
        server.Listen(8);
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await server.AcceptAsync(_cts.Token).ConfigureAwait(false);
                    // Chi si collega e non scrive non deve bloccare gli altri
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    limit.CancelAfter(3000);
                    await using var stream = new NetworkStream(client);
                    string[] args = ParseMessage(await ReadLimitedAsync(stream, limit.Token).ConfigureAwait(false));
                    if (args.Length > 0) onArgs(args);
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (_cts.IsCancellationRequested) return;
                    Log.Error("Errore nel socket dell'istanza singola", ex);
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }
        });
    }

    /// <summary>Legge il messaggio fino a <see cref="MaxMessageBytes"/>; il resto si scarta.</summary>
    private static async Task<byte[]> ReadLimitedAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[MaxMessageBytes];
        int total = 0, read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), token).ConfigureAwait(false)) > 0) total += read;
        return buffer[..total];
    }

    /// <summary>Gli argomenti di un messaggio (uno per riga), al massimo <see cref="MaxArgs"/>.</summary>
    internal static string[] ParseMessage(byte[] message)
    {
        string[] args = Encoding.UTF8.GetString(message).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length <= MaxArgs) return args;
        Log.Warn($"Messaggio dell'istanza singola con {args.Length} argomenti: tenuti i primi {MaxArgs}");
        return args[..MaxArgs];
    }

    public void Dispose()
    {
        _cts.Cancel();
        _server?.Dispose();
        try { File.Delete(_socketPath); } catch (IOException) { }
        _lock.Dispose();
    }
}
