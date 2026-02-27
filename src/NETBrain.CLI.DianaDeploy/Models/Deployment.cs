using System.Text.Json.Serialization;

namespace NETBrain.CLI.DianaDeploy.Models;

/// <summary>
/// Represents a deployment to a specific environment
/// </summary>
public class Deployment
{
    [JsonPropertyName("environment")]
    public string Environment { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("deployedAt")]
    public DateTime DeployedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("deployedBy")]
    public string DeployedBy { get; set; } = string.Empty;

    [JsonPropertyName("gitCommit")]
    public string? GitCommit { get; set; }

    [JsonPropertyName("gitBranch")]
    public string? GitBranch { get; set; }

    [JsonPropertyName("status")]
    public DeploymentStatus Status { get; set; } = DeploymentStatus.Pending;

    [JsonPropertyName("buildOutput")]
    public string? BuildOutput { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }
}

public enum DeploymentStatus
{
    Pending,
    Building,
    Deploying,
    Success,
    Failed,
    RollingBack
}
