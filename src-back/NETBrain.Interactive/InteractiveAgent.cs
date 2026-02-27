using NETBrain.Interactive.Agent;
using NETBrain.Interactive.Localization;
using NETBrain.Interactive.Onboarding;
using NETBrain.Interactive.Tools;
using NETBrain.Core.Embeddings;
using NETBrain.LLM;
using NETBrain.Tools.DotNet;
using NETBrain.Tools.CodeGeneration;
using NETBrain.Tools.FileEditing;
using NETBrain.Tools.Indexing;
using NETBrain.Tools.Search;
using NETBrain.Tools.Git;
using NETBrain.Tools.Shell;
using NETBrain.Tools.Web;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace NETBrain.Interactive;

public class InteractiveAgent
{
    private readonly string _workingDirectory;
    private readonly ToolRegistry _tools;
    private readonly IVectorStore _vectorStore;
    private readonly ILoggerFactory _loggerFactory;
    private readonly bool _skipConfirmations;
    private readonly bool _strictTestMode;
    private AgentLoop? _agentLoop;
    private LLMConfig? _llmConfig;
    private IDisposable? _embeddingDisposable;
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
    public string? ProviderInfo => _llmConfig != null
        ? $"{_llmConfig.Provider} ({_llmConfig.Model})"
        : null;

    public InteractiveAgent(string workingDirectory, ILoggerFactory loggerFactory, bool skipConfirmations = false, bool strictTestMode = false)
    {
        _workingDirectory = workingDirectory;
        _loggerFactory = loggerFactory;
        _skipConfirmations = skipConfirmations;
        _strictTestMode = strictTestMode;

        // Initialize Embedding Service (try ONNX, fallback to Simple)
        var embeddingService = CreateEmbeddingService();

        // Initialize Vector Store with embedding service
        var dbPath = Path.Combine(workingDirectory, ".netbrain", "vectors.db");
        _vectorStore = new SQLiteVectorStore(dbPath, embeddingService);
        _vectorStore.InitializeAsync().Wait();

        // Index project in background (silent counter, no console spam)
        _isIndexing = true;
        _indexedFileCount = 0;
        // Ensure knowledge directory exists
        var knowledgeDir = Path.Combine(workingDirectory, ".netbrain", "knowledge");
        Directory.CreateDirectory(knowledgeDir);

        _backgroundIndexTask = Task.Run(async () =>
        {
            try
            {
                await _vectorStore.IndexProjectAsync(workingDirectory, new Progress<string>(msg =>
                {
                    if (msg.StartsWith("Indexing:"))
                        Interlocked.Increment(ref _indexedFileCount);
                    // Capture the final summary line
                    if (msg.StartsWith("Indexed "))
                        _indexSummary = msg;
                }));

                // Index knowledge base after project indexing
                var sqlStore = (SQLiteVectorStore)_vectorStore;
                await sqlStore.IndexKnowledgeAsync(knowledgeDir, new Progress<string>(_ => { }));
            }
            finally
            {
                _isIndexing = false;
            }
        });

        // Setup tools
        _tools = new ToolRegistry();
        _tools.Register(new ReadFileTool(workingDirectory));
        _tools.Register(new WriteFileTool(workingDirectory));
        _tools.Register(new ListDirectoryTool(workingDirectory));

        // File Editing Tools
        _tools.Register(new EditFileTool(loggerFactory.CreateLogger<EditFileTool>(), workingDirectory));
        _tools.Register(new InsertAtLineTool(loggerFactory.CreateLogger<InsertAtLineTool>(), workingDirectory));
        _tools.Register(new AppendToFileTool(loggerFactory.CreateLogger<AppendToFileTool>(), workingDirectory));
        _tools.Register(new FindAndReplaceTool(loggerFactory.CreateLogger<FindAndReplaceTool>(), workingDirectory));
        _tools.Register(new DeleteLinesTool(loggerFactory.CreateLogger<DeleteLinesTool>(), workingDirectory));

        // Other tools
        _tools.Register(new ProjectAnalyzer(loggerFactory.CreateLogger<ProjectAnalyzer>()));
        _tools.Register(new BuildTool(loggerFactory.CreateLogger<BuildTool>()));
        _tools.Register(new DotNetTestTool(loggerFactory.CreateLogger<DotNetTestTool>()));
        _tools.Register(new CodeGenerator(loggerFactory.CreateLogger<CodeGenerator>()));
        _tools.Register(new SemanticSearchTool(_vectorStore, loggerFactory.CreateLogger<SemanticSearchTool>()));

        // Shell command execution
        _tools.Register(new RunCommandTool(loggerFactory.CreateLogger<RunCommandTool>(), workingDirectory));

        // Web tools
        _tools.Register(new WebSearchTool(loggerFactory.CreateLogger<WebSearchTool>()));
        _tools.Register(new WebFetchTool(loggerFactory.CreateLogger<WebFetchTool>()));

        // Git tools
        _tools.Register(new GitStatusTool(workingDirectory));
        _tools.Register(new GitDiffTool(workingDirectory));
        _tools.Register(new GitCommitTool(workingDirectory));

        // Indexing tools (LLM can call these to re-index after making changes)
        var sqliteStore = (SQLiteVectorStore)_vectorStore;
        _tools.Register(new ReindexProjectTool(sqliteStore, workingDirectory));
        _tools.Register(new GetIndexStatsTool(sqliteStore));
        _tools.Register(new SearchKnowledgeTool(sqliteStore, loggerFactory.CreateLogger<SearchKnowledgeTool>()));

        // Auto-load LLM config if exists
        TryLoadConfig();
    }

