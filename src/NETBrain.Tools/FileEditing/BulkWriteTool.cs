using System.Text;
using System.Text.Json;
using NETBrain.Core.Protocol;
using NETBrain.Tools.Security;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.FileEditing;

/// <summary>
/// SuperTool: writes multiple files in a single tool call.
/// Eliminates N-1 LLM turns when creating multiple files.
/// Accepts a JSON array of {path, content} objects.
/// </summary>
public class BulkWriteTool : IToolHandler
{
    public string Name => "bulk_write";
    public string Description => "Write multiple files at once. Saves turns vs calling write_file N times.";
    private readonly string _baseDir;
    private readonly ILogger<BulkWriteTool> _logger;

    public BulkWriteTool(ILogger<BulkWriteTool> logger, string baseDir)
    {
        _logger = logger;
        _baseDir = baseDir;
    }

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var filesParam = parameters.GetValueOrDefault("files");
        if (filesParam == null)
            return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: files" });

        List<FileEntry> entries;
        try
        {
            entries = ParseFiles(filesParam);
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolResult
            {
                Success = false,
                Error = $"Invalid 'files' parameter: {ex.Message}. Expected JSON array: [{{\"path\":\"...\",\"content\":\"...\"}}]"
            });
        }

        if (entries.Count == 0)
            return Task.FromResult(new ToolResult { Success = false, Error = "No files specified" });

        var report = new StringBuilder();
        var written = 0;
        var errors = 0;

        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.Path))
            {
                report.AppendLine($"SKIP: empty path");
                errors++;
                continue;
            }

            if (!PathValidator.IsPathSafe(entry.Path, _baseDir, out var err))
            {
                report.AppendLine($"SKIP {entry.Path}: {err}");
                errors++;
                continue;
            }

            var fullPath = PathValidator.ResolveSafe(entry.Path, _baseDir);
            if (fullPath == null)
            {
                report.AppendLine($"SKIP {entry.Path}: invalid path");
                errors++;
                continue;
            }

            try
            {
                var dir = Path.GetDirectoryName(fullPath);
                if (dir != null) Directory.CreateDirectory(dir);
                File.WriteAllText(fullPath, entry.Content ?? "");
                report.AppendLine($"OK {entry.Path}");
                written++;
            }
            catch (Exception ex)
            {
                report.AppendLine($"FAIL {entry.Path}: {ex.Message}");
                errors++;
            }
        }

        report.Insert(0, $"Written {written}/{entries.Count} files{(errors > 0 ? $" ({errors} errors)" : "")}\n");

        return Task.FromResult(new ToolResult
        {
            Success = errors == 0,
            Content = report.ToString().Trim(),
            Error = errors > 0 ? $"{errors} file(s) failed" : null
        });
    }

    private static List<FileEntry> ParseFiles(object filesParam)
    {
        // Handle JsonElement (from LLM API response deserialization)
        if (filesParam is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Array)
                return ParseJsonArray(je);
            if (je.ValueKind == JsonValueKind.String)
                return ParseJsonString(je.GetString()!);
        }

        // Handle raw string containing JSON
        if (filesParam is string jsonStr)
            return ParseJsonString(jsonStr);

        throw new ArgumentException($"Unexpected type: {filesParam.GetType().Name}");
    }

    private static List<FileEntry> ParseJsonArray(JsonElement array)
    {
        var entries = new List<FileEntry>();
        foreach (var item in array.EnumerateArray())
        {
            entries.Add(new FileEntry
            {
                Path = item.TryGetProperty("path", out var p) ? p.GetString() : null,
                Content = item.TryGetProperty("content", out var c) ? c.GetString() : null
            });
        }
        return entries;
    }

    private static List<FileEntry> ParseJsonString(string json)
    {
        var array = JsonSerializer.Deserialize<JsonElement>(json);
        if (array.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("Expected a JSON array");
        return ParseJsonArray(array);
    }

    private class FileEntry
    {
        public string? Path { get; set; }
        public string? Content { get; set; }
    }
}
