using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// Service for managing Diana projects
/// </summary>
public interface IProjectService
{
    /// <summary>
    /// Creates a new project
    /// </summary>
    Task<Project> CreateProjectAsync(string name, string? template = null, string? sourcePath = null);

    /// <summary>
    /// Gets a project by ID
    /// </summary>
    Task<Project?> GetProjectAsync(string id);

    /// <summary>
    /// Gets a project by name
    /// </summary>
    Task<Project?> GetProjectByNameAsync(string name);

    /// <summary>
    /// Lists all projects
    /// </summary>
    Task<IEnumerable<Project>> ListProjectsAsync(bool includeInactive = false);

    /// <summary>
    /// Updates a project
    /// </summary>
    Task<Project> UpdateProjectAsync(Project project);

    /// <summary>
    /// Deletes a project (soft delete)
    /// </summary>
    Task<bool> DeleteProjectAsync(string id);

    /// <summary>
    /// Gets project deployment path for an environment
    /// </summary>
    string GetDeploymentPath(string projectName, string environment);
}
