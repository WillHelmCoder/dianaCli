using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// Service for managing deployments
/// </summary>
public interface IDeployService
{
    /// <summary>
    /// Deploys a project to preview environment
    /// </summary>
    Task<Deployment> DeployPreviewAsync(string projectId, string? gitCommit = null, string? gitBranch = null);

    /// <summary>
    /// Promotes preview to stage
    /// </summary>
    Task<Deployment> PromoteToStageAsync(string projectId);

    /// <summary>
    /// Promotes stage to production
    /// </summary>
    Task<Deployment> PromoteToProductionAsync(string projectId);

    /// <summary>
    /// Direct deploy to any environment (for initial setup)
    /// </summary>
    Task<Deployment> DeployAsync(string projectId, string environment, string sourcePath);

    /// <summary>
    /// Rollbacks a deployment
    /// </summary>
    Task<bool> RollbackAsync(string projectId, string environment);

    /// <summary>
    /// Gets deployment logs
    /// </summary>
    Task<string> GetLogsAsync(string projectId, string environment, int lines = 100);

    /// <summary>
    /// Gets deployment status
    /// </summary>
    Task<DeploymentStatus> GetStatusAsync(string projectId, string environment);
}
