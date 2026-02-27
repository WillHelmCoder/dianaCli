using NETBrain.Core.Protocol;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.Search;

public class SearchKnowledgeTool : IToolHandler
{
    public string Name => "search_knowledge";
    public string Description => "Search the knowledge base for best practices, patterns, and common errors";

    private readonly SQLiteVectorStore _vectorStore;
    private readonly ILogger<SearchKnowledgeTool> _logger;

    public SearchKnowledgeTool(SQLiteVectorStore vectorStore, ILogger<SearchKnowledgeTool> logger)
    {
        _vectorStore = vectorStore;
        _logger = logger;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var query = parameters.GetValueOrDefault("query")?.ToString();
        if (string.IsNullOrEmpty(query))
            return new ToolResult { Success = false, Error = "Missing required parameter: query" };
        var topK = parameters.GetValueOrDefault("topK") as int? ?? 3;

        _logger.LogInformation("Knowledge search: {Query}", query);

        var results = await _vectorStore.SearchKnowledgeAsync(query, topK);

        if (results.Count == 0)
            return new ToolResult { Success = true, Content = "No knowledge base results found. The knowledge base may be empty." };

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Found {results.Count} knowledge base results for: '{query}'");
        sb.AppendLine();

        foreach (var result in results)
        {
            var topic = result.FilePath.Replace("kb:", "");
            sb.AppendLine($"[{result.Score:P0}] Topic: {topic}");
            sb.AppendLine("```");
            var preview = result.Content.Length > 600 ? result.Content[..600] + "..." : result.Content;
            sb.AppendLine(preview);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        return new ToolResult { Success = true, Content = sb.ToString() };
    }
}
