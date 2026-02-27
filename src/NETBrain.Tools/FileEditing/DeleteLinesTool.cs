using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

public class DeleteLinesTool : IToolHandler
{
    public string Name => "delete_lines";
    public string Description => "Delete lines from a file by range or content match";
    private readonly ILogger<DeleteLinesTool> _logger;
    private readonly string _baseDir;

    public DeleteLinesTool(ILogger<DeleteLinesTool> logger, string baseDir = null!)
    {
        _logger = logger;
        _baseDir = baseDir ?? Directory.GetCurrentDirectory();
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var path = parameters.GetValueOrDefault("path")?.ToString();
            if (string.IsNullOrEmpty(path))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });

            if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
                return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

            var full = PathValidator.ResolveSafe(path, _baseDir);
            if (!File.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = $"File not found: {path}" });

            var lines = File.ReadAllLines(full).ToList();
            var originalCount = lines.Count;

            if (parameters.TryGetValue("content_match", out var match) && match != null)
            {
                var pattern = match.ToString()!;
                lines.RemoveAll(l => l.Contains(pattern));
            }
            else if (parameters.TryGetValue("start_line", out var s))
            {
                var start = Convert.ToInt32(s) - 1;
                var end = parameters.TryGetValue("end_line", out var e)
                    ? Convert.ToInt32(e) - 1
                    : start;

                start = Math.Clamp(start, 0, lines.Count - 1);
                end = Math.Clamp(end, start, lines.Count - 1);
                lines.RemoveRange(start, end - start + 1);
            }
            else
            {
                return Task.FromResult(new ToolResult { Success = false, Error = "Specify start_line/end_line or content_match" });
            }

            var deleted = originalCount - lines.Count;
            File.WriteAllLines(full, lines);

            _logger.LogInformation("Deleted {Count} line(s) from {Path}", deleted, path);
            return Task.FromResult(new ToolResult { Success = true, Content = $"Deleted {deleted} line(s) from {path}" });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
