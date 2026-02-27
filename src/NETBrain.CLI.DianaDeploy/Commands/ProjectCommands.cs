using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using NETBrain.CLI.DianaDeploy.Models;
using NETBrain.CLI.DianaDeploy.Services;

namespace NETBrain.CLI.DianaDeploy.Commands;

// Settings class - must be public for Spectre.Console.Cli
public class ProjectSettings : CommandSettings { }

#region Project Create

public class ProjectCreateCommand : AsyncCommand<ProjectCreateSettings>, ICommandLimiter<ProjectSettings>
{
    private readonly IProjectService _projectService;
    private readonly DeployConfig _config;

    public ProjectCreateCommand(IProjectService projectService, DeployConfig config)
    {
        _projectService = projectService;
        _config = config;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, ProjectCreateSettings settings)
    {
        try
        {
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Creating project...", async ctx =>
                {
                    var project = await _projectService.CreateProjectAsync(
                        settings.Name, 
                        settings.Template,
                        settings.SourcePath);

                    AnsiConsole.MarkupLine($"[green]✓[/] Project created: [blue]{project.Name}[/]");
                    AnsiConsole.MarkupLine($"  ID: [dim]{project.Id}[/]");
                    AnsiConsole.MarkupLine($"  Preview URL: [link]{project.GetDomainForEnvironment("preview")}[/]");
                });

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class ProjectCreateSettings : CommandSettings
{
    [CommandArgument(0, "<NAME>")]
    [Description("Project name")]
    public string Name { get; set; } = string.Empty;

    [CommandOption("-t|--template")]
    [Description("Project template (static, react, vue, nextjs, dotnet)")]
    public string? Template { get; set; }

    [CommandOption("-s|--source")]
    [Description("Source path (defaults to current directory)")]
    public string? SourcePath { get; set; }
}

#endregion

#region Project List

public class ProjectListCommand : AsyncCommand<ProjectListSettings>, ICommandLimiter<ProjectSettings>
{
    private readonly IProjectService _projectService;

    public ProjectListCommand(IProjectService projectService)
    {
        _projectService = projectService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, ProjectListSettings settings)
    {
        var projects = await _projectService.ListProjectsAsync(settings.IncludeInactive);

        if (!projects.Any())
        {
            AnsiConsole.MarkupLine("[dim]No projects found[/]");
            return 0;
        }

        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("Name");
        table.AddColumn("Preview");
        table.AddColumn("Stage");
        table.AddColumn("Production");
        table.AddColumn("Created");

        foreach (var project in projects)
        {
            var preview = FormatStatus(project.Preview?.Status);
            var stage = FormatStatus(project.Stage?.Status);
            var prod = FormatStatus(project.Production?.Status);

            table.AddRow(
                project.Id,
                project.Name,
                preview,
                stage,
                prod,
                project.CreatedAt.ToString("yyyy-MM-dd")
            );
        }

        AnsiConsole.Write(table);
        return 0;
    }

    private static string FormatStatus(DeploymentStatus? status)
    {
        return status switch
        {
            DeploymentStatus.Success => "[green]✓[/]",
            DeploymentStatus.Building => "[yellow]building[/]",
            DeploymentStatus.Deploying => "[yellow]deploying[/]",
            DeploymentStatus.Failed => "[red]✗[/]",
            DeploymentStatus.RollingBack => "[yellow]rolling back[/]",
            _ => "[dim]-[/]"
        };
    }
}

public class ProjectListSettings : CommandSettings
{
    [CommandOption("-a|--all")]
    [Description("Include inactive projects")]
    public bool IncludeInactive { get; set; }
}

#endregion

#region Project Delete

public class ProjectDeleteCommand : AsyncCommand<ProjectDeleteSettings>, ICommandLimiter<ProjectSettings>
{
    private readonly IProjectService _projectService;
    private readonly INginxService _nginxService;

    public ProjectDeleteCommand(IProjectService projectService, INginxService nginxService)
    {
        _projectService = projectService;
        _nginxService = nginxService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, ProjectDeleteSettings settings)
    {
        try
        {
            var project = await _projectService.GetProjectAsync(settings.Id)
                ?? await _projectService.GetProjectByNameAsync(settings.Id);

            if (project == null)
            {
                AnsiConsole.MarkupLine($"[red]✗[/] Project not found: {settings.Id}");
                return 1;
            }

            if (!settings.Force)
            {
                var confirm = AnsiConsole.Confirm($"Delete project '{project.Name}'?");
                if (!confirm) return 0;
            }

            await _nginxService.RemoveProjectAsync(project.Id);
            await _nginxService.ReloadNginxAsync();
            await _projectService.DeleteProjectAsync(project.Id);

            AnsiConsole.MarkupLine($"[green]✓[/] Project deleted: [blue]{project.Name}[/]");
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class ProjectDeleteSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;

    [CommandOption("-f|--force")]
    [Description("Skip confirmation")]
    public bool Force { get; set; }
}

#endregion

#region Project Show

public class ProjectShowCommand : AsyncCommand<ProjectShowSettings>, ICommandLimiter<ProjectSettings>
{
    private readonly IProjectService _projectService;

    public ProjectShowCommand(IProjectService projectService)
    {
        _projectService = projectService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, ProjectShowSettings settings)
    {
        var project = await _projectService.GetProjectAsync(settings.Id)
            ?? await _projectService.GetProjectByNameAsync(settings.Id);

        if (project == null)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Project not found: {settings.Id}");
            return 1;
        }

        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap().PadRight(2));
        grid.AddColumn();

        grid.AddRow("[dim]ID[/]", project.Id);
        grid.AddRow("[dim]Name[/]", project.Name);
        grid.AddRow("[dim]Domain[/]", project.Domain);
        grid.AddRow("[dim]Source[/]", project.SourcePath);
        grid.AddRow("[dim]Created[/]", project.CreatedAt.ToString("yyyy-MM-dd HH:mm"));
        grid.AddRow("[dim]Updated[/]", project.UpdatedAt.ToString("yyyy-MM-dd HH:mm"));
        grid.AddRow("[dim]Active[/]", project.IsActive ? "[green]Yes[/]" : "[red]No[/]");

        AnsiConsole.Write(grid);
        AnsiConsole.WriteLine();

        // Environments
        var envTable = new Table();
        envTable.AddColumn("Environment");
        envTable.AddColumn("Status");
        envTable.AddColumn("URL");
        envTable.AddColumn("Version");
        envTable.AddColumn("Deployed");

        foreach (var env in new[] { "preview", "stage", "production" })
        {
            if (project.Environments.TryGetValue(env, out var deploy))
            {
                var status = deploy.Status switch
                {
                    DeploymentStatus.Success => "[green]✓ Success[/]",
                    DeploymentStatus.Failed => $"[red]✗ Failed[/]",
                    _ => $"[yellow]{deploy.Status}[/]"
                };

                envTable.AddRow(
                    env,
                    status,
                    $"[link]{deploy.Url}[/]",
                    deploy.Version[..Math.Min(12, deploy.Version.Length)],
                    deploy.DeployedAt.ToString("yyyy-MM-dd HH:mm")
                );
            }
            else
            {
                envTable.AddRow(env, "[dim]-[/]", "[dim]-[/]", "[dim]-[/]", "[dim]-[/]");
            }
        }

        AnsiConsole.Write(envTable);
        return 0;
    }
}

public class ProjectShowSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;
}

#endregion
