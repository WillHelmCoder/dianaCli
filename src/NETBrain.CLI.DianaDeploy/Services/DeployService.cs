using System.Diagnostics;
using System.Text;
using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// Implementation of deployment service
/// </summary>
public class DeployService : IDeployService
{
    private readonly DeployConfig _config;
    private readonly IProjectService _projectService;
    private readonly INginxService _nginxService;

    public DeployService(DeployConfig config, IProjectService projectService, INginxService nginxService)
    {
        _config = config;
        _projectService = projectService;
        _nginxService = nginxService;
    }

    public async Task<Deployment> DeployPreviewAsync(string projectId, string? gitCommit = null, string? gitBranch = null)
    {
        var project = await _projectService.GetProjectAsync(projectId) 
            ?? throw new InvalidOperationException($"Project '{projectId}' not found");

        var deployPath = _projectService.GetDeploymentPath(project.Name, "preview");
        var deployment = new Deployment
        {
            Environment = "preview",
            Version = gitCommit ?? DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"),
            Path = deployPath,
            Url = $"http://{project.GetDomainForEnvironment("preview")}",
            GitCommit = gitCommit,
            GitBranch = gitBranch ?? "main",
            DeployedBy = Environment.UserName,
            Status = DeploymentStatus.Building
        };

        // Update project
        project.Environments["preview"] = deployment;
        await _projectService.UpdateProjectAsync(project);

        try
        {
            // Build if needed
            await BuildProjectAsync(project, deployment, project.SourcePath);

            // Deploy files
            deployment.Status = DeploymentStatus.Deploying;
            await CopyFilesAsync(project.SourcePath, deployPath, project);

            // Configure nginx
            await _nginxService.ConfigureProjectAsync(project, "preview");
            await _nginxService.ReloadNginxAsync();

            deployment.Status = DeploymentStatus.Success;
            deployment.DeployedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            deployment.Status = DeploymentStatus.Failed;
            deployment.ErrorMessage = ex.Message;
        }

        await _projectService.UpdateProjectAsync(project);
        return deployment;
    }

