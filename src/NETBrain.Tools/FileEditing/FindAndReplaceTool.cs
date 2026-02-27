using System.Text.RegularExpressions;
using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

public class FindAndReplaceTool : IToolHandler
{
    public string Name => "find_and_replace";
    public string Description => "Find and replace text in a file, supports regex";
    private readonly ILogger<FindAndReplaceTool> _logger;
    private readonly string _baseDir;

    public FindAndReplaceTool(ILogger<FindAndReplaceTool> logger, string baseDir = null!)
    {
        _logger = logger;
        _baseDir = baseDir ?? Directory.GetCurrentDirectory();
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var path = parameters.GetValueOrDefault("path")?.ToString();
            var search = parameters.GetValueOrDefault("search")?.ToString();
            var replace = parameters.GetValueOrDefault("replace")?.ToString();
            if (string.IsNullOrEmpty(path))
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });
            if (search == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: search" });
            if (replace == null)
                return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: replace" });
            var useRegex = parameters.TryGetValue("regex", out var r) && Convert.ToBoolean(r);

            if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
                return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

            var full = PathValidator.ResolveSafe(path, _baseDir);
            if (!File.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = $"File not found: {path}" });

            var content = File.ReadAllText(full);
            string newContent;
            int count;

            if (useRegex)
            {
                var matches = Regex.Matches(content, search);
                count = matches.Count;
                newContent = Regex.Replace(content, search, replace);
            }
            else
            {
                count = 0;
                var idx = 0;
                while ((idx = content.IndexOf(search, idx, StringComparison.Ordinal)) != -1)
                {
                    count++;
                    idx += search.Length;
                }
                newContent = content.Replace(search, replace);
            }

            if (count == 0)
                return Task.FromResult(new ToolResult { Success = false, Error = "No matches found" });

            File.WriteAllText(full, newContent);

            _logger.LogInformation("Replaced {Count} match(es) in {Path}", count, path);
            return Task.FromResult(new ToolResult { Success = true, Content = $"Replaced {count} match(es) in {path}" });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