    /// <summary>Short label for the embedding type in use (for banner display).</summary>
    public string EmbeddingLabel { get; private set; } = "simple hash";

    private IEmbeddingService CreateEmbeddingService()
    {
        try
        {
            var downloader = new ModelDownloader();
            if (downloader.IsModelAvailable())
            {
                var service = new OnnxEmbeddingService(downloader.ModelPath, downloader.VocabPath);
                _embeddingDisposable = service;
                EmbeddingLabel = "ONNX semantic";
                return service;
            }
            else
            {
                EmbeddingLabel = "simple hash";
                return new SimpleEmbeddingService();
            }
        }
        catch
        {
            EmbeddingLabel = "simple hash";
            return new SimpleEmbeddingService();
        }
    }

    private void TryLoadConfig()
    {
        var configPath = Path.Combine(_workingDirectory, ".netbrain", "config.json");

        // Fallback: check user home directory for global config
        if (!File.Exists(configPath))
        {
            var homeConfig = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".netbrain", "config.json");
            if (File.Exists(homeConfig))
                configPath = homeConfig;
        }

        if (!File.Exists(configPath)) return;

        try
        {
            var json = File.ReadAllText(configPath);
            _llmConfig = System.Text.Json.JsonSerializer.Deserialize<LLMConfig>(json,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (_llmConfig != null && !string.IsNullOrEmpty(_llmConfig.ApiKey))
            {
                var llm = LLMFactory.Create(_llmConfig, _loggerFactory);
                _agentLoop = new AgentLoop(
                    llm, _tools, _vectorStore, _workingDirectory,
                    _loggerFactory.CreateLogger<AgentLoop>(),
                    skipConfirmations: _skipConfirmations,
                    strictTestMode: _strictTestMode);
            }
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[yellow]Could not load LLM config: {ex.Message}[/]");
        }
    }

    public async Task ProcessAsync(string userInput)
    {
        // Normalize: support both "command" and "/command" formats
        var cmd = userInput.TrimStart('/').TrimStart();

        if (cmd == "clear")
        {
            _agentLoop?.ClearHistory();
            AnsiConsole.MarkupLine($"[grey]{Lang.Get("history_cleared")}[/]");
            return;
        }

        if (cmd == "logout")
        {
            var onboardingPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".netbrain", "onboarding.json");
            var configPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".netbrain", "config.json");

