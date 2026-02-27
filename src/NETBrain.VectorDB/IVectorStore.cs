namespace NETBrain.VectorDB;

public interface IVectorStore
{
    Task InitializeAsync();
    Task IndexProjectAsync(string projectPath, IProgress<string>? progress = null);
    Task<List<CodeSearchResult>> SearchAsync(string query, int topK = 5);
    Task<List<CodeSearchResult>> SearchSimilarAsync(string filePath, int topK = 5);
}

public class CodeSearchResult
{
    public string FilePath { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public float Score { get; set; }
    public int LineStart { get; set; }
    public int LineEnd { get; set; }
}
