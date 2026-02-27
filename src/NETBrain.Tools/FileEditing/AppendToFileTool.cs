using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

public class AppendToFileTool : IToolHandler
{
    public string Name => "append_to_file";
    public string Description => "Append content to the end of a file";
    private readonly ILogger<AppendToFileTool> _logger;
    private readonly string _baseDir;

    public AppendToFileTool(ILogger<AppendToFileTool> logger, string baseDir = null!)
    {
        _logger = logger;
        _baseDir = baseDir ?? Directory.GetCurrentDirectory();
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var path = parameters.GetValueOrDefault("path")?.ToString();
            var content = parameters.GetValueOrDefault("content")?.ToString();
            if (string.IsNullOrEmpty(path))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });
            if (content == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: content" });

            if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
                return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

            var full = PathValidator.ResolveSafe(path, _baseDir);
            if (!File.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = $"File not found: {path}" });

            File.AppendAllText(full, Environment.NewLine + content);

            _logger.LogInformation("Appended to {Path}", path);
            return Task.FromResult(new ToolResult { Success = true, Content = $"Appended content to {path}" });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
