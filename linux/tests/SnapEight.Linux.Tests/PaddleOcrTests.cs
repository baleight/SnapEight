using System.Drawing;
using System.Security.Cryptography;
using SnapEight.Native;
using SnapEight.Ocr;
using SnapEight.Settings;

namespace SnapEight.Tests;

public class PaddleOcrTests
{
    [Fact]
    public void Boxes_come_from_connected_zones_and_grow_around_the_text_core()
    {
        const int width = 64, height = 32;
        var map = new float[width * height];
        void Fill(int x0, int y0, int x1, int y1, float value)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++) map[y * width + x] = value;
            }
        }
        Fill(4, 4, 23, 9, 0.9f);     // una riga: 20×6
        Fill(40, 4, 59, 9, 0.9f);    // un'altra sulla stessa altezza, staccata
        Fill(4, 20, 23, 25, 0.4f);   // sopra la soglia dei pixel ma poco sicura: scartata
        Fill(40, 20, 41, 21, 0.9f);  // troppo piccola

        var boxes = PaddleOcr.Boxes(map, width, height, 2f, 2f, 128, 64);
        Assert.Equal(2, boxes.Count);
        // 20×6 cresce di 20·6·1,5 / (2·26) ≈ 3,46 pixel per lato, poi tutto raddoppia per tornare all'immagine
        var first = boxes.OrderBy(box => box.Left).First();
        Assert.Equal((4 - 3.4615f) * 2, first.Left, 2);
        Assert.Equal((24 + 3.4615f) * 2, first.Right, 2);
        Assert.Equal((4 - 3.4615f) * 2, first.Top, 2);
        Assert.Equal((10 + 3.4615f) * 2, first.Bottom, 2);
    }

    /// <summary>Probabilità finte: a ogni colonna la classe indicata vale 0,9.</summary>
    private static float[] Steps(int classes, params int[] best)
    {
        var values = new float[best.Length * classes];
        for (int t = 0; t < best.Length; t++) values[t * classes + best[t]] = 0.9f;
        return values;
    }

    [Fact]
    public void Decode_collapses_repeats_and_places_words_from_the_columns()
    {
        string[] chars = ["a", "b", "c"];
        const int classes = 5, space = 4; // vuoto, a, b, c, spazio
        // "ab c": la a ripetuta su due colonne conta una volta, il vuoto in mezzo separa due b vere
        int[] best = [0, 1, 1, 2, 0, 2, space, 0, 3, 0];
        var line = PaddleOcr.Decode(Steps(classes, best), best.Length, classes, chars, new RectangleF(100, 10, 200, 20), 1f);

        Assert.NotNull(line);
        Assert.Equal(["abb", "c"], line.Words.Select(word => word.Text));
        Assert.Equal(100f, line.Words[0].Bounds.Left);
        Assert.Equal(300f, line.Words[1].Bounds.Right);
        Assert.True(line.Words[0].Bounds.Right <= line.Words[1].Bounds.Left);
        // La c sta nella colonna 8 di 10: il suo rettangolo la contiene
        Assert.True(line.Words[1].Bounds.Left < 100 + 8.5f / 10 * 200);
        Assert.False(line.Words[1].AfterGap);
    }

    [Fact]
    public void Decode_marks_a_wide_gap_as_a_column_and_ignores_padding()
    {
        string[] chars = ["a", "b"];
        const int classes = 4, space = 3;
        var best = new int[40];
        best[1] = 1;
        best[2] = space;
        best[18] = 2;
        // La riga occupa metà del tensore (stretch 2): le colonne oltre la metà sono riempimento
        var line = PaddleOcr.Decode(Steps(classes, best), best.Length, classes, chars, new RectangleF(0, 0, 400, 10), 2f);
        Assert.NotNull(line);
        Assert.Equal(2, line.Words.Count);
        Assert.True(line.Words[1].AfterGap);
        Assert.Equal("a\tb", OcrLayout.Text([line]));
        Assert.True(line.Words[1].Bounds.Left > 300);
    }

    [Fact]
    public void Decode_drops_empty_and_uncertain_lines()
    {
        string[] chars = ["a"];
        Assert.Null(PaddleOcr.Decode(Steps(3, 0, 0, 0), 3, 3, chars, new RectangleF(0, 0, 50, 10), 1f));
        var weak = new float[] { 0.3f, 0.4f, 0f };
        Assert.Null(PaddleOcr.Decode(weak, 1, 3, chars, new RectangleF(0, 0, 50, 10), 1f));
    }

    [Fact]
    public void Dictionary_is_read_from_the_model_configuration()
    {
        string yaml = "Global:\n  model_name: x\nPostProcess:\n  name: CTCLabelDecode\n  character_dict:\n" +
            "  - '0'\n  - A\n  - à\n  - ''''\n  - '\"'\n  - \"\\\\\"\n  - \"\\u3000\"\n  - '#'\n  - '-'\n  - ':'\nOther:\n  - no\n";
        Assert.Equal(["0", "A", "à", "'", "\"", "\\", "\u3000", "#", "-", ":"], PaddleOcr.ParseDictionary(yaml));
        Assert.Throws<OnnxException>(() => PaddleOcr.ParseDictionary("PostProcess:\n  name: x\n"));
    }

    [Fact]
    public void Tensor_is_filled_in_bgr_planes_and_normalized()
    {
        // Un pixel blu e uno bianco, senza ridimensionare
        var image = new PixelImage([255, 0, 0, 255, 255, 255, 255, 255], 2, 1);
        var tensor = new float[3 * 2];
        PaddleOcr.FillTensor(image, new RectangleF(0, 0, 2, 1), tensor, 0, 2, 1, 2, 1, [0.5f, 0.5f, 0.5f], [0.5f, 0.5f, 0.5f]);
        Assert.Equal([1f, 1f, -1f, 1f, -1f, 1f], tensor);
    }

    [Fact]
    public void Pixels_are_copied_with_transparency_turned_white()
    {
        using var bitmap = new Bitmap(2, 1);
        bitmap.SetPixel(0, 0, Color.FromArgb(255, 10, 20, 30));
        bitmap.SetPixel(1, 0, Color.FromArgb(0, 0, 0, 0));
        var image = PixelImage.From(bitmap);
        Assert.Equal([30, 20, 10, 255, 255, 255, 255, 255], image.Pixels);
    }

    [Theory]
    [InlineData("it-IT", "latin")]
    [InlineData("en-US", "latin")]
    [InlineData("de", "latin")]
    [InlineData("ja-JP", "ch")]
    [InlineData("zh-Hans-CN", "ch")]
    [InlineData("ko-KR", "korean")]
    [InlineData("ru-RU", "eslav")]
    [InlineData("bg-BG", "cyrillic")]
    [InlineData("el-GR", "el")]
    public void Each_language_has_its_reading_model(string tag, string model) =>
        Assert.Equal(model, PaddleModels.ForLanguage(tag).Id);

    [Fact]
    public void Models_come_from_pinned_revisions_over_https()
    {
        foreach (var model in new[] { PaddleModels.Latin, PaddleModels.Chinese, PaddleModels.Korean, PaddleModels.EastSlavic, PaddleModels.Cyrillic, PaddleModels.Greek })
        {
            foreach (var file in PaddleModels.FilesFor(model))
            {
                Assert.StartsWith("https://huggingface.co/PaddlePaddle/", file.Url);
                // Una revisione precisa (40 cifre esadecimali), mai "main": il contenuto non può cambiare sotto i piedi
                Assert.Matches("/resolve/[0-9a-f]{40}/inference\\.(onnx|yml)$", file.Url);
                Assert.Matches("^[0-9a-f]{64}$", file.Sha256);
                Assert.True(file.Size > 0);
            }
        }
    }

    [Fact]
    public void A_model_file_is_used_only_if_it_is_exactly_the_expected_one()
    {
        string folder = Path.Combine(Path.GetTempPath(), "snapeight-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            byte[] good = [1, 2, 3, 4];
            var file = new PaddleFile("m.onnx", "https://example.invalid/m.onnx", good.Length, Convert.ToHexString(SHA256.HashData(good)));
            Assert.Throws<OnnxException>(() => PaddleModels.ReadVerified(folder, file));

            File.WriteAllBytes(Path.Combine(folder, file.Name), good);
            Assert.Equal(good, PaddleModels.ReadVerified(folder, file));

            // Stessa dimensione, contenuto diverso
            File.WriteAllBytes(Path.Combine(folder, file.Name), [1, 2, 3, 5]);
            Assert.Throws<OnnxException>(() => PaddleModels.ReadVerified(folder, file));

            File.WriteAllBytes(Path.Combine(folder, file.Name), [1, 2, 3, 4, 5]);
            Assert.Throws<OnnxException>(() => PaddleModels.ReadVerified(folder, file));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Removing_the_models_leaves_other_files_alone()
    {
        string folder = Path.Combine(Path.GetTempPath(), "snapeight-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "det.onnx"), "x");
            File.WriteAllText(Path.Combine(folder, "latin.yml"), "x");
            File.WriteAllText(Path.Combine(folder, "nota.txt"), "x");
            PaddleModels.Remove(folder);
            Assert.Equal(["nota.txt"], Directory.GetFiles(folder).Select(Path.GetFileName));
            Assert.False(PaddleModels.IsInstalled(folder, PaddleModels.Latin));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Speed_is_estimated_before_and_measured_after()
    {
        Assert.Equal(OcrSpeed.Slower, OcrHardware.Estimate(16, avx2: true, ramGb: 32));
        Assert.Equal(OcrSpeed.VerySlow, OcrHardware.Estimate(2, avx2: true, ramGb: 8));
        Assert.Equal(OcrSpeed.VerySlow, OcrHardware.Estimate(8, avx2: false, ramGb: 16));
        Assert.Equal(OcrSpeed.VerySlow, OcrHardware.Estimate(8, avx2: true, ramGb: 2));
        Assert.Equal(OcrSpeed.Fast, OcrHardware.Classify(300));
        Assert.Equal(OcrSpeed.Slower, OcrHardware.Classify(900));
        Assert.Equal(OcrSpeed.VerySlow, OcrHardware.Classify(5000));
    }

    [Fact]
    public async Task Without_the_models_tesseract_is_used()
    {
        if ((await SystemOcr.InstalledAsync()).Count == 0) return;
        // Attivo nelle impostazioni ma senza modelli (cartella vuota): si legge lo stesso
        string folder = Path.Combine(Path.GetTempPath(), "snapeight-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var settings = new AppSettings { OcrEnhanced = true };
            typeof(AppSettings).GetProperty(nameof(AppSettings.Portable))!.SetValue(settings, true);
            typeof(AppSettings).GetProperty(nameof(AppSettings.FilePath))!.SetValue(settings, Path.Combine(folder, "settings.json"));
            Assert.Equal(Path.Combine(folder, "OcrModels"), PaddleModels.Folder(settings));

            using var sample = OcrHardware.CreateSample();
            string text = await TextRecognizer.RecognizeAsync(sample, settings);
            Assert.Contains(OcrHardware.SampleToken, text);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Enhanced_engine_reads_the_sample_when_it_is_installed()
    {
        // Si prova solo se su questo PC i modelli sono stati scaricati
        // (o stanno nella cartella indicata da SNAPEIGHT_OCR_MODELS)
        string folder = Environment.GetEnvironmentVariable("SNAPEIGHT_OCR_MODELS") ?? PaddleModels.Folder(new AppSettings());
        if (!OnnxRuntime.IsPresent || !PaddleModels.IsInstalled(folder, PaddleModels.Latin)) return;

        var result = await OcrHardware.BenchmarkAsync(folder, PaddleModels.Latin, null);
        Assert.True(result.EnhancedMs > 0);
        using var sample = OcrHardware.CreateSample();
        var lines = PaddleOcr.Recognize(PixelImage.From(sample), folder, PaddleModels.Latin);
        // Due colonne sulla stessa riga, con la tabulazione in mezzo
        Assert.Contains(lines, line => OcrLayout.Text([line]).Contains('\t') && OcrLayout.Text([line]).Contains("Totale"));
        PaddleOcr.Unload();
    }

    /// <summary>Scaricamento e prova veri, solo a richiesta: <c>SNAPEIGHT_OCR_INSTALL</c> è la cartella dei modelli.</summary>
    [Fact]
    public async Task Models_install_and_read_when_asked()
    {
        if (Environment.GetEnvironmentVariable("SNAPEIGHT_OCR_INSTALL") is not { Length: > 0 } folder) return;
        var model = PaddleModels.ForLanguage("it-IT");
        await PaddleModels.InstallAsync(folder, model, null, CancellationToken.None);
        Assert.True(PaddleModels.IsInstalled(folder, model));
        var result = await OcrHardware.BenchmarkAsync(folder, model, "it-IT");
        SnapEight.App.Log.Info($"Prova OCR: PP-OCRv5 {result.EnhancedMs} ms, Tesseract {result.SystemMs} ms");
        Assert.True(result.SystemMs > 0);
    }
}
