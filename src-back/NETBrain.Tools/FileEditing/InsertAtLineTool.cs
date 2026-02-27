using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

public class InsertAtLineTool : IToolHandler
{
    public string Name => "insert_at_line";
    public string Description => "Insert content at a specific line number in a file";
    private readonly ILogger<InsertAtLineTool> _logger;
    private readonly string _baseDir;

    public InsertAtLineTool(ILogger<InsertAtLineTool> logger, string baseDir = null!)
    {
        _logger = logger;
        _baseDir = baseDir ?? Directory.GetCurrentDirectory();
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var path = parameters.GetValueOrDefault("path")?.ToString();
            var newContent = parameters.GetValueOrDefault("content")?.ToString();
            if (string.IsNullOrEmpty(path))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });
            if (newContent == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: content" });
            if (!parameters.TryGetValue("line_number", out var lineObj))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: line_number" });
            var lineNum = Convert.ToInt32(lineObj);

            if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
                return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

            var full = PathValidator.ResolveSafe(path, _baseDir);
            if (!File.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = $"File not found: {path}" });

            var lines = File.ReadAllLines(full).ToList();
            var insertAt = Math.Clamp(lineNum - 1, 0, lines.Count);
            lines.Insert(insertAt, newContent);
            File.WriteAllLines(full, lines);

            _logger.LogInformation("Inserted at line {Line} in {Path}", lineNum, path);
            return Task.FromResult(new ToolResult { Success = true, Content = $"Inserted at line {lineNum} in {path}" });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
