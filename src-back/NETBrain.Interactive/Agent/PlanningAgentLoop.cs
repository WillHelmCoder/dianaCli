using System.Text;
using NETBrain.Core.Planning;
using NETBrain.Core.Protocol;
using NETBrain.Interactive.Localization;
using NETBrain.LLM;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace NETBrain.Interactive.Agent;

/// <summary>
/// Enhanced agent loop that explores the project, creates a plan, then executes with retry.
/// Phases: EXPLORE -> PLAN -> EXECUTE -> VERIFY
/// </summary>
public class PlanningAgentLoop
{
    private readonly ILLMClient _llm;
    private readonly ToolRegistry _tools;
    private readonly IVectorStore _vectorStore;
    private readonly RobustToolExecutor _executor;
    private readonly ProjectExplorer _explorer;
    private readonly string _workingDirectory;
    private readonly ILogger<PlanningAgentLoop> _logger;
    private readonly bool _strictTestMode;
    private readonly List<Message> _history = new();
    private const int MaxExecutionTurns = 25;

    public PlanningAgentLoop(
        ILLMClient llm,
        ToolRegistry tools,
        IVectorStore vectorStore,
        string workingDirectory,
        ILogger<PlanningAgentLoop> logger,
        bool strictTestMode = false)
    {
        _llm = llm;
        _tools = tools;
        _vectorStore = vectorStore;
        _workingDirectory = workingDirectory;
        _logger = logger;
        _strictTestMode = strictTestMode;
        _executor = new RobustToolExecutor(tools);
        _explorer = new ProjectExplorer(workingDirectory);
    }

