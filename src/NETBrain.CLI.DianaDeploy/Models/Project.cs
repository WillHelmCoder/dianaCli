using System.Text.Json.Serialization;

namespace NETBrain.CLI.DianaDeploy.Models;

/// <summary>
/// Represents a Diana project with its deployment environments
/// </summary>
public class Project
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("domain")]
    public string Domain { get; set; } = string.Empty;

    [JsonPropertyName("sourcePath")]
    public string SourcePath { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("environments")]
    public Dictionary<string, Deployment> Environments { get; set; } = new();

    [JsonPropertyName("isActive")]
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Gets the preview deployment info
    /// </summary>
    public Deployment? Preview => Environments.GetValueOrDefault("preview");

    /// <summary>
    /// Gets the stage deployment info
    /// </summary>
    public Deployment? Stage => Environments.GetValueOrDefault("stage");

    /// <summary>
    /// Gets the production deployment info
    /// </summary>
    public Deployment? Production => Environments.GetValueOrDefault("production");

    /// <summary>
    /// Gets the full domain for an environment
    /// </summary>
    public string GetDomainForEnvironment(string environment)
    {
        var prefix = environment.ToLower() switch
        {
            "preview" => $"preview-{Id}",
            "stage" => $"stage-{Id}",
            "production" => Id,
            _ => $"{environment}-{Id}"
        };
        
        return string.IsNullOrEmpty(Domain) ? prefix : $"{prefix}.{Domain}";
    }
}
