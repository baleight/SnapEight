using System.Runtime.InteropServices;
using System.Text;

namespace SnapEight.Native;

/// <summary>Errore di ONNX Runtime: manca, è troppo vecchio o ha rifiutato il modello.</summary>
internal sealed class OnnxException(string message) : Exception(message);

/// <summary>
/// ONNX Runtime installato nel sistema (<c>libonnxruntime.so</c>): esegue i modelli del
/// riconoscimento migliorato senza distribuire né scaricare codice. Si usa l'API C, che è una tabella di puntatori a
/// funzione stabile tra le versioni (le voci si aggiungono solo in fondo): servono poche voci, chiamate per indice.
/// La libreria si carica al primo modello, col percorso completo.
/// </summary>
internal static unsafe class OnnxRuntime
{
    // Versione dell'API chiesta alla DLL: bassa, così vanno bene anche le versioni vecchie
    private const uint ApiVersion = 7;

    // Indici in OrtApi (onnxruntime_c_api.h)
    private const int GetErrorMessage = 2, CreateEnv = 3, CreateSessionFromArray = 8, RunSession = 9, CreateSessionOptions = 10,
        SetSessionGraphOptimizationLevel = 23, SetIntraOpNumThreads = 24, SessionGetInputName = 36, SessionGetOutputName = 37,
        CreateTensorWithDataAsOrtValue = 49, GetTensorMutableData = 51, GetDimensionsCount = 61, GetDimensions = 62,
        GetTensorTypeAndShape = 65, CreateCpuMemoryInfo = 69, AllocatorFree = 76, GetAllocatorWithDefaultOptions = 78,
        ReleaseStatus = 93, ReleaseMemoryInfo = 94, ReleaseSession = 95, ReleaseValue = 96,
        ReleaseTensorTypeAndShapeInfo = 99, ReleaseSessionOptions = 100;

    private const int LogError = 3, OptimizeAll = 99, ElementFloat = 1;

    private static readonly Lock Gate = new();
    private static void** _api;
    private static IntPtr _env, _memory;
    private static string? _version;

    /// <summary>Il runtime delle cartelle di sistema: l'unico che si carica, mai una libreria accanto ai file dell'utente.</summary>
    public static string SystemPath { get; } =
        new[] { "/usr/lib", "/usr/lib64", "/usr/lib/x86_64-linux-gnu", "/usr/local/lib" }
            .SelectMany(folder => new[] { Path.Combine(folder, "libonnxruntime.so"), Path.Combine(folder, "libonnxruntime.so.1") })
            .FirstOrDefault(File.Exists) ?? "/usr/lib/libonnxruntime.so";

    public static bool IsPresent => File.Exists(SystemPath);

    /// <summary>La versione del runtime caricato (ad esempio 1.17.1), o null se non è ancora stato caricato.</summary>
    public static string? Version => _version;

