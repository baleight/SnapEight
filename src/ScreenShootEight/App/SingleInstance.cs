using System.IO.Pipes;
using System.Text;

namespace ScreenShootEight.App;

/// <summary>Istanza singola: un mutex con nome; la seconda istanza passa i propri argomenti alla prima con una named pipe.</summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly string Id = "ScreenShootEight." + Sanitize(Environment.UserName);
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>null se un'altra istanza è già attiva (gli argomenti le sono stati inoltrati) o se il comando è --exit e non c'è nulla da chiudere.</summary>
    public static SingleInstance? Acquire(string[] args)
    {
        var mutex = new Mutex(true, @"Local\" + Id, out bool createdNew);
        if (createdNew)
        {
            // --exit senza istanza attiva (per esempio dall'installer): non va avviato il programma solo per chiuderlo
            if (args.Contains("--exit"))
            {
                mutex.ReleaseMutex();
                mutex.Dispose();
                return null;
            }
            return new SingleInstance(mutex);
        }

        mutex.Dispose();
        Forward(args);
        return null;
    }

    private static void Forward(string[] args)
    {
        if (args.Length == 0) return;
        try
        {
            // Chi lancia il comando è in primo piano: cede all'istanza attiva il diritto di portare avanti le sue finestre
            Native.User32.AllowSetForegroundWindow(0xFFFFFFFF);
            using var client = new NamedPipeClientStream(".", Id, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            byte[] data = Encoding.UTF8.GetBytes(string.Join('\n', args));
            client.Write(data, 0, data.Length);
        }
        catch (Exception ex)
        {
            Log.Error("Inoltro degli argomenti all'istanza attiva fallito", ex);
        }
    }

    /// <summary>Ascolta gli argomenti delle istanze successive; <paramref name="onArgs"/> è chiamato sul thread dell'interfaccia.</summary>
    public void Listen(SynchronizationContext ui, Action<string[]> onArgs)
    {
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string text = await reader.ReadToEndAsync(_cts.Token).ConfigureAwait(false);
                    string[] args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (args.Length > 0) ui.Post(_ => onArgs(args), null);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log.Error("Errore nella pipe dell'istanza singola", ex);
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        });
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }
}
