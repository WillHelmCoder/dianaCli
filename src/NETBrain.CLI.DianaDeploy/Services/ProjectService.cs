using System.Text.Json;
using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// File-based implementation of project service
/// </summary>
public class ProjectService : IProjectService
{
    private readonly DeployConfig _config;
    private readonly string _projectsFile;
    private readonly string _projectsDir;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ProjectService(DeployConfig config)
    {
        _config = config;
        _projectsDir = Path.Combine(_config.BasePath, ".diana");
        _projectsFile = Path.Combine(_projectsDir, "projects.json");
        
        EnsureDirectories();
    }

    private void EnsureDirectories()
    {
        Directory.CreateDirectory(_projectsDir);
        foreach (var env in _config.Environments)
        {
            Directory.CreateDirectory(Path.Combine(_config.BasePath, env));
        }
    }

    public async Task<Project> CreateProjectAsync(string name, string? template = null, string? sourcePath = null)
    {
        await _lock.WaitAsync();
        try
        {
            var projects = await LoadProjectsAsync();
            
            if (projects.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.IsActive))
            {
                throw new InvalidOperationException($"Project '{name}' already exists");
            }

            var project = new Project
            {
                Name = name,
                Domain = _config.Domain,
                SourcePath = sourcePath ?? Directory.GetCurrentDirectory()
            };

            // Create deployment directories: /var/www/Diana/{projectName}/{Environment}/
            foreach (var env in _config.Environments)
            {
                var deployPath = GetDeploymentPath(project.Name, env);
                Directory.CreateDirectory(deployPath);
            }

            projects.Add(project);
            await SaveProjectsAsync(projects);

            return project;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<Project?> GetProjectAsync(string id)
    {
        var projects = await LoadProjectsAsync();
        return projects.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && p.IsActive);
    }

    public async Task<Project?> GetProjectByNameAsync(string name)
    {
        var projects = await LoadProjectsAsync();
        return projects.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.IsActive);
    }

    public async Task<IEnumerable<Project>> ListProjectsAsync(bool includeInactive = false)
    {
        var projects = await LoadProjectsAsync();
        return includeInactive ? projects : projects.Where(p => p.IsActive);
    }

    public async Task<Project> UpdateProjectAsync(Project project)
    {
        await _lock.WaitAsync();
        try
        {
            var projects = await LoadProjectsAsync();
            var index = projects.FindIndex(p => p.Id == project.Id);
            
            if (index < 0)
            {
                throw new InvalidOperationException($"Project '{project.Id}' not found");
            }

            project.UpdatedAt = DateTime.UtcNow;
            projects[index] = project;
            await SaveProjectsAsync(projects);

            return project;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> DeleteProjectAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            var projects = await LoadProjectsAsync();
            var project = projects.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            
            if (project == null)
            {
                return false;
            }

            project.IsActive = false;
            project.UpdatedAt = DateTime.UtcNow;
            
            await SaveProjectsAsync(projects);
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public string GetDeploymentPath(string projectName, string environment)
    {
        // /var/www/Diana/{projectName}/{Environment}/
        return Path.Combine(_config.BasePath, projectName, environment);
    }

    private async Task<List<Project>> LoadProjectsAsync()
    {
        if (!File.Exists(_projectsFile))
        {
            return new List<Project>();
        }

        var json = await File.ReadAllTextAsync(_projectsFile);
        return JsonSerializer.Deserialize<List<Project>>(json) ?? new List<Project>();
    }

    private async Task SaveProjectsAsync(List<Project> projects)
    {
        var json = JsonSerializer.Serialize(projects, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(_projectsFile, json);
    }
}