    private static void Check(IntPtr status)
    {
        if (status == IntPtr.Zero) return;
        var text = ((delegate* unmanaged[Stdcall]<IntPtr, byte*>)_api[GetErrorMessage])(status);
        string message = Marshal.PtrToStringUTF8((IntPtr)text) ?? "errore sconosciuto";
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseStatus])(status);
        throw new OnnxException(message);
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_api != null) return;
            if (!IsPresent) throw new OnnxException("libonnxruntime.so non è installata");
            IntPtr library = NativeLibrary.Load(SystemPath);
            if (!NativeLibrary.TryGetExport(library, "OrtGetApiBase", out IntPtr export)) throw new OnnxException("OrtGetApiBase non trovato");

            // OrtApiBase: { GetApi(versione), GetVersionString() }
            void** apiBase = (void**)((delegate* unmanaged[Stdcall]<IntPtr>)export)();
            void** api = (void**)((delegate* unmanaged[Stdcall]<uint, IntPtr>)apiBase[0])(ApiVersion);
            if (api == null) throw new OnnxException("versione di ONNX Runtime non supportata");
            string version = Marshal.PtrToStringUTF8((IntPtr)((delegate* unmanaged[Stdcall]<byte*>)apiBase[1])()) ?? "?";

            _api = api;
            try
            {
                fixed (byte* logId = "SnapEight\0"u8)
                fixed (IntPtr* env = &_env, memory = &_memory)
                {
                    Check(((delegate* unmanaged[Stdcall]<int, byte*, IntPtr*, IntPtr>)_api[CreateEnv])(LogError, logId, env));
                    // OrtArenaAllocator = 1, OrtMemTypeDefault = 0
                    Check(((delegate* unmanaged[Stdcall]<int, int, IntPtr*, IntPtr>)_api[CreateCpuMemoryInfo])(1, 0, memory));
                }
            }
            catch
            {
                _api = null;
                throw;
            }
            _version = version;
        }
    }

    /// <summary>Un modello caricato. Non è pensato per chiamate contemporanee: chi lo usa le mette in fila.</summary>
    public sealed class Session : IDisposable
    {
        private IntPtr _session;
        private readonly IntPtr _inputName, _outputName;

        /// <summary>Carica il modello dai suoi byte (già verificati da chi chiama): il file non viene riletto.</summary>
        public Session(byte[] model, int threads)
        {
            EnsureLoaded();
            IntPtr options = IntPtr.Zero;
            try
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr*, IntPtr>)_api[CreateSessionOptions])(&options));
                Check(((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr>)_api[SetSessionGraphOptimizationLevel])(options, OptimizeAll));
                if (threads > 0) Check(((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr>)_api[SetIntraOpNumThreads])(options, threads));
                fixed (byte* data = model)
                fixed (IntPtr* session = &_session)
                {
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, nuint, IntPtr, IntPtr*, IntPtr>)_api[CreateSessionFromArray])(
                        _env, data, (nuint)model.Length, options, session));
                }
                _inputName = Name(SessionGetInputName);
                _outputName = Name(SessionGetOutputName);
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                if (options != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseSessionOptions])(options);
            }
        }

        /// <summary>Il nome del primo ingresso o della prima uscita, copiato in memoria nostra (UTF-8 con terminatore).</summary>
        private IntPtr Name(int function)
        {
            IntPtr allocator, name;
            Check(((delegate* unmanaged[Stdcall]<IntPtr*, IntPtr>)_api[GetAllocatorWithDefaultOptions])(&allocator));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, nuint, IntPtr, IntPtr*, IntPtr>)_api[function])(_session, 0, allocator, &name));
            try
            {
                return Marshal.StringToCoTaskMemUTF8(Marshal.PtrToStringUTF8(name));
            }
            finally
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr>)_api[AllocatorFree])(allocator, name));
            }
        }

        /// <summary>Esegue il modello su un tensore di float e restituisce il primo risultato con la sua forma.</summary>
        public float[] Run(float[] input, long[] shape, out long[] outputShape)
        {
            ObjectDisposedException.ThrowIf(_session == IntPtr.Zero, this);
            IntPtr tensor = IntPtr.Zero, output = IntPtr.Zero, info = IntPtr.Zero;
            fixed (float* data = input)
            fixed (long* dims = shape)
            {
                try
                {
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, void*, nuint, long*, nuint, int, IntPtr*, IntPtr>)_api[CreateTensorWithDataAsOrtValue])(
                        _memory, data, (nuint)input.Length * sizeof(float), dims, (nuint)shape.Length, ElementFloat, &tensor));
                    IntPtr inputName = _inputName, outputName = _outputName;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, IntPtr*, nuint, IntPtr*, nuint, IntPtr*, IntPtr>)_api[RunSession])(
                        _session, IntPtr.Zero, &inputName, &tensor, 1, &outputName, 1, &output));

                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr>)_api[GetTensorTypeAndShape])(output, &info));
                    nuint count;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, nuint*, IntPtr>)_api[GetDimensionsCount])(info, &count));
                    outputShape = new long[(int)count];
                    long total = 1;
                    fixed (long* outDims = outputShape)
                    {
                        Check(((delegate* unmanaged[Stdcall]<IntPtr, long*, nuint, IntPtr>)_api[GetDimensions])(info, outDims, count));
                    }
                    foreach (long d in outputShape) total = checked(total * d);
                    if (total is < 0 or > int.MaxValue / sizeof(float)) throw new OnnxException("risultato troppo grande");

                    float* values;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, float**, IntPtr>)_api[GetTensorMutableData])(output, &values));
                    var result = new float[total];
                    new ReadOnlySpan<float>(values, (int)total).CopyTo(result);
                    return result;
                }
                finally
                {
                    if (info != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseTensorTypeAndShapeInfo])(info);
                    if (output != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseValue])(output);
                    if (tensor != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseValue])(tensor);
                }
            }
        }

        public void Dispose()
        {
            if (_session != IntPtr.Zero)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)_api[ReleaseSession])(_session);
                _session = IntPtr.Zero;
            }
            Marshal.FreeCoTaskMem(_inputName);
            Marshal.FreeCoTaskMem(_outputName);
        }
    }
}
