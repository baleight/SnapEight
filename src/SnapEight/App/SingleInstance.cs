using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace SnapEight.App;

/// <summary>Istanza singola: un mutex con nome; la seconda istanza passa i propri argomenti alla prima con una named pipe.</summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly string Id = "SnapEight." + Sanitize(Environment.UserName);
    /// <summary>Limiti di un messaggio inoltrato: gli argomenti di una riga di comando stanno larghi.</summary>
    internal const int MaxMessageBytes = 64 * 1024, MaxArgs = 32;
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
                    await using var server = NamedPipeServerStreamAcl.Create(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 0, 0, CreateSecurity());
                    await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    byte[] message = await ReadLimitedAsync(server, _cts.Token).ConfigureAwait(false);
                    string[] args = ParseMessage(message);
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

    /// <summary>
    /// Solo l'utente corrente può collegarsi alla pipe, e mai da un altro computer (SID NETWORK negato: un divieto vale
    /// prima di qualsiasi permesso).
    /// </summary>
    internal static PipeSecurity CreateSecurity()
    {
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Utente corrente senza SID");
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    /// <summary>Legge il messaggio fino a <see cref="MaxMessageBytes"/>; il resto si scarta.</summary>
    private static async Task<byte[]> ReadLimitedAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[MaxMessageBytes];
        int total = 0, read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), token).ConfigureAwait(false)) > 0) total += read;
        if (total == buffer.Length && await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) > 0)
            Log.Warn("Messaggio dell'istanza singola oltre il limite: troncato");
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
