using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;

namespace NETBrain.Interactive.Tools;

public class ReadFileTool : IToolHandler
{
    public string Name => "read_file";
    public string Description => "Reads contents of a file";
    private readonly string _baseDir;

    public ReadFileTool(string baseDir = null!) => _baseDir = baseDir ?? Directory.GetCurrentDirectory();

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString();
        if (string.IsNullOrEmpty(path))
            return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: path" });

        if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
            return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

        var full = PathValidator.ResolveSafe(path, _baseDir);
        if (!File.Exists(full))
            return Task.FromResult(new ToolResult { Success = false, Error = "File not found" });

        try
        {
            var content = File.ReadAllText(full);
            return Task.FromResult(new ToolResult { Success = true, Content = content });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}

public class WriteFileTool : IToolHandler
{
    public string Name => "write_file";
    public string Description => "Writes content to a file";
    private readonly string _baseDir;

    public WriteFileTool(string baseDir) => _baseDir = baseDir;

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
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
        try
        {
            var dir = Path.GetDirectoryName(full);
            if (dir != null) Directory.CreateDirectory(dir);
            File.WriteAllText(full, content);
            return Task.FromResult(new ToolResult { Success = true, Content = "File written: " + full });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}

public class ListDirectoryTool : IToolHandler
{
    public string Name => "list_directory";
    public string Description => "Lists files and directories";
    private readonly string _baseDir;

    public ListDirectoryTool(string baseDir = null!) => _baseDir = baseDir ?? Directory.GetCurrentDirectory();

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString() ?? ".";

        if (!PathValidator.IsPathSafe(path, _baseDir, out var err))
            return Task.FromResult(new ToolResult { Success = false, Error = $"Security: {err}" });

        var full = PathValidator.ResolveSafe(path, _baseDir);
        try
        {
            if (!Directory.Exists(full))
                return Task.FromResult(new ToolResult { Success = false, Error = "Directory not found" });

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Directory: " + full);
            sb.AppendLine();

            foreach (var dir in Directory.GetDirectories(full).Take(15))
                sb.AppendLine("[DIR]  " + Path.GetFileName(dir) + "/");

            foreach (var file in Directory.GetFiles(full).Take(20))
                sb.AppendLine("[FILE] " + Path.GetFileName(file));

            return Task.FromResult(new ToolResult { Success = true, Content = sb.ToString() });
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult { Success = false, Error = ex.Message });
        }
    }
}
