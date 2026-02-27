using System.Diagnostics;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.DotNet;

public class BuildTool : IToolHandler
{
    public string Name => "dotnet_build";
    public string Description => "Builds a .NET project";
    private readonly ILogger<BuildTool> _logger;

    public BuildTool(ILogger<BuildTool> logger) => _logger = logger;

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString();
        if (string.IsNullOrEmpty(path))
            return new ToolResult { Success = false, Error = "Missing required parameter: path" };
        var config = parameters.GetValueOrDefault("configuration")?.ToString() ?? "Debug";

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"build \"" + path + "\" --configuration " + config,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(psi);
        if (process == null) return new ToolResult { Success = false, Error = "Failed to start dotnet" };

        var output = await process.StandardOutput.ReadToEndAsync(ct);
        var errors = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return new ToolResult 
        { 
            Success = process.ExitCode == 0, 
            Content = output,
            Error = string.IsNullOrEmpty(errors) ? null : errors
        };
    }
}
