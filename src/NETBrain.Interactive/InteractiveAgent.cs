using NETBrain.Interactive.Agent;
using NETBrain.Interactive.DependencyInjection;
using NETBrain.Interactive.Localization;
using NETBrain.Interactive.Onboarding;
using NETBrain.Interactive.Tools;
using NETBrain.Core.Protocol;
using NETBrain.LLM;
using NETBrain.Tools.Indexing;
using NETBrain.Tools.Search;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace NETBrain.Interactive;

/// <summary>
/// Main interactive agent that orchestrates the conversation with the user.
/// Refactored to use Dependency Injection.
/// </summary>
public class InteractiveAgent
{
    private readonly AgentConfiguration _config;
    private readonly ToolRegistry _tools;
    private readonly IVectorStore _vectorStore;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<InteractiveAgent> _logger;
    private readonly OptionalService<ILLMClient> _llmClientOptional;
    
    private AgentLoop? _agentLoop;
    private Task? _backgroundIndexTask;
    private volatile bool _isIndexing;
    private int _indexedFileCount;
    private string? _indexSummary;

    public bool IsLLMConfigured => _agentLoop != null;
    public bool IsIndexing => _isIndexing;
    public int IndexedFileCount => _indexedFileCount;
    public string? IndexSummary => _indexSummary;
    public ToolRegistry Tools => _tools;

    /// <summary>Returns provider info string like "openai (gpt-4o)" or null.</summary>
    public string? ProviderInfo => _llmClientOptional.Value != null
        ? $"{_llmClientOptional.Value.ProviderName}"
        : null;

    /// <summary>Short label for the embedding type in use (for banner display).</summary>
    public string EmbeddingLabel => _vectorStore is SQLiteVectorStore sqliteStore
        ? (sqliteStore.UsesSemanticEmbeddings ? "ONNX semantic" : "simple hash")
        : "simple hash";

    /// <summary>
    /// Creates a new InteractiveAgent with dependency injection.
    /// </summary>
    public InteractiveAgent(
        AgentConfiguration config,
        ToolRegistry tools,
        IVectorStore vectorStore,
        ILoggerFactory loggerFactory,
        ILogger<InteractiveAgent> logger,
        OptionalService<ILLMClient> llmClientOptional)
    {
        _config = config;
        _tools = tools;
        _vectorStore = vectorStore;
        _loggerFactory = loggerFactory;
        _logger = logger;
        _llmClientOptional = llmClientOptional;

        // Ensure knowledge directory exists
        var knowledgeDir = Path.Combine(config.WorkingDirectory, ".netbrain", "knowledge");
        Directory.CreateDirectory(knowledgeDir);

        // Register indexing tools that need the vector store
        RegisterIndexingTools(vectorStore, config.WorkingDirectory);

        // Start background indexing
        StartBackgroundIndexing(config.WorkingDirectory, knowledgeDir);

        // Initialize AgentLoop if LLM client is available
        if (_llmClientOptional.Value != null)
        {
            InitializeAgentLoop();
        }
    }

    private void RegisterIndexingTools(IVectorStore vectorStore, string workingDirectory)
    {
        if (vectorStore is SQLiteVectorStore sqliteStore)
        {
            _tools.Register(new ReindexProjectTool(sqliteStore, workingDirectory));
            _tools.Register(new GetIndexStatsTool(sqliteStore));
            _tools.Register(new SearchKnowledgeTool(sqliteStore, _loggerFactory.CreateLogger<SearchKnowledgeTool>()));
            _tools.Register(new SemanticSearchTool(vectorStore, _loggerFactory.CreateLogger<SemanticSearchTool>()));
        }
    }