    /// <summary>
    /// Run the planning agent: explore, plan, execute, verify.
    /// </summary>
    public async Task RunAsync(string objective)
    {
        // PHASE 1: EXPLORE
        AnsiConsole.MarkupLine($"[blue bold]{Lang.Get("phase_explore")}[/]");
        var analysis = _explorer.Explore();
        AnsiConsole.MarkupLine($"[dim]{Markup.Escape(analysis.GetSummary())}[/]");

        // Semantic search for relevant context
        var relevantCode = await _vectorStore.SearchAsync(objective, 5);

        // PHASE 2: PLAN (LLM creates the plan using project context)
        AnsiConsole.MarkupLine($"\n[blue bold]{Lang.Get("phase_plan")}[/]");
        var plan = await CreatePlanAsync(objective, analysis, relevantCode);

        if (plan == null)
        {
            AnsiConsole.MarkupLine($"[red]{Lang.Get("plan_failed")}[/]");
            return;
        }

        DisplayPlan(plan);

        // PHASE 3: EXECUTE (tool-calling loop with retry)
        AnsiConsole.MarkupLine($"\n[blue bold]{Lang.Get("phase_execute")}[/]");
        await ExecuteWithAgentLoopAsync(objective, analysis, plan);

        // PHASE 4: VERIFY (build)
        AnsiConsole.MarkupLine($"\n[blue bold]{Lang.Get("phase_verify")}[/]");
        var csproj = Directory.GetFiles(_workingDirectory, "*.csproj", SearchOption.AllDirectories).FirstOrDefault()
            ?? Directory.GetFiles(_workingDirectory, "*.sln", SearchOption.TopDirectoryOnly).FirstOrDefault();

        if (csproj != null)
        {
            var buildResult = await _executor.ExecuteWithRetryAsync("dotnet_build",
                new Dictionary<string, object> { ["path"] = csproj });

            if (buildResult.Success)
                AnsiConsole.MarkupLine($"[green]{Lang.Get("build_successful")}[/]");
            else
                AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(Lang.Get("build_issues", buildResult.Error ?? buildResult.Content))}[/]");
        }
        else
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("no_csproj_verify")}[/]");
        }

        DianaConsole.Separator();
    }

    private async Task<ProjectPlan?> CreatePlanAsync(
        string objective,
        ProjectAnalysis analysis,
        List<CodeSearchResult> relevantCode)
    {
        var contextBuilder = new StringBuilder();
        contextBuilder.AppendLine("PROJECT STRUCTURE:");
        contextBuilder.AppendLine(analysis.GetSummary());

        if (relevantCode.Count > 0)
        {
            contextBuilder.AppendLine("\nRELEVANT CODE:");
            foreach (var code in relevantCode.Take(3))
            {
                contextBuilder.AppendLine($"\n--- {code.FilePath} ---");
                var preview = code.Content.Length > 300 ? code.Content[..300] + "..." : code.Content;
                contextBuilder.AppendLine(preview);
            }
        }

        var planPrompt = $@"Create an implementation plan for this objective:

OBJECTIVE: {objective}

{contextBuilder}

Respond with a numbered plan. For each step:
1. What to do (read/create/modify/build)
2. Which file
3. Brief description

Example:
1. READ src/Models/User.cs - Understand existing User entity
2. CREATE src/Models/Order.cs - New Order entity with UserId FK
3. MODIFY src/Data/AppDbContext.cs - Add DbSet<Order>
4. BUILD - Verify compilation

Be specific about paths. Follow existing conventions.";

        var request = new ChatRequest
        {
            SystemPrompt = BuildPlanningPrompt(),
            Messages = new List<Message>
            {
                new() { Role = "user", Content = planPrompt }
            },
            Temperature = 0.3f,
            MaxTokens = 4000
        };

        var response = await DianaConsole.WithThinkingAsync(
            () => _llm.ChatWithToolsAsync(request, new List<ToolDefinition>()));

        if (response.IsError)
        {
            _logger.LogError("Planning failed: {Error}", response.ErrorMessage);
            return null;
        }

        // Store plan text for execution context
        var plan = new ProjectPlan
        {
            Objective = objective,
            Description = response.Content ?? ""
        };

        // Save the plan content in history for execution phase
        _history.Add(new Message { Role = "assistant", Content = $"Plan:\n{response.Content}" });

        return plan;
    }

    private async Task ExecuteWithAgentLoopAsync(
        string objective,
        ProjectAnalysis analysis,
        ProjectPlan plan)
    {
        var systemPrompt = BuildExecutionPrompt(analysis, plan);

        _history.Add(new Message
        {
            Role = "user",
            Content = $"Execute the plan above. Objective: {objective}\n\nStart with step 1. Use tools to read, create, and modify files. Build after making changes."
        });

        var availableTools = GetToolDefinitions();
        var iteration = 0;

        while (iteration < MaxExecutionTurns)
        {
            iteration++;
            DianaConsole.TurnHeader(iteration, MaxExecutionTurns);

            var request = new ChatRequest
            {
                SystemPrompt = systemPrompt,
                Messages = _history.ToList(),
                Temperature = 0.3f,
                MaxTokens = 4096
            };

            var response = await DianaConsole.WithThinkingAsync(
                () => _llm.ChatWithToolsAsync(request, availableTools));

            if (response.IsError)
            {
                AnsiConsole.MarkupLine($"[red]{Markup.Escape(Lang.Get("llm_error", response.ErrorMessage ?? "Unknown"))}[/]");
                break;
            }

            if (response.ToolCalls?.Any() == true)
            {
                // Detect truncated tool calls (max_tokens mid-generation)
                if (response.StopReason == "max_tokens")
                {
                    AnsiConsole.MarkupLine("[yellow]Response truncated (max_tokens). Retrying...[/]");
                    _history.Add(new Message
                    {
                        Role = "assistant",
                        Content = response.Content ?? "",
                        ToolCalls = response.ToolCalls
                    });
                    foreach (var tc in response.ToolCalls)
                    {
                        _history.Add(new Message
                        {
                            Role = "tool", ToolCallId = tc.Id, Name = tc.Name,
                            Content = "ERROR: Tool call was truncated (max_tokens) and could not be executed."
                        });
                    }
                    _history.Add(new Message
                    {
                        Role = "user",
                        Content = "Your response was truncated. Please retry with smaller operations."
                    });
                    continue;
                }

                _history.Add(new Message
                {
                    Role = "assistant",
                    Content = response.Content ?? "",
                    ToolCalls = response.ToolCalls
                });

                foreach (var tc in response.ToolCalls)
                {
                    var displayArg = DianaConsole.GetToolDisplayArg(tc);
                    var sw = System.Diagnostics.Stopwatch.StartNew();

                    // Use retry for transient failures
                    var result = await _executor.ExecuteWithRetryAsync(tc.Name, tc.Arguments);
                    sw.Stop();

                    DianaConsole.ToolResult(tc.Name, displayArg, result.Success, result.Error, sw.ElapsedMilliseconds);

                    _history.Add(new Message
                    {
                        Role = "tool",
                        ToolCallId = tc.Id,
                        Name = tc.Name,
                        Content = result.Success
                            ? result.Content
                            : $"ERROR: {result.Error ?? ""}\n{result.Content ?? ""}".Trim()
                    });
                }

                continue;
            }

            // Final response (no tool calls)
            DianaConsole.ResponseHeader();
            var prevColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.WriteLine(response.Content);
            Console.ForegroundColor = prevColor;

            _history.Add(new Message { Role = "assistant", Content = response.Content ?? "" });
            break;
        }

        if (iteration >= MaxExecutionTurns)
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("max_execution_turns")}[/]");
    }

    private static void DisplayPlan(ProjectPlan plan)
    {
        var panel = new Panel(Markup.Escape(plan.Description))
        {
            Header = new PanelHeader($"[blue]{Lang.Get("plan_header")}[/]"),
            Border = BoxBorder.Rounded,
            Padding = new Padding(1, 0)
        };
        AnsiConsole.Write(panel);
    }

    private string BuildPlanningPrompt()
    {
        var prompt = $@"You are NETBrain, a .NET architect. You create precise implementation plans.
Base directory: {_workingDirectory}

When creating plans:
- If the directory is empty, start with 'dotnet new <template> -n <Name>' (.NET 8 templates: blazor, blazorwasm, webapi, webapp, mvc, maui, console, classlib)
- Be specific about file paths (use the project's actual structure)
- Follow existing conventions and patterns
- Include READ steps before MODIFY steps
- Always end with a BUILD step
- Consider dependencies between steps";

        if (_strictTestMode)
        {
            prompt += @"
- Include a TEST BASELINE step before any code modifications
- Include a TEST VERIFY step after code modifications
- Tests are contracts: if a test fails after changes, the code must be fixed, not the test";
        }

        return prompt;
    }

    private string BuildExecutionPrompt(ProjectAnalysis analysis, ProjectPlan plan)
    {
        var prompt = $@"You are NETBrain in PLANNING EXECUTION mode. Follow the plan and execute each step using tools.
Base directory: {_workingDirectory}

PROJECT: {analysis.GetSummary()}

TOOLS AVAILABLE: read_file, write_file, edit_file, insert_at_line, find_and_replace, delete_lines, list_directory, search_code, search_knowledge, dotnet_build, dotnet_test, run_command, analyze_project, reindex_project, get_index_stats, web_search, web_fetch

RULES:
1. If no project exists, use run_command with 'dotnet new <template> -n <Name>' first (blazor, webapi, maui, console, etc.)
2. ALWAYS read a file before modifying it
3. Use edit_file for small changes, write_file for new files
4. Build after creating/modifying files to catch errors early
5. If build fails, read errors, fix them, rebuild
6. Use search_knowledge to check best practices when unsure
7. Be concise - focus on actions, not explanations
8. Follow existing code style and conventions
9. Use dotnet_test (not run_command) when running tests — it gives structured pass/fail results";

        if (_strictTestMode)
        {
            prompt += @"

TESTING WORKFLOW (--Xtrict mode active):
1. BASELINE: Run dotnet_test BEFORE modifying any business logic to capture the current pass/fail state.
2. IMPLEMENT: Make your code changes.
3. VERIFY: Run dotnet_test AFTER changes to compare results.
4. If a previously passing test now fails → fix the CODE, NEVER the test.
5. NEVER modify, delete, or skip a test to make it pass.
6. Only change tests if the user EXPLICITLY says the business rule changed.
This is non-negotiable. Tests are contracts that protect business logic.";
        }

        return prompt;
    }

    private static List<ToolDefinition> GetToolDefinitions()
    {
        return new List<ToolDefinition>
        {
            MakeTool("analyze_project", "Analyze the .NET project structure",
                ("path", "string", "Path to the project directory")),
            MakeTool("dotnet_build", "Build the .NET project",
                ("path", "string", "Path to .csproj or .sln"),
                ("configuration", "string", "Debug or Release")),
            MakeTool("read_file", "Read the contents of a file",
                ("path", "string", "Path to the file")),
            MakeTool("write_file", "Create a new file with content",
                ("path", "string", "Path to the file"),
                ("content", "string", "Content to write")),
            MakeTool("edit_file", "Edit existing file by replacing specific content",
                ("path", "string", "Path to the file"),
                ("old_content", "string", "Exact text to replace"),
                ("new_content", "string", "New text to insert")),
            MakeTool("insert_at_line", "Insert content at a specific line number",
                ("path", "string", "Path to the file"),
                ("line_number", "integer", "Line number (1-based)"),
                ("content", "string", "Content to insert")),
            MakeTool("find_and_replace", "Find and replace text in a file",
                ("path", "string", "Path to the file"),
                ("search", "string", "Text or pattern to find"),
                ("replace", "string", "Replacement text"),
                ("regex", "boolean", "Use regex matching")),
            MakeTool("delete_lines", "Delete lines from a file",
                ("path", "string", "Path to the file"),
                ("start_line", "integer", "Start line number"),
                ("end_line", "integer", "End line number"),
                ("content_match", "string", "Delete lines containing this text")),
            MakeTool("list_directory", "List files and directories",
                ("path", "string", "Directory path")),
            MakeTool("search_code", "Search code semantically",
                ("query", "string", "Natural language query"),
                ("topK", "integer", "Number of results")),
            MakeTool("search_knowledge", "Search knowledge base for best practices and patterns",
                ("query", "string", "What to search for"),
                ("topK", "integer", "Number of results")),
            MakeTool("run_command", "Execute a shell command",
                ("command", "string", "The command to execute"),
                ("working_directory", "string", "Optional subdirectory")),
            MakeTool("reindex_project", "Re-index the project for semantic search",
                ("force", "boolean", "Full reindex if true")),
            MakeTool("get_index_stats", "Get search index statistics"),
            MakeTool("dotnet_test", "Run .NET tests and get structured results (passed/failed/skipped counts and failure details)",
                ("path", "string", "Path to .csproj, .sln, or test project"),
                ("configuration", "string", "Debug or Release"),
                ("filter", "string", "Test filter expression (e.g. 'FullyQualifiedName~MyTest')")),
            MakeTool("web_search", "Search the web using DuckDuckGo. Returns titles, URLs, and snippets.",
                ("query", "string", "Search query"),
                ("count", "integer", "Number of results (default 5, max 20)")),
            MakeTool("web_fetch", "Fetch a URL and extract readable text content. Strips HTML tags, scripts, and styles.",
                ("url", "string", "The URL to fetch (http or https)"),
                ("max_length", "integer", "Maximum text length to return (default 8000)")),
        };
    }

    private static ToolDefinition MakeTool(string name, string desc, params (string name, string type, string desc)[] props)
    {
        return new ToolDefinition
        {
            Name = name,
            Description = desc,
            Parameters = new ToolParameters
            {
                Properties = props.ToDictionary(
                    p => p.name,
                    p => new ToolProperty { Type = p.type, Description = p.desc }),
                Required = props
                    .Where(p => p.name is "path" or "query" or "template" or "name" or "old_content"
                        or "new_content" or "search" or "replace" or "content" or "command" or "message" or "url")
                    .Select(p => p.name).ToList()
            }
        };
    }
}
