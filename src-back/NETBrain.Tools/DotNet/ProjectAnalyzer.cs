using System.Xml.Linq;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.DotNet;

public class ProjectAnalyzer : IToolHandler
{
    public string Name => "analyze_project";
    public string Description => "Analyzes .NET project structure";
    private readonly ILogger<ProjectAnalyzer> _logger;

    public ProjectAnalyzer(ILogger<ProjectAnalyzer> logger) => _logger = logger;

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString();
        if (string.IsNullOrEmpty(path))
            return new ToolResult { Success = false, Error = "Missing required parameter: path" };
        if (!Directory.Exists(path)) 
            return new ToolResult { Success = false, Error = "Directory not found" };

        var csprojFiles = Directory.GetFiles(path, "*.csproj", SearchOption.AllDirectories);
        var csFiles = Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories);
        
        var result = new
        {
            RootPath = path,
            TotalProjects = csprojFiles.Length,
            TotalCsFiles = csFiles.Length,
            Projects = csprojFiles.Take(3).Select(p => Path.GetFileNameWithoutExtension(p)).ToList()
        };

        return new ToolResult 
        { 
            Success = true, 
            Content = System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) 
        };
    }
}
