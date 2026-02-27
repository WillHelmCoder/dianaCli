using System.Text.Json.Serialization;

namespace NETBrain.CLI.DianaDeploy.Models;

/// <summary>
/// Global configuration for Diana Deploy
/// </summary>
public class DeployConfig
{
    [JsonPropertyName("basePath")]
    public string BasePath { get; set; } = "/var/www/Diana";

    [JsonPropertyName("domain")]
    public string Domain { get; set; } = "localhost";

    [JsonPropertyName("nginxConfigPath")]
    public string NginxConfigPath { get; set; } = "/etc/nginx/sites-enabled";

    [JsonPropertyName("nginxReloadCommand")]
    public string NginxReloadCommand { get; set; } = "sudo systemctl reload nginx";

    [JsonPropertyName("apiPort")]
    public int ApiPort { get; set; } = 5000;

    [JsonPropertyName("apiHost")]
    public string ApiHost { get; set; } = "localhost";

    [JsonPropertyName("defaultTemplate")]
    public string DefaultTemplate { get; set; } = "static";

    [JsonPropertyName("buildTimeoutMinutes")]
    public int BuildTimeoutMinutes { get; set; } = 10;

    [JsonPropertyName("environments")]
    public List<string> Environments { get; set; } = ["preview", "stage", "production"];

    [JsonPropertyName("templates")]
    public Dictionary<string, ProjectTemplate> Templates { get; set; } = new()
    {
        ["static"] = new ProjectTemplate
        {
            Name = "static",
            Description = "Static HTML site",
            BuildCommand = null,
            OutputDir = "."
        },
        ["react"] = new ProjectTemplate
        {
            Name = "react",
            Description = "React application",
            BuildCommand = "npm run build",
            OutputDir = "dist"
        },
        ["vue"] = new ProjectTemplate
        {
            Name = "vue",
            Description = "Vue.js application",
            BuildCommand = "npm run build",
            OutputDir = "dist"
        },
        ["nextjs"] = new ProjectTemplate
        {
            Name = "nextjs",
            Description = "Next.js application",
            BuildCommand = "npm run build",
            OutputDir = "out"
        },
        ["dotnet"] = new ProjectTemplate
        {
            Name = "dotnet",
            Description = "ASP.NET Core application",
            BuildCommand = "dotnet publish -c Release -o ./publish",
            OutputDir = "publish"
        }
    };
}

public class ProjectTemplate
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("buildCommand")]
    public string? BuildCommand { get; set; }

    [JsonPropertyName("outputDir")]
    public string OutputDir { get; set; } = "dist";
}
