using NETBrain.Core.Protocol;
using NETBrain.VectorDB;

namespace NETBrain.Tools.Indexing;

/// <summary>
/// Tool for the LLM to check index status before searching.
/// Read-only, safe for parallel execution.
/// </summary>
public class GetIndexStatsTool : IToolHandler
{
    private readonly SQLiteVectorStore _vectorStore;

    public string Name => "get_index_stats";
    public string Description => "Returns statistics about the project search index: chunk count, file count, last update time, embedding type. Use this to check if the index might be outdated before searching.";

    public GetIndexStatsTool(SQLiteVectorStore vectorStore)
    {
        _vectorStore = vectorStore;
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var stats = _vectorStore.GetStats();

        if (!stats.IsIndexed)
        {
            return Task.FromResult(new ToolResult
            {
                Success = true,
                Content = "Project is NOT indexed. Use reindex_project to create the index."
            });
        }

        var content = $@"Index Statistics:
- Chunks: {stats.ChunkCount}
- Files: {stats.FileCount}
- Last Updated: {stats.LastIndexed:yyyy-MM-dd HH:mm:ss}
- Database Size: {stats.DatabaseSize / 1024}KB
- Embeddings: {stats.EmbeddingType}";

        return Task.FromResult(new ToolResult { Success = true, Content = content });
    }
}
