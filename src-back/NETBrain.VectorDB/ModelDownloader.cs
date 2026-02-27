namespace NETBrain.VectorDB;

/// <summary>
/// Downloads all-MiniLM-L6-v2 ONNX model and vocab from HuggingFace.
/// Model stored in ~/.netbrain/models/
/// </summary>
public class ModelDownloader
{
    private readonly HttpClient _httpClient;
    private readonly string _modelDir;

    private const string ModelUrl = "https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2/resolve/main/onnx/model.onnx";
    private const string VocabUrl = "https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2/resolve/main/vocab.txt";
    private const string ModelFileName = "all-MiniLM-L6-v2.onnx";
    private const string VocabFileName = "vocab.txt";
    private const long MinModelSize = 10_000_000; // ~23MB expected

    public ModelDownloader(string? modelDir = null)
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".netbrain", "models");
    }

    public string ModelPath => Path.Combine(_modelDir, ModelFileName);
    public string VocabPath => Path.Combine(_modelDir, VocabFileName);

    public bool IsModelAvailable()
    {
        return File.Exists(ModelPath) && new FileInfo(ModelPath).Length > MinModelSize
            && File.Exists(VocabPath) && new FileInfo(VocabPath).Length > 0;
    }

    public async Task<(string modelPath, string vocabPath)> EnsureModelExistsAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_modelDir);

        if (!IsModelAvailable())
        {
            // Download vocab.txt
            if (!File.Exists(VocabPath) || new FileInfo(VocabPath).Length == 0)
            {
                progress?.Report("Downloading vocab.txt...");
                await DownloadFileAsync(VocabUrl, VocabPath, progress, ct);
            }

            // Download model.onnx
            if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length < MinModelSize)
            {
                progress?.Report("Downloading all-MiniLM-L6-v2 ONNX model (~23MB)...");
                await DownloadFileAsync(ModelUrl, ModelPath, progress, ct);
            }
        }

        progress?.Report("Model ready.");
        return (ModelPath, VocabPath);
    }

    private async Task DownloadFileAsync(string url, string destPath, IProgress<string>? progress, CancellationToken ct)
    {
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;

        await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write);

        var buffer = new byte[8192];
        long totalRead = 0;
        int read;

        while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;

            if (totalBytes > 0)
            {
                var pct = (int)(100.0 * totalRead / totalBytes);
                progress?.Report($"Downloading {Path.GetFileName(destPath)}: {pct}% ({totalRead / 1024}KB / {totalBytes / 1024}KB)");
            }
        }

        progress?.Report($"Downloaded {Path.GetFileName(destPath)}: {totalRead / 1024}KB");
    }
}
