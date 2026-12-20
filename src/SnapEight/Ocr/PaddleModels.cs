using System.Security.Cryptography;
using SnapEight.Native;
using SnapEight.Settings;

namespace SnapEight.Ocr;

/// <summary>Un file da scaricare: dove sta, quanto è grande e la sua impronta SHA-256.</summary>
internal sealed record PaddleFile(string Name, string Url, long Size, string Sha256);

/// <summary>Un modello: il file ONNX e, per i modelli di lettura, il file di configurazione con l'elenco dei caratteri.</summary>
internal sealed record PaddleModel(string Id, PaddleFile Onnx, PaddleFile? Config);

/// <summary>
/// I modelli PP-OCRv5 "mobile" pubblicati da PaddlePaddle su Hugging Face in formato ONNX (Apache 2.0), fissati a una
/// revisione precisa. Si scaricano solo se l'utente attiva il riconoscimento migliorato; ogni file vale solo se dimensione
/// e SHA-256 corrispondono a quelli scritti qui, sia appena scaricato sia ogni volta che viene caricato.
/// </summary>
internal static class PaddleModels
{
    private static PaddleFile Remote(string name, string repository, string revision, string file, long size, string sha256) =>
        new(name, $"https://huggingface.co/PaddlePaddle/{repository}/resolve/{revision}/{file}", size, sha256);

    private static PaddleModel Reader(string id, string repository, string revision, long onnxSize, string onnxSha, long configSize, string configSha) =>
        new(id, Remote(id + ".onnx", repository, revision, "inference.onnx", onnxSize, onnxSha),
            Remote(id + ".yml", repository, revision, "inference.yml", configSize, configSha));

    /// <summary>Trova le righe di testo: lo stesso per tutte le lingue.</summary>
    public static readonly PaddleModel Detection = new("det",
        Remote("det.onnx", "PP-OCRv5_mobile_det_onnx", "e6f4fa85f00e168c862bc462aebca69eef9b3d3d", "inference.onnx",
            4826518, "a431985659dc921974177a95adcfbb90fd9e51989a5e04d70d0b75f597b6e61d"), null);

    /// <summary>Alfabeto latino: italiano, inglese e le altre lingue europee occidentali.</summary>
    public static readonly PaddleModel Latin = Reader("latin", "latin_PP-OCRv5_mobile_rec_onnx", "89d3a50e2c27e2e7cceeab0e944c25c807d5db4f",
        8042023, "7888113072263cb471b93f66dd5e2ad70548dc526fa1ace760d0d973dd121498", 6817, "0bbe984570f597af3638e50bdf2e8276f3ab26a61966096538b3b0d1849f5c84");

    /// <summary>Cinese, giapponese e inglese.</summary>
    public static readonly PaddleModel Chinese = Reader("ch", "PP-OCRv5_mobile_rec_onnx", "ed152b8b495f84de93cda5709d768548a9127622",
        16534782, "da72dc72ca4dc220df0dfde68c1dedc31c58d3e76a25871122e5056227d50092", 148345, "5dfeb2777f6d0db8177d8128a8acfcf6e6276dc4ac73ea3bf0dc06d6a5e85d8e");

    public static readonly PaddleModel Korean = Reader("korean", "korean_PP-OCRv5_mobile_rec_onnx", "5c6f574b8e2230adf4287b33e736d71b9fabd28e",
        13418787, "92f0b7785e64fc9090106a241cf4c1eb97472824558272751b88a2a4476d3a08", 96039, "f757fa1c40e99edcf27e9cce879b93eb2a51fa46f5ef39095689b8c37dd75998");

    /// <summary>Russo, ucraino, bielorusso.</summary>
    public static readonly PaddleModel EastSlavic = Reader("eslav", "eslav_PP-OCRv5_mobile_rec_onnx", "9a32171fc5718746875e1a261818884517975013",
        7887627, "b3018ef2b09a0250b6e0c8e871c927098363e5fd4df890cc68e8358eb0aaf1bd", 4538, "025039bac23eb4a308efcefa4d58eab3af440767815c6ba6938468bf6353ee5a");

    /// <summary>Le altre lingue in cirillico.</summary>
    public static readonly PaddleModel Cyrillic = Reader("cyrillic", "cyrillic_PP-OCRv5_mobile_rec_onnx", "2cef88145434beb8afa9dd82d77d799eb1ad7b29",
        8048799, "5371ee1ddaa7983cc62d0818d99e982b6804638c85e4f960d59a574094e172e5", 6991, "5c76cc91fa98410178a09f498db10050d0ec1634a660053d3005ab7be581f501");

    public static readonly PaddleModel Greek = Reader("el", "el_PP-OCRv5_mobile_rec_onnx", "8152b89d2ee0e1d4c92decab75fe75e5e3d836b6",
        7808735, "2acf17fcaea2bc81b878e311e6263b8885f48bb03796f75f9f30ed3242bbaa6d", 3317, "17d85b2fe2d2f24cd4ab07bcbc33e0c126859b956ced36e281dc65e2d0c1f0bf");

