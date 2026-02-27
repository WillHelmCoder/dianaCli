using NETBrain.Core.Embeddings;

namespace NETBrain.VectorDB;

/// <summary>
/// Fallback embedding service using bag-of-words hash.
/// NOT real semantic search - use OnnxEmbeddingService for that.
/// </summary>
public class SimpleEmbeddingService : IEmbeddingService
{
    public int EmbeddingSize => 128;

    public Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default)
    {
        return Task.FromResult(GenerateEmbedding(text));
    }

    public async Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, CancellationToken ct = default)
    {
        var results = new List<float[]>();
        foreach (var text in texts)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(await GenerateEmbeddingAsync(text, ct));
        }
        return results;
    }

    public float CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;

        float dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        return dot / (MathF.Sqrt(normA) * MathF.Sqrt(normB) + 1e-10f);
    }

    public float[] GenerateEmbedding(string text)
    {
        text = text.ToLower();
        var words = text.Split(new[] { ' ', '\t', '\n', '\r', '(', ')', '{', '}', ';', '.', ',', '<', '>' },
            StringSplitOptions.RemoveEmptyEntries);

        var vector = new float[EmbeddingSize];

        foreach (var word in words)
        {
            var hash = GetStableHash(word) % EmbeddingSize;
            vector[hash] += 1;
        }

        // Normalize
        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (norm > 0)
            for (int i = 0; i < vector.Length; i++)
                vector[i] /= norm;

        return vector;
    }

    private int GetStableHash(string s)
    {
        int hash = 0;
        foreach (char c in s) hash = (hash * 31 + c) & 0x7FFFFFFF;
        return hash;
    }
}
