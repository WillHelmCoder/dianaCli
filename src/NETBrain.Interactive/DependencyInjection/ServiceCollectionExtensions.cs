using NETBrain.Core.Embeddings;
using NETBrain.Core.Protocol;
using NETBrain.Interactive.Agent;
using NETBrain.Interactive.Tools;
using NETBrain.LLM;
using NETBrain.Tools.CodeGeneration;
using NETBrain.Tools.DotNet;
using NETBrain.Tools.FileEditing;
using NETBrain.Tools.Git;
using NETBrain.Tools.Shell;
using NETBrain.Tools.Web;
using NETBrain.VectorDB;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NETBrain.Interactive.DependencyInjection;

/// <summary>
/// Extension methods for registering NETBrain services with Dependency Injection.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds NETBrain core services to the dependency injection container.
    /// </summary>
    public static IServiceCollection AddNETBrain(
        this IServiceCollection services,
        string workingDirectory,
        bool skipConfirmations = false,
        bool strictTestMode = false,
        int maxIterations = 30)
    {
        // Configuration
        services.AddSingleton(new AgentConfiguration
        {
            WorkingDirectory = workingDirectory,
            SkipConfirmations = skipConfirmations,
            StrictTestMode = strictTestMode,
            MaxIterations = maxIterations
        });

        // Embedding Service - registered as singleton since it's expensive to create
        services.AddSingleton<IEmbeddingService>(sp =>
        {
            try
            {
                var downloader = new ModelDownloader();
                if (downloader.IsModelAvailable())
                {
                    return new OnnxEmbeddingService(downloader.ModelPath, downloader.VocabPath);
                }
            }
            catch (Exception ex)
            {
                var logger = sp.GetRequiredService<ILogger<IEmbeddingService>>();
                logger.LogWarning(ex, "Failed to create ONNX embedding service, falling back to simple");
            }
            return new SimpleEmbeddingService();
        });

        // Vector Store
        services.AddSingleton<IVectorStore>(sp =>
        {
            var config = sp.GetRequiredService<AgentConfiguration>();
            var embeddingService = sp.GetRequiredService<IEmbeddingService>();
            var dbPath = Path.Combine(config.WorkingDirectory, ".netbrain", "vectors.db");
            var store = new SQLiteVectorStore(dbPath, embeddingService);
            // Initialize synchronously - this is a compromise for DI compatibility
            store.InitializeAsync().Wait();
            return store;
        });

        // Tool Registry - registers all tools
        services.AddSingleton<ToolRegistry>(sp =>
        {
            var config = sp.GetRequiredService<AgentConfiguration>();
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            var registry = new ToolRegistry();

            RegisterTools(registry, config.WorkingDirectory, loggerFactory);
            return registry;
        });

        // ILLMClient - optional registration (may be null if not configured)
        // Use a wrapper to handle the nullable service
        services.AddSingleton<OptionalService<ILLMClient>>(sp =>
        {
            // Try to load config and create LLM client if available
            var config = TryLoadLLMConfig(workingDirectory);
            if (config != null)
            {
                var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
                var client = LLMFactory.Create(config, loggerFactory);
                return new OptionalService<ILLMClient>(client);
            }
            return new OptionalService<ILLMClient>(null);
        });

        // Main Interactive Agent
        services.AddSingleton<InteractiveAgent>();

        return services;
    }

    /// <summary>
    /// Attempts to load LLM configuration from disk.
    /// </summary>
    private static LLMConfig? TryLoadLLMConfig(string workingDirectory)
    {
        var configPath = Path.Combine(workingDirectory, ".netbrain", "config.json");

        // Fallback: check user home directory for global config
        if (!File.Exists(configPath))
        {
            var homeConfig = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".netbrain", "config.json");
            if (File.Exists(homeConfig))
                configPath = homeConfig;
        }

        if (!File.Exists(configPath)) return null;

        try
        {
            var json = File.ReadAllText(configPath);
            var config = System.Text.Json.JsonSerializer.Deserialize<LLMConfig>(json,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            
            return config != null && !string.IsNullOrEmpty(config.ApiKey) ? config : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Registers all tools with the ToolRegistry.
    /// </summary>
    private static void RegisterTools(ToolRegistry registry, string workingDirectory, ILoggerFactory loggerFactory)
    {
        // File Tools
        registry.Register(new NETBrain.Tools.FileEditing.ReadFileTool(workingDirectory));
        registry.Register(new NETBrain.Tools.FileEditing.WriteFileTool(workingDirectory));
        registry.Register(new BulkWriteTool(loggerFactory.CreateLogger<BulkWriteTool>(), workingDirectory));
        registry.Register(new NETBrain.Tools.FileEditing.ListDirectoryTool(workingDirectory));

        // File Editing Tools
        registry.Register(new EditFileTool(loggerFactory.CreateLogger<EditFileTool>(), workingDirectory));
        registry.Register(new InsertAtLineTool(loggerFactory.CreateLogger<InsertAtLineTool>(), workingDirectory));
        registry.Register(new AppendToFileTool(loggerFactory.CreateLogger<AppendToFileTool>(), workingDirectory));
        registry.Register(new FindAndReplaceTool(loggerFactory.CreateLogger<FindAndReplaceTool>(), workingDirectory));
        registry.Register(new DeleteLinesTool(loggerFactory.CreateLogger<DeleteLinesTool>(), workingDirectory));

        // Project Tools
        registry.Register(new ProjectAnalyzer(loggerFactory.CreateLogger<ProjectAnalyzer>()));
        registry.Register(new BuildTool(loggerFactory.CreateLogger<BuildTool>()));
        registry.Register(new BuildAndFixTool(loggerFactory.CreateLogger<BuildAndFixTool>()));
        registry.Register(new DotNetTestTool(loggerFactory.CreateLogger<DotNetTestTool>()));
        registry.Register(new CodeGenerator(loggerFactory.CreateLogger<CodeGenerator>()));
        registry.Register(new AnalyzeFileTool(loggerFactory.CreateLogger<AnalyzeFileTool>(), workingDirectory));

        // Shell and Web Tools
        registry.Register(new RunCommandTool(loggerFactory.CreateLogger<RunCommandTool>(), workingDirectory));
        registry.Register(new WebSearchTool(loggerFactory.CreateLogger<WebSearchTool>()));
        registry.Register(new WebFetchTool(loggerFactory.CreateLogger<WebFetchTool>()));

        // Git Tools
        registry.Register(new GitStatusTool(workingDirectory));
        registry.Register(new GitDiffTool(workingDirectory));
        registry.Register(new GitCommitTool(workingDirectory));
    }
}