    private void StartBackgroundIndexing(string workingDirectory, string knowledgeDir)
    {
        _isIndexing = true;
        _indexedFileCount = 0;

        _backgroundIndexTask = Task.Run(async () =>
        {
            try
            {
                // Use incremental indexing with content-based hashing
                var result = await ((SQLiteVectorStore)_vectorStore).IndexProjectIncrementalAsync(workingDirectory, new Progress<string>(msg =>
                {
                    if (msg.StartsWith("Indexing:"))
                        Interlocked.Increment(ref _indexedFileCount);
                    if (msg.StartsWith("Indexed "))
                        _indexSummary = msg;
                }));

                // Index knowledge base after project indexing
                if (_vectorStore is SQLiteVectorStore sqliteStore)
                {
                    await sqliteStore.IndexKnowledgeAsync(knowledgeDir, new Progress<string>(_ => { }));
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background indexing failed");
            }
            finally
            {
                _isIndexing = false;
            }
        });
    }

    private void InitializeAgentLoop()
    {
        if (_llmClientOptional.Value == null) return;

        try
        {
            _agentLoop = new AgentLoop(
                _llmClientOptional.Value,
                _tools,
                _vectorStore,
                _config.WorkingDirectory,
                _loggerFactory.CreateLogger<AgentLoop>(),
                maxIterations: _config.MaxIterations,
                skipConfirmations: _config.SkipConfirmations,
                strictTestMode: _config.StrictTestMode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize AgentLoop");
        }
    }

    public async Task ProcessAsync(string userInput)
    {
        var cmd = userInput.TrimStart('/').TrimStart();

        if (cmd == "clear")
        {
            _agentLoop?.ClearHistory();
            AnsiConsole.MarkupLine($"[grey]{Lang.Get("history_cleared")}[/]");
            return;
        }

        if (cmd == "logout")
        {
            if (File.Exists(OnboardingWizard.OnboardingPath)) File.Delete(OnboardingWizard.OnboardingPath);
            if (File.Exists(OnboardingWizard.ConfigPath)) File.Delete(OnboardingWizard.ConfigPath);

            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("logout_done")}[/]");
            return;
        }

        if (cmd == "index")
        {
            await HandleReindexCommand();
            return;
        }

        if (cmd == "stats")
        {
            HandleStatsCommand();
            return;
        }

        if (cmd == "tools")
        {
            HandleToolsCommand();
            return;
        }

        if (cmd == "help" || cmd == "?")
        {
            ShowHelp();
            return;
        }

        if (cmd.StartsWith("plan ") || cmd == "plan")
        {
            await HandlePlanCommand(cmd);
            return;
        }

        if (cmd == "kb")
        {
            HandleKbCommand();
            return;
        }

        if (cmd == "privacy")
        {
            OnboardingWizard.ShowLegalDocument(
                LegalDocuments.GetPrivacyPolicy(), Lang.Get("privacy_title"));
            return;
        }

        if (cmd == "terms")
        {
            OnboardingWizard.ShowLegalDocument(
                LegalDocuments.GetTermsAndConditions(), Lang.Get("terms_title"));
            return;
        }

        if (cmd.StartsWith("config"))
        {
            await ConfigureLLMAsync();
            return;
        }

        if (cmd == "download-model")
        {
            await DownloadModelAsync();
            return;
        }

        // Slash commands for direct tool access
        if (userInput.StartsWith("/"))
        {
            await HandleSlashCommand(cmd);
            return;
        }

        // If LLM not configured, use legacy mode
        if (_agentLoop == null)
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("llm_not_configured")}[/]");
            AnsiConsole.MarkupLine($"[grey]{Lang.Get("legacy_mode")}[/]");
            await ProcessLegacyAsync(userInput);
            return;
        }

