using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using System.Text.Json;
using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Commands;

// Settings class - must be public for Spectre.Console.Cli
public class ConfigSettings : CommandSettings { }

public class ConfigShowCommand : Command<ConfigShowSettings>, ICommandLimiter<ConfigSettings>
{
    private readonly DeployConfig _config;

    public ConfigShowCommand(DeployConfig config)
    {
        _config = config;
    }

    public override int Execute(CommandContext context, ConfigShowSettings settings)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap().PadRight(2));
        grid.AddColumn();

        grid.AddRow("[dim]Base Path[/]", _config.BasePath);
        grid.AddRow("[dim]Domain[/]", _config.Domain);
        grid.AddRow("[dim]Nginx Config Path[/]", _config.NginxConfigPath);
        grid.AddRow("[dim]Nginx Reload Command[/]", _config.NginxReloadCommand);
        grid.AddRow("[dim]API Host[/]", _config.ApiHost);
        grid.AddRow("[dim]API Port[/]", _config.ApiPort.ToString());
        grid.AddRow("[dim]Build Timeout[/]", $"{_config.BuildTimeoutMinutes} min");
        grid.AddRow("[dim]Default Template[/]", _config.DefaultTemplate);

        AnsiConsole.Write(grid);
        AnsiConsole.WriteLine();

        AnsiConsole.MarkupLine("[dim]Templates:[/]");
        foreach (var template in _config.Templates)
        {
            AnsiConsole.MarkupLine($"  {template.Key}: {template.Value.Description}");
        }

        return 0;
    }
}

public class ConfigShowSettings : CommandSettings
{
}

public class ConfigInitCommand : Command<ConfigInitSettings>, ICommandLimiter<ConfigSettings>
{
    public override int Execute(CommandContext context, ConfigInitSettings settings)
    {
        var config = new DeployConfig();

        AnsiConsole.MarkupLine("[blue]Diana Deploy Configuration[/]");
        AnsiConsole.WriteLine();

        config.BasePath = AnsiConsole.Prompt(
            new TextPrompt<string>("Base path for deployments:")
                .DefaultValue(config.BasePath));

        config.Domain = AnsiConsole.Prompt(
            new TextPrompt<string>("Base domain:")
                .DefaultValue(config.Domain));

        config.NginxConfigPath = AnsiConsole.Prompt(
            new TextPrompt<string>("Nginx config path:")
                .DefaultValue(config.NginxConfigPath));

        config.ApiPort = AnsiConsole.Prompt(
            new TextPrompt<int>("API port:")
                .DefaultValue(config.ApiPort));

        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".diana", "config.json");

        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[green]✓[/] Configuration saved to: [dim]{configPath}[/]");

        return 0;
    }
}

public class ConfigInitSettings : CommandSettings
{
}
