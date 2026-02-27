using NETBrain.Core.Protocol;
using NETBrain.VectorDB;

namespace NETBrain.Tools.Indexing;

/// <summary>
/// Tool for the LLM to re-index the project after making changes.
/// Supports incremental (default) and full reindex.
/// </summary>
public class ReindexProjectTool : IToolHandler
{
    private readonly SQLiteVectorStore _vectorStore;
    private readonly string _projectPath;

    public string Name => "reindex_project";
    public string Description => "Re-indexes the project for semantic search. Use after creating/editing multiple files, or when search results seem outdated. Set force=true for full reindex, false (default) for incremental.";

    public ReindexProjectTool(SQLiteVectorStore vectorStore, string projectPath)
    {
        _vectorStore = vectorStore;
        _projectPath = projectPath;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var force = parameters.TryGetValue("force", out var f) &&
            (f is bool fb ? fb : f?.ToString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true);

        try
        {
            if (force)
            {
                await _vectorStore.IndexProjectAsync(_projectPath, new Progress<string>(_ => { }));
                var stats = _vectorStore.GetStats();
                return new ToolResult
                {
                    Success = true,
                    Content = $"Full reindex complete. {stats.ChunkCount} chunks from {stats.FileCount} files. Embeddings: {stats.EmbeddingType}"
                };
            }
            else
            {
                var result = await _vectorStore.IndexProjectIncrementalAsync(_projectPath);
                var stats = _vectorStore.GetStats();
                var changedFiles = result.NewFiles + result.ModifiedFiles;
                return new ToolResult
                {
                    Success = true,
                    Content = changedFiles > 0
                        ? $"Incremental reindex: {changedFiles} files changed ({result.NewFiles} new, {result.ModifiedFiles} modified, {result.UnchangedFiles} unchanged). Total: {stats.ChunkCount} chunks from {stats.FileCount} files."
                        : "Index is up-to-date, no changes detected."
                };
            }
        }
        catch (Exception ex)
        {
            return new ToolResult { Success = false, Error = $"Reindex failed: {ex.Message}" };
        }
    }
}