    public async Task<Deployment> PromoteToStageAsync(string projectId)
    {
        var project = await _projectService.GetProjectAsync(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found");

        var preview = project.Preview;
        if (preview?.Status != DeploymentStatus.Success)
        {
            throw new InvalidOperationException("Preview deployment is not ready for promotion");
        }

        var deployPath = _projectService.GetDeploymentPath(project.Name, "stage");
        var deployment = new Deployment
        {
            Environment = "stage",
            Version = preview.Version,
            Path = deployPath,
            Url = $"http://{project.GetDomainForEnvironment("stage")}",
            GitCommit = preview.GitCommit,
            GitBranch = preview.GitBranch,
            DeployedBy = Environment.UserName,
            Status = DeploymentStatus.Deploying
        };

        project.Environments["stage"] = deployment;
        await _projectService.UpdateProjectAsync(project);

        try
        {
            // Copy from preview
            await CopyFilesAsync(preview.Path, deployPath);
            
            // Configure nginx
            await _nginxService.ConfigureProjectAsync(project, "stage");
            await _nginxService.ReloadNginxAsync();

            deployment.Status = DeploymentStatus.Success;
            deployment.DeployedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            deployment.Status = DeploymentStatus.Failed;
            deployment.ErrorMessage = ex.Message;
        }

        await _projectService.UpdateProjectAsync(project);
        return deployment;
    }

    public async Task<Deployment> PromoteToProductionAsync(string projectId)
    {
        var project = await _projectService.GetProjectAsync(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found");

        var stage = project.Stage;
        if (stage?.Status != DeploymentStatus.Success)
        {
            throw new InvalidOperationException("Stage deployment is not ready for promotion");
        }

        var deployPath = _projectService.GetDeploymentPath(project.Name, "production");
        var deployment = new Deployment
        {
            Environment = "production",
            Version = stage.Version,
            Path = deployPath,
            Url = $"http://{project.GetDomainForEnvironment("production")}",
            GitCommit = stage.GitCommit,
            GitBranch = stage.GitBranch,
            DeployedBy = Environment.UserName,
            Status = DeploymentStatus.Deploying
        };

        project.Environments["production"] = deployment;
        await _projectService.UpdateProjectAsync(project);

        try
        {
            // Backup current production
            if (project.Production != null && Directory.Exists(deployPath))
            {
                var backupPath = $"{deployPath}.backup-{DateTime.UtcNow:yyyyMMddHHmmss}";
                Directory.Move(deployPath, backupPath);
            }

            // Copy from stage
            await CopyFilesAsync(stage.Path, deployPath);
            
            // Configure nginx
            await _nginxService.ConfigureProjectAsync(project, "production");
            await _nginxService.ReloadNginxAsync();

            deployment.Status = DeploymentStatus.Success;
            deployment.DeployedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            deployment.Status = DeploymentStatus.Failed;
            deployment.ErrorMessage = ex.Message;
        }

        await _projectService.UpdateProjectAsync(project);
        return deployment;
    }

    public async Task<Deployment> DeployAsync(string projectId, string environment, string sourcePath)
    {
        var project = await _projectService.GetProjectAsync(projectId)
            ?? throw new InvalidOperationException($"Project '{projectId}' not found");

        var deployPath = _projectService.GetDeploymentPath(project.Name, environment);
        var deployment = new Deployment
        {
            Environment = environment,
            Version = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"),
            Path = deployPath,
            Url = $"http://{project.GetDomainForEnvironment(environment)}",
            DeployedBy = Environment.UserName,
            Status = DeploymentStatus.Deploying
        };

        project.Environments[environment] = deployment;
        await _projectService.UpdateProjectAsync(project);

        try
        {
            await CopyFilesAsync(sourcePath, deployPath);
            await _nginxService.ConfigureProjectAsync(project, environment);
            await _nginxService.ReloadNginxAsync();

            deployment.Status = DeploymentStatus.Success;
            deployment.DeployedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            deployment.Status = DeploymentStatus.Failed;
            deployment.ErrorMessage = ex.Message;
        }

        await _projectService.UpdateProjectAsync(project);
        return deployment;
    }

    public async Task<bool> RollbackAsync(string projectId, string environment)
    {
        var project = await _projectService.GetProjectAsync(projectId);
        if (project == null) return false;

        var deployPath = _projectService.GetDeploymentPath(project.Name, environment);
        var backupDirs = Directory.GetDirectories(Path.GetDirectoryName(deployPath)!, $"{project.Name}.backup-*")
            .OrderByDescending(d => d)
            .ToList();

        if (!backupDirs.Any())
        {
            return false;
        }

        var latestBackup = backupDirs.First();
        
        if (Directory.Exists(deployPath))
        {
            Directory.Delete(deployPath, true);
        }
        
        Directory.Move(latestBackup, deployPath);
        
        if (project.Environments.TryGetValue(environment, out var deployment))
        {
            deployment.Status = DeploymentStatus.Success;
            deployment.Version = $"{deployment.Version}-rolledback";
            await _projectService.UpdateProjectAsync(project);
        }

        await _nginxService.ReloadNginxAsync();
        return true;
    }

    public Task<string> GetLogsAsync(string projectId, string environment, int lines = 100)
    {
        var logPath = Path.Combine(_config.BasePath, ".diana", "logs", $"{projectId}-{environment}.log");
        
        if (!File.Exists(logPath))
        {
            return Task.FromResult("No logs available");
        }

        var allLines = File.ReadAllLines(logPath);
        var lastLines = allLines.TakeLast(lines);
        return Task.FromResult(string.Join("\n", lastLines));
    }

    public async Task<DeploymentStatus> GetStatusAsync(string projectId, string environment)
    {
        var project = await _projectService.GetProjectAsync(projectId);
        if (project?.Environments.TryGetValue(environment, out var deployment) == true)
        {
            return deployment.Status;
        }
        return DeploymentStatus.Pending;
    }

    private async Task BuildProjectAsync(Project project, Deployment deployment, string sourcePath)
    {
        // Try to detect template
        var template = DetectTemplate(sourcePath);
        if (template == null || string.IsNullOrEmpty(template.BuildCommand))
        {
            return;
        }

        var sb = new StringBuilder();
        var psi = new ProcessStartInfo
        {
            FileName = "/bin/bash",
            Arguments = $"-c \"{template.BuildCommand}\"",
            WorkingDirectory = sourcePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(psi);
        if (process == null) return;

        process.OutputDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) sb.AppendLine(e.Data); };

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timeout = TimeSpan.FromMinutes(_config.BuildTimeoutMinutes);
        await process.WaitForExitAsync(new CancellationTokenSource(timeout).Token);

        deployment.BuildOutput = sb.ToString();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Build failed with exit code {process.ExitCode}");
        }
    }

    private ProjectTemplate? DetectTemplate(string sourcePath)
    {
        if (File.Exists(Path.Combine(sourcePath, "package.json")))
        {
            var packageJson = File.ReadAllText(Path.Combine(sourcePath, "package.json"));
            
            if (packageJson.Contains("next")) return _config.Templates.GetValueOrDefault("nextjs");
            if (packageJson.Contains("react")) return _config.Templates.GetValueOrDefault("react");
            if (packageJson.Contains("vue")) return _config.Templates.GetValueOrDefault("vue");
        }

        if (File.Exists(Path.Combine(sourcePath, ".csproj")) || 
            Directory.GetFiles(sourcePath, "*.csproj").Any())
        {
            return _config.Templates.GetValueOrDefault("dotnet");
        }

        return _config.Templates.GetValueOrDefault("static");
    }

    private async Task CopyFilesAsync(string source, string destination, Project? project = null)
    {
        if (!Directory.Exists(destination))
        {
            Directory.CreateDirectory(destination);
        }

        // Clear destination
        foreach (var file in Directory.GetFiles(destination))
        {
            File.Delete(file);
        }
        foreach (var dir in Directory.GetDirectories(destination))
        {
            Directory.Delete(dir, true);
        }

        // Determine source to copy (build output or direct)
        var sourceToCopy = source;
        if (project != null)
        {
            var template = DetectTemplate(source);
            if (template?.OutputDir != null)
            {
                var buildOutput = Path.Combine(source, template.OutputDir);
                if (Directory.Exists(buildOutput))
                {
                    sourceToCopy = buildOutput;
                }
            }
        }

        // Copy files
        foreach (var file in Directory.GetFiles(sourceToCopy, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceToCopy, file);
            var destFile = Path.Combine(destination, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            await CopyFileAsync(file, destFile);
        }
    }

    private async Task CopyFileAsync(string source, string destination)
    {
        using var sourceStream = File.OpenRead(source);
        using var destStream = File.Create(destination);
        await sourceStream.CopyToAsync(destStream);
    }
}
