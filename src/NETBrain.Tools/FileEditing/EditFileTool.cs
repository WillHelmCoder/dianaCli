using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

public class EditFileTool : IToolHandler
{
    public string Name => "edit_file";
    public string Description => "Edit existing file by replacing specific content";
    private readonly ILogger<EditFileTool> _logger;
    private readonly string _baseDir;

    public EditFileTool(ILogger<EditFileTool> logger, string baseDir = null!)
    {
        _logger = logger;
        _baseDir = baseDir ?? Directory.GetCurrentDirectory();
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var path = parameters.GetValueOrDefault("path")?.ToString();
            var oldContent = parameters.GetValueOrDefault("old_content")?.ToString();
            var newContent = parameters.GetValueOrDefault("new_content")?.ToString();
            if (string.IsNullOrEmpty(path))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });
            if (oldContent == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: old_content" });
            if (newContent == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: new_content" });

            if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
                return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

            var full = PathValidator.ResolveSafe(path, _baseDir);
            if (!File.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = $"File not found: {path}" });

            var content = File.ReadAllText(full);
            if (!content.Contains(oldContent))
                return Task.FromResult(new ToolResult { Success = false, Error = "old_content not found in file" });

            var count = 0;
            var idx = 0;
            while ((idx = content.IndexOf(oldContent, idx, StringComparison.Ordinal)) != -1)
            {
                count++;
                idx += oldContent.Length;
            }

            content = content.Replace(oldContent, newContent);
            File.WriteAllText(full, content);

            _logger.LogInformation("Edited {Path}: {Count} replacement(s)", path, count);
            return Task.FromResult(new ToolResult { Success = true, Content = $"Replaced {count} occurrence(s) in {path}" });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
