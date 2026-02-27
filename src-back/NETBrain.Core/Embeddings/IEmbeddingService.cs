namespace NETBrain.Core.Embeddings;

/// <summary>
/// Service for generating text embeddings.
/// Implementations: SimpleEmbeddingService (fallback), OnnxEmbeddingService (real semantic)
/// </summary>
public interface IEmbeddingService
{
    /// <summary>
    /// Embedding dimension size (128 for Simple, 384 for all-MiniLM-L6-v2)
    /// </summary>
    int EmbeddingSize { get; }

    /// <summary>
    /// Generate embedding for a single text
    /// </summary>
    Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default);

    /// <summary>
    /// Generate embeddings for multiple texts (batch)
    /// </summary>
    Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, CancellationToken ct = default);

    /// <summary>
    /// Calculate cosine similarity between two embeddings
    /// </summary>
    float CosineSimilarity(float[] a, float[] b);
}
