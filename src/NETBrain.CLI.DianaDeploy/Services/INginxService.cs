using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// Service for managing nginx configuration
/// </summary>
public interface INginxService
{
    /// <summary>
    /// Creates or updates nginx config for a project
    /// </summary>
    Task<bool> ConfigureProjectAsync(Project project, string environment);

    /// <summary>
    /// Removes nginx config for a project
    /// </summary>
    Task<bool> RemoveProjectAsync(string projectId);

    /// <summary>
    /// Reloads nginx configuration
    /// </summary>
    Task<bool> ReloadNginxAsync();

    /// <summary>
    /// Tests nginx configuration
    /// </summary>
    Task<(bool Success, string Output)> TestConfigAsync();

    /// <summary>
    /// Gets the nginx config content for a project
    /// </summary>
    string GenerateConfig(Project project, string environment);
}
