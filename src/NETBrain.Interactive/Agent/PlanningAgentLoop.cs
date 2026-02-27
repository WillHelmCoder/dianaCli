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
    private readonly SystemPromptBuilder _promptBuilder;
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
        _promptBuilder = new SystemPromptBuilder(workingDirectory, strictTestMode);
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
        await VerifyBuildAsync();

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

        var planPrompt = $"Create an implementation plan for this objective:\n\n" +
            $"OBJECTIVE: {objective}\n\n" +
            $"{contextBuilder}\n\n" +
            "Respond with a numbered plan. For each step:\n" +
            "1. What to do (read/create/modify/build)\n" +
            "2. Which file\n" +
            "3. Brief description\n\n" +
            "Example:\n" +
            "1. READ src/Models/User.cs - Understand existing User entity\n" +
            "2. CREATE src/Models/Order.cs - New Order entity with UserId FK\n" +
            "3. MODIFY src/Data/AppDbContext.cs - Add DbSet<Order>\n" +
            "4. BUILD - Verify compilation\n\n" +
            "Be specific about paths. Follow existing conventions.";

        var request = new ChatRequest
        {
            SystemPrompt = _promptBuilder.BuildPlanningPrompt(),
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

        var plan = new ProjectPlan
        {
            Objective = objective,
            Description = response.Content ?? ""
        };

        _history.Add(new Message { Role = "assistant", Content = $"Plan:\n{response.Content}" });

        return plan;
    }

    private async Task ExecuteWithAgentLoopAsync(
        string objective,
        ProjectAnalysis analysis,
        ProjectPlan plan)
    {
        var systemPrompt = _promptBuilder.BuildExecutionPrompt(analysis.GetSummary(), plan.Description);

        _history.Add(new Message
        {
            Role = "user",
            Content = $"Execute the plan above. Objective: {objective}\n\nStart with step 1. Use tools to read, create, and modify files. Build after making changes."
        });

        var availableTools = ToolDefinitionFactory.GetAllTools().ToList();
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
                if (!await HandleToolCallsAsync(response))
                    break;
                continue;
            }

            // Final response (no tool calls)
            DisplayFinalResponse(response.Content);
            _history.Add(new Message { Role = "assistant", Content = response.Content ?? "" });
            break;
        }

        if (iteration >= MaxExecutionTurns)
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("max_execution_turns")}[/]");
    }

    private async Task<bool> HandleToolCallsAsync(ChatResponse response)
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
            foreach (var tc in response.ToolCalls!)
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
            return true;
        }

        _history.Add(new Message
        {
            Role = "assistant",
            Content = response.Content ?? "",
            ToolCalls = response.ToolCalls
        });

        foreach (var tc in response.ToolCalls!)
        {
            var displayArg = DianaConsole.GetToolDisplayArg(tc);
            var sw = System.Diagnostics.Stopwatch.StartNew();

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

        return true;
    }

    private void DisplayFinalResponse(string? content)
    {
        DianaConsole.ResponseHeader();
        var prevColor = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkCyan;
        Console.WriteLine(content);
        Console.ForegroundColor = prevColor;
    }

    private async Task VerifyBuildAsync()
    {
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
}
