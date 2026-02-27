using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using NETBrain.CLI.DianaDeploy.Models;
using NETBrain.CLI.DianaDeploy.Services;

namespace NETBrain.CLI.DianaDeploy.Commands;

#region Deploy Preview

public class DeployPreviewCommand : AsyncCommand<DeployPreviewSettings>
{
    private readonly IProjectService _projectService;
    private readonly IDeployService _deployService;

    public DeployPreviewCommand(IProjectService projectService, IDeployService deployService)
    {
        _projectService = projectService;
        _deployService = deployService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, DeployPreviewSettings settings)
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

            var deployment = await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Deploying to preview...", async ctx =>
                {
                    return await _deployService.DeployPreviewAsync(
                        project.Id, 
                        settings.GitCommit, 
                        settings.GitBranch);
                });

            if (deployment.Status == DeploymentStatus.Success)
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Deployed to preview!");
                AnsiConsole.MarkupLine($"  URL: [link]{deployment.Url}[/]");
                AnsiConsole.MarkupLine($"  Version: [dim]{deployment.Version}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]✗[/] Deployment failed: {deployment.ErrorMessage}");
                return 1;
            }

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class DeployPreviewSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;

    [CommandOption("-c|--commit")]
    [Description("Git commit hash")]
    public string? GitCommit { get; set; }

    [CommandOption("-b|--branch")]
    [Description("Git branch")]
    public string? GitBranch { get; set; }
}

#endregion

#region Promote

public class PromoteCommand : AsyncCommand<PromoteSettings>
{
    private readonly IProjectService _projectService;
    private readonly IDeployService _deployService;

    public PromoteCommand(IProjectService projectService, IDeployService deployService)
    {
        _projectService = projectService;
        _deployService = deployService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, PromoteSettings settings)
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

            Deployment deployment;
            string action;

            switch (settings.Target.ToLower())
            {
                case "stage":
                    action = "Promoting to stage...";
                    deployment = await AnsiConsole.Status()
                        .Spinner(Spinner.Known.Dots)
                        .StartAsync(action, async _ => 
                            await _deployService.PromoteToStageAsync(project.Id));
                    break;

                case "production":
                case "prod":
                    action = "Promoting to production...";
                    
                    if (!settings.Force)
                    {
                        var confirm = AnsiConsole.Confirm(
                            "Promote to production? This will make the changes live.");
                        if (!confirm) return 0;
                    }

                    deployment = await AnsiConsole.Status()
                        .Spinner(Spinner.Known.Dots)
                        .StartAsync(action, async _ => 
                            await _deployService.PromoteToProductionAsync(project.Id));
                    break;

                default:
                    AnsiConsole.MarkupLine($"[red]✗[/] Unknown target: {settings.Target}");
                    AnsiConsole.MarkupLine("  Valid targets: stage, production");
                    return 1;
            }

            if (deployment.Status == DeploymentStatus.Success)
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Promoted to {settings.Target}!");
                AnsiConsole.MarkupLine($"  URL: [link]{deployment.Url}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]✗[/] Promotion failed: {deployment.ErrorMessage}");
                return 1;
            }

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class PromoteSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;

    [CommandArgument(1, "<TARGET>")]
    [Description("Target environment (stage, production)")]
    public string Target { get; set; } = string.Empty;

    [CommandOption("-f|--force")]
    [Description("Skip confirmation for production")]
    public bool Force { get; set; }
}

#endregion

#region Rollback

public class RollbackCommand : AsyncCommand<RollbackSettings>
{
    private readonly IProjectService _projectService;
    private readonly IDeployService _deployService;

    public RollbackCommand(IProjectService projectService, IDeployService deployService)
    {
        _projectService = projectService;
        _deployService = deployService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, RollbackSettings settings)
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
                var confirm = AnsiConsole.Confirm(
                    $"Rollback {settings.Environment} deployment?");
                if (!confirm) return 0;
            }

            var success = await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Rolling back...", async _ => 
                    await _deployService.RollbackAsync(project.Id, settings.Environment));

            if (success)
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Rolled back {settings.Environment}");
            }
            else
            {
                AnsiConsole.MarkupLine($"[red]✗[/] No backup available for rollback");
                return 1;
            }

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class RollbackSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;

    [CommandArgument(1, "<ENV>")]
    [Description("Environment to rollback")]
    public string Environment { get; set; } = "production";

    [CommandOption("-f|--force")]
    [Description("Skip confirmation")]
    public bool Force { get; set; }
}

#endregion

#region Logs

public class LogsCommand : AsyncCommand<LogsSettings>
{
    private readonly IProjectService _projectService;
    private readonly IDeployService _deployService;

    public LogsCommand(IProjectService projectService, IDeployService deployService)
    {
        _projectService = projectService;
        _deployService = deployService;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, LogsSettings settings)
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

            var logs = await _deployService.GetLogsAsync(project.Id, settings.Environment, settings.Lines);
            
            AnsiConsole.MarkupLine($"[dim]Logs for {settings.Environment}:[/]");
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine(logs);

            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]✗[/] Error: {ex.Message}");
            return 1;
        }
    }
}

public class LogsSettings : CommandSettings
{
    [CommandArgument(0, "<ID>")]
    [Description("Project ID or name")]
    public string Id { get; set; } = string.Empty;

    [CommandOption("-e|--env")]
    [Description("Environment (preview, stage, production)")]
    public string Environment { get; set; } = "production";

    [CommandOption("-n|--lines")]
    [Description("Number of lines to show")]
    public int Lines { get; set; } = 100;
}

#endregion