            if (File.Exists(onboardingPath)) File.Delete(onboardingPath);
            if (File.Exists(configPath)) File.Delete(configPath);

            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("logout_done")}[/]");
            return;
        }

        if (cmd == "index")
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
                        await _vectorStore.IndexProjectAsync(_workingDirectory, new Progress<string>(msg =>
                        {
                            if (msg.StartsWith("Indexing:"))
                            {
                                var count = Interlocked.Increment(ref _indexedFileCount);
                                ctx.Status(Lang.Get("indexing_files", count));
                            }
                            if (msg.StartsWith("Indexed "))
                                _indexSummary = msg;
                        }));
                    });
                AnsiConsole.MarkupLine($"[green]✓ {Markup.Escape(_indexSummary ?? $"Indexed {_indexedFileCount} files")}[/]");
            }
            finally
            {
                _isIndexing = false;
            }
            return;
        }

        if (cmd == "stats")
        {
            var stats = ((SQLiteVectorStore)_vectorStore).GetStats();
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
            return;
        }

        if (cmd == "tools")
        {
            var table = new Table();
            table.AddColumn("Tool");
            table.AddColumn("Description");
            foreach (var tool in _tools.GetAll())
                table.AddRow($"[green]{Markup.Escape(tool.Name)}[/]", Markup.Escape(tool.Description));
            AnsiConsole.Write(table);
            return;
        }

        if (cmd == "help" || cmd == "?")
        {
            ShowHelp();
            return;
        }

        if (cmd.StartsWith("plan ") || cmd == "plan")
        {
            if (_llmConfig == null || _agentLoop == null)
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
            var llm = LLMFactory.Create(_llmConfig, _loggerFactory);
            var planLoop = new PlanningAgentLoop(
                llm, _tools, _vectorStore, _workingDirectory,
                _loggerFactory.CreateLogger<PlanningAgentLoop>(),
                strictTestMode: _strictTestMode);
            await planLoop.RunAsync(objective);
            return;
        }

        if (cmd == "kb")
        {
            var kbDir = Path.Combine(_workingDirectory, ".netbrain", "knowledge");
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
                var analyzeResult = await _tools.ExecuteAsync("analyze_project", new() { ["path"] = string.IsNullOrEmpty(arg) ? _workingDirectory : arg });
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

        var model = provider switch
        {
            "Kimi" => "kimi-latest",
            "OpenAI" => "gpt-4",
            "Claude" => "claude-sonnet-4-6",
            _ => "kimi-latest"
        };

        _llmConfig = new LLMConfig
        {
            Provider = provider,
            ApiKey = apiKey,
            Model = model
        };

        // Create LLM client
        var llm = LLMFactory.Create(_llmConfig, _loggerFactory);

        // Create AgentLoop
        _agentLoop = new AgentLoop(
            llm,
            _tools,
            _vectorStore,
            _workingDirectory,
            _loggerFactory.CreateLogger<AgentLoop>(),
            skipConfirmations: _skipConfirmations,
            strictTestMode: _strictTestMode);

        // Save config locally
        var configPath = Path.Combine(_workingDirectory, ".netbrain", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var configJson = System.Text.Json.JsonSerializer.Serialize(_llmConfig);
        await File.WriteAllTextAsync(configPath, configJson);

        // Also save as global config (so it works in empty dirs)
        var globalConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".netbrain", "config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(globalConfigPath)!);
        await File.WriteAllTextAsync(globalConfigPath, configJson);

        AnsiConsole.MarkupLine($"[green]{Lang.Get("config_done", provider)}[/]");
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
                        // Parse percentage from progress message if available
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

            // Reload with ONNX embeddings
            _embeddingDisposable?.Dispose();
            var service = new OnnxEmbeddingService(downloader.ModelPath, downloader.VocabPath);
            _embeddingDisposable = service;

            // Recreate vector store with ONNX embeddings
            var dbPath = Path.Combine(_workingDirectory, ".netbrain", "vectors.db");
            var newStore = new SQLiteVectorStore(dbPath, service);
            await newStore.InitializeAsync();

            // Re-index with semantic embeddings
            await newStore.IndexProjectAsync(_workingDirectory, new Progress<string>(msg =>
                AnsiConsole.MarkupLine($"[dim]{Markup.Escape(msg)}[/]")));

            // Update field via reflection (IVectorStore is readonly)
            var field = typeof(InteractiveAgent).GetField("_vectorStore",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            field?.SetValue(this, newStore);

            // Update tools that depend on vector store
            _tools.Register(new SemanticSearchTool(newStore, _loggerFactory.CreateLogger<SemanticSearchTool>()));
            _tools.Register(new ReindexProjectTool((SQLiteVectorStore)newStore, _workingDirectory));
            _tools.Register(new GetIndexStatsTool((SQLiteVectorStore)newStore));

            // Recreate agent loop with new store
            if (_llmConfig != null && _agentLoop != null)
            {
                var llm = LLMFactory.Create(_llmConfig, _loggerFactory);
                _agentLoop = new AgentLoop(llm, _tools, newStore, _workingDirectory,
                    _loggerFactory.CreateLogger<AgentLoop>(),
                    skipConfirmations: _skipConfirmations,
                    strictTestMode: _strictTestMode);
            }

            AnsiConsole.MarkupLine($"[green]{Lang.Get("model_active")}[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]{Lang.Get("model_download_fail", Markup.Escape(ex.Message))}[/]");
            AnsiConsole.MarkupLine("[dim]Check your internet connection and try again.[/]");
        }
    }

    private async Task ProcessLegacyAsync(string userInput)
    {
        // Without LLM, try to handle as a slash command anyway
        await HandleSlashCommand(userInput.TrimStart());
    }

    public async Task WaitForIndexingAsync()
    {
        if (_backgroundIndexTask != null)
            await _backgroundIndexTask;
    }

    public async Task RunAutoAsync(string goal)
    {
        if (_agentLoop == null)
        {
            AnsiConsole.MarkupLine($"[red]{Lang.Get("llm_not_configured_auto")}[/]");
            return;
        }

        // --auto now simply delegates to the unified AgentLoop
        // The enhanced system prompt makes it work autonomously
        await _agentLoop.RunAsync(goal);
    }

    private string? FindCsproj()
    {
        return Directory.GetFiles(_workingDirectory, "*.csproj", SearchOption.TopDirectoryOnly).FirstOrDefault()
            ?? Directory.GetFiles(_workingDirectory, "*.csproj", SearchOption.AllDirectories).FirstOrDefault();
    }
}