    /// <summary>Il modello di lettura per una lingua (tag come it-IT). Le lingue senza un modello loro usano quello latino.</summary>
    public static PaddleModel ForLanguage(string? languageTag)
    {
        string tag = (languageTag ?? "").Trim();
        if (tag.Length == 0) tag = System.Globalization.CultureInfo.CurrentUICulture.Name;
        string language = tag.Split('-', '_')[0].ToLowerInvariant();
        return language switch
        {
            "zh" or "ja" => Chinese,
            "ko" => Korean,
            "ru" or "uk" or "be" => EastSlavic,
            "bg" or "sr" or "mk" or "kk" or "ky" or "mn" or "tg" => Cyrillic,
            "el" => Greek,
            _ => Latin,
        };
    }

    /// <summary>I file che servono per leggere con questo modello.</summary>
    public static PaddleFile[] FilesFor(PaddleModel model) => [Detection.Onnx, model.Onnx, model.Config!];

    public static long DownloadSize(string folder, PaddleModel model) => FilesFor(model).Where(file => !IsPresent(folder, file)).Sum(file => file.Size);

    /// <summary>La cartella dei modelli: accanto a <c>settings.json</c> in modalità portable, altrimenti nei dati locali dell'utente.</summary>
    public static string Folder(AppSettings settings) =>
        settings.Portable && Path.GetDirectoryName(settings.FilePath) is { Length: > 0 } portable
            ? Path.Combine(portable, "OcrModels")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapEight", "OcrModels");

    /// <summary>Il file c'è e ha la dimensione giusta. L'impronta si controlla quando lo si carica.</summary>
    private static bool IsPresent(string folder, PaddleFile file)
    {
        try
        {
            var info = new FileInfo(Path.Combine(folder, file.Name));
            return info.Exists && info.Length == file.Size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsInstalled(string folder, PaddleModel model) => FilesFor(model).All(file => IsPresent(folder, file));

    /// <summary>Legge un file dei modelli solo se è esattamente quello atteso.</summary>
    public static byte[] ReadVerified(string folder, PaddleFile file)
    {
        string path = Path.Combine(folder, file.Name);
        var info = new FileInfo(path);
        if (!info.Exists) throw new OnnxException("manca " + file.Name);
        if (info.Length != file.Size) throw new OnnxException(file.Name + " ha una dimensione inattesa");
        byte[] bytes = File.ReadAllBytes(path);
        if (!Matches(bytes, file)) throw new OnnxException(file.Name + " non corrisponde all'originale");
        return bytes;
    }

    private static bool Matches(byte[] bytes, PaddleFile file) =>
        bytes.LongLength == file.Size && string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Scarica i file che mancano. Ogni file arriva in memoria (al massimo la dimensione attesa), si verifica e solo allora
    /// viene scritto: nella cartella non resta mai un file diverso dall'originale. <paramref name="progress"/> va da 0 a 1.
    /// </summary>
    public static async Task InstallAsync(string folder, PaddleModel model, IProgress<double>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        var missing = FilesFor(model).Where(file => !IsPresent(folder, file)).ToList();
        long total = Math.Max(1, missing.Sum(file => file.Size)), done = 0;
        if (missing.Count == 0) return;

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SnapEight");
        foreach (var file in missing)
        {
            using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            // Anche dopo i reindirizzamenti
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new OnnxException("download non HTTPS");
            if (response.Content.Headers.ContentLength is { } length && length != file.Size) throw new OnnxException(file.Name + " ha una dimensione inattesa");

            var bytes = new byte[file.Size];
            int read = 0;
            await using (var stream = await response.Content.ReadAsStreamAsync(cancel))
            {
                while (read < bytes.Length)
                {
                    int n = await stream.ReadAsync(bytes.AsMemory(read), cancel);
                    if (n == 0) break;
                    read += n;
                    progress?.Report((done + read) / (double)total);
                }
                // Un byte in più dell'atteso: non è il file giusto
                if (read != bytes.Length || await stream.ReadAsync(new byte[1], cancel) != 0) throw new OnnxException(file.Name + " ha una dimensione inattesa");
            }
            if (!Matches(bytes, file)) throw new OnnxException(file.Name + " non corrisponde all'originale");

            string path = Path.Combine(folder, file.Name), partial = path + ".part";
            await File.WriteAllBytesAsync(partial, bytes, cancel);
            File.Move(partial, path, overwrite: true);
            done += file.Size;
        }
        progress?.Report(1);
    }

    /// <summary>Toglie i modelli scaricati.</summary>
    public static void Remove(string folder)
    {
        PaddleOcr.Unload();
        if (!Directory.Exists(folder)) return;
        foreach (string path in Directory.EnumerateFiles(folder))
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) File.Delete(path);
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }
}
