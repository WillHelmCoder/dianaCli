namespace NETBrain.Core.Protocol;

public class ToolResult
{
    public bool Success { get; set; }
    public string Content { get; set; } = string.Empty;
    public string? Error { get; set; }
}

public interface IToolHandler
{
    string Name { get; }
    string Description { get; }
    NBPSchema InputSchema => new();
    Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default);
}

public class NBPResourceContent
{
    public string Uri { get; set; } = string.Empty;
    public string MimeType { get; set; } = "text/plain";
    public string Text { get; set; } = string.Empty;
}
