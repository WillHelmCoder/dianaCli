using NETBrain.Core.Protocol;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.Search;

public class SemanticSearchTool : IToolHandler
{
    public string Name => "search_code";
    public string Description => "Searches code semantically using natural language (e.g., 'find authentication logic')";
    
    private readonly IVectorStore _vectorStore;
    private readonly ILogger<SemanticSearchTool> _logger;

    public SemanticSearchTool(IVectorStore vectorStore, ILogger<SemanticSearchTool> logger)
    {
        _vectorStore = vectorStore;
        _logger = logger;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var query = parameters.GetValueOrDefault("query")?.ToString();
        if (string.IsNullOrEmpty(query))
            return new ToolResult { Success = false, Error = "Missing required parameter: query" };
        var topK = parameters.GetValueOrDefault("topK") as int? ?? 5;
        
        _logger.LogInformation("Searching: {Query}", query);
        
        var results = await _vectorStore.SearchAsync(query, topK);
        
        if (results.Count == 0)
            return new ToolResult { Success = true, Content = "No results found." };
        
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Found {results.Count} results for: '{query}'");
        sb.AppendLine();
        
        foreach (var result in results)
        {
            sb.AppendLine($"[{result.Score:P0}] {result.FilePath} (lines {result.LineStart}-{result.LineEnd})");
            sb.AppendLine("```csharp");
            var preview = result.Content.Length > 400 ? result.Content[..400] + "..." : result.Content;
            sb.AppendLine(preview);
            sb.AppendLine("```");
            sb.AppendLine();
        }
        
        return new ToolResult { Success = true, Content = sb.ToString() };
    }
}
