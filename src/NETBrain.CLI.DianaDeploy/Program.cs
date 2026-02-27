using Spectre.Console;
using Spectre.Console.Cli;
using System.Text.Json;
using NETBrain.CLI.DianaDeploy.Commands;
using NETBrain.CLI.DianaDeploy.Models;
using NETBrain.CLI.DianaDeploy.Services;
using NETBrain.CLI.DianaDeploy.Api;

// Load or create config
var config = LoadConfig();

// Check if running API server
if (args.Length > 0 && args[0] == "serve")
{
    return await RunApiServer(config);
}

// Setup services
var registrations = new ServiceCollection();
registrations.AddSingleton(config);
registrations.AddSingleton<IProjectService, ProjectService>();
registrations.AddSingleton<IDeployService, DeployService>();
registrations.AddSingleton<INginxService, NginxService>();

var registrar = new TypeRegistrar(registrations);

var app = new CommandApp(registrar);

app.Configure(configurator =>
{
    configurator.SetApplicationName("diana-deploy");
    configurator.AddExample(new[] { "project", "create", "my-app" });
    configurator.AddExample(new[] { "deploy", "preview", "my-app" });
    configurator.AddExample(new[] { "promote", "my-app", "production" });

    // Project commands
    configurator.AddBranch<ProjectSettings>("project", project =>
    {
        project.SetDescription("Manage projects");
        project.AddCommand<ProjectCreateCommand>("create")
            .WithDescription("Create a new project")
            .WithExample(new[] { "project", "create", "my-app", "-t", "react" });
        
        project.AddCommand<ProjectListCommand>("list")
            .WithDescription("List all projects")
            .WithAlias("ls");
        
        project.AddCommand<ProjectShowCommand>("show")
            .WithDescription("Show project details")
            .WithExample(new[] { "project", "show", "my-app" });
        
        project.AddCommand<ProjectDeleteCommand>("delete")
            .WithDescription("Delete a project")
            .WithAlias("rm");
    });

    // Deploy commands
    configurator.AddCommand<DeployPreviewCommand>("deploy")
        .WithDescription("Deploy to preview environment")
        .WithExample(new[] { "deploy", "preview", "my-app" });

    // Promote commands
    configurator.AddCommand<PromoteCommand>("promote")
        .WithDescription("Promote deployment to next environment")
        .WithExample(new[] { "promote", "my-app", "stage" })
        .WithExample(new[] { "promote", "my-app", "production" });

    // Rollback
    configurator.AddCommand<RollbackCommand>("rollback")
        .WithDescription("Rollback a deployment")
        .WithExample(new[] { "rollback", "my-app", "production" });

    // Logs
    configurator.AddCommand<LogsCommand>("logs")
        .WithDescription("View deployment logs")
        .WithExample(new[] { "logs", "my-app", "-e", "production" });

    // Config
    configurator.AddBranch<ConfigSettings>("config", cfg =>
    {
        cfg.SetDescription("Configuration management");
        cfg.AddCommand<ConfigShowCommand>("show")
            .WithDescription("Show current configuration");
        cfg.AddCommand<ConfigInitCommand>("init")
            .WithDescription("Initialize configuration");
    });

    // Server
    configurator.AddCommand<ServeCommand>("serve")
        .WithDescription("Start the API server");
});

return app.Run(args);

// Helper methods
static DeployConfig LoadConfig()
{
    var configPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".diana", "config.json");

    if (File.Exists(configPath))
    {
        var json = File.ReadAllText(configPath);
        return JsonSerializer.Deserialize<DeployConfig>(json) ?? new DeployConfig();
    }

    return new DeployConfig();
}

static async Task<int> RunApiServer(DeployConfig config)
{
    var projectService = new ProjectService(config);
    var nginxService = new NginxService(config);
    var deployService = new DeployService(config, projectService, nginxService);

    var app = DeployApi.CreateApp(config, projectService, deployService, nginxService);

    AnsiConsole.MarkupLine($"[green]Diana Deploy API Server[/]");
    AnsiConsole.MarkupLine($"Listening on: [blue]http://{config.ApiHost}:{config.ApiPort}[/]");
    AnsiConsole.MarkupLine("Press [yellow]Ctrl+C[/] to stop");
    AnsiConsole.WriteLine();

    await app.RunAsync();
    return 0;
}

// Settings classes are defined in their respective command files

// Serve command
public class ServeCommand : Command<ServeSettings>
{
    public override int Execute(CommandContext context, ServeSettings settings)
    {
        // This is handled in Main
        return 0;
    }
}

public class ServeSettings : CommandSettings { }

// Service provider for Spectre.Console.Cli
public class TypeRegistrar : ITypeRegistrar
{
    private readonly IServiceCollection _builder;

    public TypeRegistrar(IServiceCollection builder)
    {
        _builder = builder;
    }

    public ITypeResolver Build() => new TypeResolver(_builder.BuildServiceProvider());
    public void Register(Type service, Type implementation) => _builder.AddSingleton(service, implementation);
    public void RegisterInstance(Type service, object implementation) => _builder.AddSingleton(service, implementation);
    public void RegisterLazy(Type service, Func<object> factory) => _builder.AddSingleton(service, _ => factory());
}

public class TypeResolver : ITypeResolver, IDisposable
{
    private readonly IServiceProvider _provider;

    public TypeResolver(IServiceProvider provider)
    {
        _provider = provider;
    }

    public object? Resolve(Type? type) => type == null ? null : _provider.GetService(type);
    public void Dispose() => (_provider as IDisposable)?.Dispose();
}
