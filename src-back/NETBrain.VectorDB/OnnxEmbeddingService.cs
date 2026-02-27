using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NETBrain.Core.Embeddings;

namespace NETBrain.VectorDB;

/// <summary>
/// ONNX-based embedding service using all-MiniLM-L6-v2.
/// 384-dimensional embeddings with real semantic understanding.
/// Uses a built-in BERT WordPiece tokenizer (no Microsoft.ML.Tokenizers dependency).
/// </summary>
public class OnnxEmbeddingService : IEmbeddingService, IDisposable
{
    private readonly InferenceSession _session;
    private readonly BertWordPieceTokenizer _tokenizer;
    private readonly int _maxTokens = 512;
    private bool _disposed;

    public int EmbeddingSize => 384;

    public OnnxEmbeddingService(string modelPath, string vocabPath)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"ONNX model not found: {modelPath}", modelPath);
        if (!File.Exists(vocabPath))
            throw new FileNotFoundException($"Vocab file not found: {vocabPath}", vocabPath);

        var sessionOptions = new SessionOptions
        {
            InterOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            EnableMemoryPattern = true
        };

        _session = new InferenceSession(modelPath, sessionOptions);
        _tokenizer = new BertWordPieceTokenizer(vocabPath);
    }

    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new float[EmbeddingSize];

        // Truncate very long text
        if (text.Length > 10000)
            text = text[..10000];

        return await Task.Run(() => GenerateEmbeddingInternal(text), ct);
    }

    public async Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, CancellationToken ct = default)
    {
        var textList = texts.ToList();
        var results = new List<float[]>();

        // Process in batches of 8
        const int batchSize = 8;
        for (int i = 0; i < textList.Count; i += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batch = textList.Skip(i).Take(batchSize);
            var batchTasks = batch.Select(t => GenerateEmbeddingAsync(t, ct));
            var batchResults = await Task.WhenAll(batchTasks);
            results.AddRange(batchResults);
        }

        return results;
    }

    public float CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;

        // Vectors are L2 normalized, so cosine similarity = dot product
        float dot = 0;
        for (int i = 0; i < a.Length; i++)
            dot += a[i] * b[i];

        return Math.Clamp(dot, -1f, 1f);
    }

    private float[] GenerateEmbeddingInternal(string text)
    {
        // Tokenize using our built-in BERT tokenizer
        var inputIds = _tokenizer.Encode(text, _maxTokens);
        var inputLength = inputIds.Length;

        // Create attention mask (all 1s for valid tokens)
        var attentionMask = Enumerable.Repeat(1L, inputLength).ToArray();

        // Create token type IDs (all 0s for single sentence)
        var tokenTypeIds = Enumerable.Repeat(0L, inputLength).ToArray();

        // Convert to long for ONNX
        var inputIdsLong = inputIds.Select(id => (long)id).ToArray();

        // Create tensors
        var inputIdsTensor = new DenseTensor<long>(inputIdsLong, new[] { 1, inputLength });
        var attentionMaskTensor = new DenseTensor<long>(attentionMask, new[] { 1, inputLength });
        var tokenTypeIdsTensor = new DenseTensor<long>(tokenTypeIds, new[] { 1, inputLength });

        // Run inference
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
            NamedOnnxValue.CreateFromTensor("attention_mask", attentionMaskTensor),
            NamedOnnxValue.CreateFromTensor("token_type_ids", tokenTypeIdsTensor)
        };

        using var results = _session.Run(inputs);

        // Extract embeddings (last hidden state → mean pooling)
        var output = results.First().AsTensor<float>();
        var embeddings = MeanPooling(output, attentionMask);

        // L2 normalize
        return L2Normalize(embeddings);
    }

    private float[] MeanPooling(Tensor<float> tokenEmbeddings, long[] attentionMask)
    {
        var seqLength = tokenEmbeddings.Dimensions[1];
        var hiddenSize = tokenEmbeddings.Dimensions[2];

        var pooled = new float[hiddenSize];
        var maskSum = attentionMask.Sum();
        if (maskSum == 0) maskSum = 1;

        for (int h = 0; h < hiddenSize; h++)
        {
            float sum = 0;
            for (int s = 0; s < seqLength; s++)
            {
                if (s < attentionMask.Length && attentionMask[s] > 0)
                    sum += tokenEmbeddings[0, s, h];
            }
            pooled[h] = sum / maskSum;
        }

        return pooled;
    }

    private static float[] L2Normalize(float[] vector)
    {
        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm < 1e-12f) norm = 1;
        return vector.Select(x => x / norm).ToArray();
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _session?.Dispose();
            _disposed = true;
        }
    }
}

/// <summary>
/// Built-in BERT WordPiece tokenizer that reads vocab.txt directly.
/// No dependency on Microsoft.ML.Tokenizers.
/// </summary>
internal class BertWordPieceTokenizer
{
    private readonly Dictionary<string, int> _vocab;
    private const int ClsTokenId = 101;  // [CLS]
    private const int SepTokenId = 102;  // [SEP]
    private const int UnkTokenId = 100;  // [UNK]

    public BertWordPieceTokenizer(string vocabPath)
    {
        _vocab = new Dictionary<string, int>();
        var lines = File.ReadAllLines(vocabPath);
        for (int i = 0; i < lines.Length; i++)
            _vocab[lines[i]] = i;
    }

    public int[] Encode(string text, int maxTokens = 512)
    {
        text = text.ToLowerInvariant();
        var tokens = new List<int> { ClsTokenId };

        var words = BasicTokenize(text);

        foreach (var word in words)
        {
            var subTokens = WordPieceTokenize(word);
            tokens.AddRange(subTokens);
            if (tokens.Count >= maxTokens - 1) break;
        }

        tokens.Add(SepTokenId);

        if (tokens.Count > maxTokens)
            tokens = tokens.Take(maxTokens).ToList();

        return tokens.ToArray();
    }

    private static List<string> BasicTokenize(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
            }
            else if (char.IsPunctuation(c) || char.IsSymbol(c))
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                result.Add(c.ToString());
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private List<int> WordPieceTokenize(string word)
    {
        var tokens = new List<int>();
        int start = 0;

        while (start < word.Length)
        {
            int end = word.Length;
            bool found = false;

            while (start < end)
            {
                var substr = word[start..end];
                if (start > 0) substr = "##" + substr;

                if (_vocab.TryGetValue(substr, out int id))
                {
                    tokens.Add(id);
                    found = true;
                    start = end;
                    break;
                }
                end--;
            }

            if (!found)
            {
                tokens.Add(UnkTokenId);
                break;
            }
        }

        return tokens;
    }
}