        // Use AgentLoop with LLM
        await _agentLoop.RunAsync(userInput);
    }

    private async Task HandleReindexCommand()
    {
        if (_isIndexing)
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("indexing_in_progress")}[/]");
            if (_backgroundIndexTask != null) await _backgroundIndexTask;
            return;
        }

        _isIndexing = true;
        _indexedFileCount = 0;
        _indexSummary = null;

        try
        {
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("blue"))
                .StartAsync(Lang.Get("reindexing"), async ctx =>
                {
                    var result = await ((SQLiteVectorStore)_vectorStore).IndexProjectIncrementalAsync(_config.WorkingDirectory, new Progress<string>(msg =>
                    {
                        if (msg.StartsWith("Indexing:"))
                        {
                            var count = Interlocked.Increment(ref _indexedFileCount);
                            ctx.Status(Lang.Get("indexing_files", count));
                        }
                        if (msg.StartsWith("Indexed "))
                            _indexSummary = msg;
                    }));
                    
                    _indexSummary = $"{result.NewFiles + result.ModifiedFiles} changed ({result.UnchangedFiles} unchanged)";
                });
            AnsiConsole.MarkupLine($"[green]✓ {Markup.Escape(_indexSummary)}[/]");
        }
        finally
        {
            _isIndexing = false;
        }
    }

    private void HandleStatsCommand()
    {
        if (_vectorStore is SQLiteVectorStore sqliteStore)
        {
            var stats = sqliteStore.GetStats();
            if (!stats.IsIndexed)
            {
                AnsiConsole.MarkupLine($"[yellow]{Lang.Get("not_indexed")}[/]");
                return;
            }
            var table = new Table();
            table.AddColumn("Property");
            table.AddColumn("Value");
            table.AddRow("Chunks", stats.ChunkCount.ToString());
            table.AddRow("Files", stats.FileCount.ToString());
            table.AddRow("Last Indexed", stats.LastIndexed.ToString("g"));
            table.AddRow("DB Size", FormatBytes(stats.DatabaseSize));
            table.AddRow("Embeddings", stats.EmbeddingType);
            AnsiConsole.Write(table);
        }
        else
        {
            AnsiConsole.MarkupLine("[yellow]Stats not available for this vector store type.[/]");
        }
    }

    private void HandleToolsCommand()
    {
        var table = new Table();
        table.AddColumn("Tool");
        table.AddColumn("Description");
        foreach (var tool in _tools.GetAll())
            table.AddRow($"[green]{Markup.Escape(tool.Name)}[/]", Markup.Escape(tool.Description));
        AnsiConsole.Write(table);
    }

    private async Task HandlePlanCommand(string cmd)
    {
        if (_llmClientOptional.Value == null)
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("llm_not_configured")}[/]");
            return;
        }

        var objective = cmd.Length > 5 ? cmd[5..].Trim() : "";
        if (string.IsNullOrEmpty(objective))
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("plan_usage")}[/]");
            AnsiConsole.MarkupLine($"[dim]{Lang.Get("plan_example")}[/]");
            return;
        }

        // Create PlanningAgentLoop manually with the injected LLM client
        var planningLoop = new PlanningAgentLoop(
            _llmClientOptional.Value,
            _tools,
            _vectorStore,
            _config.WorkingDirectory,
            _loggerFactory.CreateLogger<PlanningAgentLoop>(),
            strictTestMode: _config.StrictTestMode,
            maxExecutionTurns: _config.MaxIterations);

        await planningLoop.RunAsync(objective);
    }

    private void HandleKbCommand()
    {
        var kbDir = Path.Combine(_config.WorkingDirectory, ".netbrain", "knowledge");
        if (!Directory.Exists(kbDir) || !Directory.GetFiles(kbDir, "*.md").Any())
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("no_kb_files")}[/]");
            AnsiConsole.MarkupLine($"[dim]{Lang.Get("kb_add_hint", kbDir)}[/]");
            return;
        }
        var files = Directory.GetFiles(kbDir, "*.md");
        AnsiConsole.MarkupLine($"[blue]{Lang.Get("kb_header", files.Length)}[/]");
        foreach (var f in files)
            AnsiConsole.MarkupLine($"  [green]{Path.GetFileName(f)}[/] [dim]({new FileInfo(f).Length} bytes)[/]");
    }

    private async Task ConfigureLLMAsync()
    {
        AnsiConsole.MarkupLine($"[blue]{Lang.Get("config_title")}[/]");

        var provider = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title(Lang.Get("config_select"))
                .AddChoices("Kimi", "OpenAI", "Claude"));

        var apiKey = AnsiConsole.Prompt(
            new TextPrompt<string>(Lang.Get("config_apikey", provider))
                .Secret());

        var (model, analysisModel) = provider switch
        {
            "Kimi" => ("kimi-k2-turbo-preview", "kimi-k2-thinking"),
            "OpenAI" => ("gpt-4o", "o3"),
            "Claude" => ("claude-sonnet-4-6", "claude-opus-4-6"),
            _ => ("gpt-4o", "o3")
        };

        var llmConfig = new LLMConfig
        {
            Provider = provider,
            ApiKey = apiKey,
            Model = model,
            AnalysisModel = analysisModel
        };

        // Save config locally
        var configPath = Path.Combine(_config.WorkingDirectory, ".netbrain", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var configJson = System.Text.Json.JsonSerializer.Serialize(llmConfig);
        await File.WriteAllTextAsync(configPath, configJson);

        // Also save as global config
        var globalConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".netbrain", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(globalConfigPath)!);
        await File.WriteAllTextAsync(globalConfigPath, configJson);

        AnsiConsole.MarkupLine($"[green]{Lang.Get("config_done", provider)}[/]");
        AnsiConsole.MarkupLine("[yellow]Restart Diana to use the new configuration.[/]");
    }

    private async Task DownloadModelAsync()
    {
        var downloader = new ModelDownloader();

        if (downloader.IsModelAvailable())
        {
            AnsiConsole.MarkupLine($"[green]{Lang.Get("model_already_downloaded")}[/]");
            AnsiConsole.MarkupLine($"[dim]Path: {downloader.ModelPath}[/]");
            return;
        }

        AnsiConsole.MarkupLine($"[blue]{Lang.Get("model_downloading")}[/]");
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("model_semantic_desc")}[/]");
        AnsiConsole.MarkupLine("[dim]Source: HuggingFace (sentence-transformers/all-MiniLM-L6-v2)[/]");
        AnsiConsole.WriteLine();

        try
        {
            await AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new SpinnerColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask("[green]Downloading model[/]", maxValue: 100);

                    await downloader.EnsureModelExistsAsync(new Progress<string>(msg =>
                    {
                        if (msg.Contains('%'))
                        {
                            var pctStr = msg.Split('%')[0];
                            var lastSpace = pctStr.LastIndexOf(' ');
                            if (lastSpace >= 0 && int.TryParse(pctStr[(lastSpace + 1)..], out var pct))
                                task.Value = pct;
                        }
                        task.Description = $"[dim]{Markup.Escape(msg)}[/]";
                    }));

                    task.Value = 100;
                });

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[green]{Lang.Get("model_download_ok")}[/]");
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("model_reload")}[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]{Lang.Get("model_download_fail", Markup.Escape(ex.Message))}[/]");
            AnsiConsole.MarkupLine("[dim]Check your internet connection and try again.[/]");
        }
    }

    private async Task HandleSlashCommand(string cmd)
    {
        var parts = cmd.Split(' ', 2);
        var command = parts[0].ToLower();
        var arg = parts.Length > 1 ? parts[1].Trim() : "";

        switch (command)
        {
            case "read":
                if (string.IsNullOrEmpty(arg)) { AnsiConsole.MarkupLine("[yellow]Usage: /read <file>[/]"); return; }
                var readResult = await _tools.ExecuteAsync("read_file", new() { ["path"] = arg });
                if (readResult.Success)
                    AnsiConsole.Write(new Panel(Markup.Escape(readResult.Content)).Header(arg).Border(BoxBorder.Rounded));
                else
                    AnsiConsole.MarkupLine($"[red]{Markup.Escape(readResult.Error ?? "Error")}[/]");
                break;

            case "ls":
                var lsResult = await _tools.ExecuteAsync("list_directory", new() { ["path"] = string.IsNullOrEmpty(arg) ? "." : arg });
                AnsiConsole.MarkupLine(lsResult.Success ? Markup.Escape(lsResult.Content) : $"[red]{Markup.Escape(lsResult.Error ?? "Error")}[/]");
                break;

            case "build":
                var csproj = FindCsproj();
                if (csproj == null) { AnsiConsole.MarkupLine($"[red]{Lang.Get("no_csproj")}[/]"); return; }
                AnsiConsole.MarkupLine($"[yellow]{Lang.Get("building", Path.GetFileName(csproj))}[/]");
                var buildResult = await _tools.ExecuteAsync("dotnet_build", new() { ["path"] = string.IsNullOrEmpty(arg) ? csproj : arg });
                AnsiConsole.MarkupLine(buildResult.Success ? $"[green]{Lang.Get("build_successful")}[/]" : $"[red]{Lang.Get("build_failed")}[/]\n{Markup.Escape(buildResult.Error ?? buildResult.Content)}");
                break;

            case "analyze":
                AnsiConsole.MarkupLine($"[yellow]{Lang.Get("analyzing_project")}[/]");
                var analyzeResult = await _tools.ExecuteAsync("analyze_project", new() { ["path"] = string.IsNullOrEmpty(arg) ? _config.WorkingDirectory : arg });
                AnsiConsole.MarkupLine(analyzeResult.Success ? Markup.Escape(analyzeResult.Content) : $"[red]{Markup.Escape(analyzeResult.Error ?? "Error")}[/]");
                break;

            case "search":
                if (string.IsNullOrEmpty(arg)) { AnsiConsole.MarkupLine("[yellow]Usage: /search <query>[/]"); return; }
                var searchResult = await _tools.ExecuteAsync("search_code", new() { ["query"] = arg, ["topK"] = 5 });
                AnsiConsole.MarkupLine(searchResult.Success ? Markup.Escape(searchResult.Content) : $"[red]{Markup.Escape(searchResult.Error ?? "Error")}[/]");
                break;

            default:
                AnsiConsole.MarkupLine($"[yellow]{Lang.Get("unknown_command", command)}[/]");
                break;
        }
    }

    private static void ShowHelp()
    {
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine($"[blue bold]{Lang.Get("help_title")}[/]");
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine($"[blue]{Lang.Get("help_chat")}[/]");
        AnsiConsole.MarkupLine($"  {Lang.Get("help_chat_desc")}");
        AnsiConsole.MarkupLine($"  {Lang.Get("help_chat_ai")}");
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine($"[blue]{Lang.Get("help_commands")}[/]");
        AnsiConsole.MarkupLine($"  [green]/help[/]            {Lang.Get("help_show_help")}");
        AnsiConsole.MarkupLine($"  [green]/clear[/]           {Lang.Get("help_clear")}");
        AnsiConsole.MarkupLine($"  [green]/config[/]          {Lang.Get("help_config")}");
        AnsiConsole.MarkupLine($"  [green]/index[/]           {Lang.Get("help_index")}");
        AnsiConsole.MarkupLine($"  [green]/stats[/]           {Lang.Get("help_stats")}");
        AnsiConsole.MarkupLine($"  [green]/tools[/]           {Lang.Get("help_tools")}");
        AnsiConsole.MarkupLine($"  [green]/plan[/] <goal>      {Lang.Get("help_plan")}");
        AnsiConsole.MarkupLine($"  [green]/kb[/]              {Lang.Get("help_kb")}");
        AnsiConsole.MarkupLine($"  [green]/download-model[/]  {Lang.Get("help_download_model")}");
        AnsiConsole.MarkupLine($"  [green]/privacy[/]         {Lang.Get("help_privacy")}");
        AnsiConsole.MarkupLine($"  [green]/terms[/]           {Lang.Get("help_terms")}");
        AnsiConsole.MarkupLine($"  [green]/logout[/]          {Lang.Get("help_logout")}");
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine($"[blue]{Lang.Get("help_direct_tools")}[/]");
        AnsiConsole.MarkupLine($"  [green]/read[/] <file>     {Lang.Get("help_read")}");
        AnsiConsole.MarkupLine($"  [green]/ls[/] [[path]]       {Lang.Get("help_ls")}");
        AnsiConsole.MarkupLine($"  [green]/build[/]           {Lang.Get("help_build")}");
        AnsiConsole.MarkupLine($"  [green]/analyze[/]         {Lang.Get("help_analyze")}");
        AnsiConsole.MarkupLine($"  [green]/search[/] <query>  {Lang.Get("help_search")}");
        AnsiConsole.MarkupLine("");
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("help_examples")}[/]");
        AnsiConsole.MarkupLine($"[dim]  {Lang.Get("help_example_1")}[/]");
        AnsiConsole.MarkupLine($"[dim]  {Lang.Get("help_example_2")}[/]");
        AnsiConsole.MarkupLine($"[dim]  {Lang.Get("help_example_3")}[/]");
        AnsiConsole.MarkupLine("");
    }

    private async Task ProcessLegacyAsync(string userInput)
    {
        await HandleSlashCommand(userInput.TrimStart());
    }

    public async Task WaitForIndexingAsync()
    {
        if (_backgroundIndexTask != null)
            await _backgroundIndexTask;
    }

    private string? FindCsproj()
    {
        return Directory.GetFiles(_config.WorkingDirectory, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault()
            ?? Directory.GetFiles(_config.WorkingDirectory, "*.csproj", SearchOption.AllDirectories).FirstOrDefault();
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}
