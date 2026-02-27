using System.Text;
using NETBrain.Core.Protocol;
using NETBrain.Interactive.Localization;
using NETBrain.LLM;
using NETBrain.VectorDB;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace NETBrain.Interactive.Agent;

public class AgentLoop
{
    private readonly ILLMClient _llm;
    private readonly ToolRegistry _tools;
    private readonly IVectorStore _vectorStore;
    private readonly string _workingDirectory;
    private readonly ILogger<AgentLoop> _logger;
    private readonly List<Message> _conversationHistory;
    private readonly int _maxTokens;
    private readonly int _maxIterations;
    private readonly string? _systemPromptOverride;

    // Read-only tools that can safely run in parallel
    private static readonly HashSet<string> ParallelSafeTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_file", "list_directory", "search_code", "search_knowledge", "analyze_project", "get_index_stats",
        "git_status", "git_diff", "dotnet_test",
        "web_search", "web_fetch"
    };

    // Tools that modify the filesystem or run commands — require user confirmation
    private static readonly HashSet<string> ConfirmableTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "write_file", "edit_file", "insert_at_line", "find_and_replace",
        "delete_lines", "append_to_file", "run_command", "git_commit"
    };

    private bool _skipConfirmations;
    private readonly bool _strictTestMode;

    public AgentLoop(
        ILLMClient llm,
        ToolRegistry tools,
        IVectorStore vectorStore,
        string workingDirectory,
        ILogger<AgentLoop> logger,
        int maxTokens = 8192,
        int maxIterations = 30,
        string? systemPromptOverride = null,
        bool skipConfirmations = false,
        bool strictTestMode = false)
    {
        _llm = llm;
        _tools = tools;
        _vectorStore = vectorStore;
        _workingDirectory = workingDirectory;
        _logger = logger;
        _conversationHistory = new List<Message>();
        _maxTokens = maxTokens;
        _maxIterations = maxIterations;
        _systemPromptOverride = systemPromptOverride;
        _skipConfirmations = skipConfirmations;
        _strictTestMode = strictTestMode;
    }

    public async Task RunAsync(string userInput)
    {
        // Search VectorDB for relevant context
        var relevantCode = await _vectorStore.SearchAsync(userInput, 3);
        var context = BuildContext(relevantCode);

        var systemPrompt = BuildSystemPrompt();

        // Add user message with context
        _conversationHistory.Add(new Message
        {
            Role = "user",
            Content = string.IsNullOrEmpty(context)
                ? userInput
                : $"Context from project:\n{context}\n\nUser request: {userInput}"
        });

        var availableTools = GetToolDefinitions();
        var iteration = 0;

        // Limit: truncate tool result content to avoid exceeding token limits
        const int MaxToolResultLength = 6000;
        // Approximate char budget for the full conversation (1 token ≈ 4 chars)
        // claude-sonnet-4-6 has 200k input, but we stay well under to leave room
        const int MaxConversationChars = 300_000;

        while (iteration < _maxIterations)
        {
            iteration++;
            DianaConsole.TurnHeader(iteration, _maxIterations);

            // Compress old messages if conversation is getting too large
            CompressHistory(MaxConversationChars);

            var request = new ChatRequest
            {
                SystemPrompt = systemPrompt,
                Messages = _conversationHistory.ToList(),
                Temperature = 0.3f,
                MaxTokens = _maxTokens
            };

            // LLM call with retry (up to 3 attempts with exponential backoff)
            ChatResponse response;
            const int maxRetries = 3;
            var retryOk = false;
            response = new ChatResponse { IsError = true, ErrorMessage = "No attempts made" };

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    response = await DianaConsole.WithThinkingAsync(
                        () => _llm.ChatWithToolsAsync(request, availableTools));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "LLM call exception on turn {Turn}, attempt {Attempt}", iteration, attempt);
                    response = new ChatResponse { IsError = true, ErrorMessage = ex.Message };
                }

                if (!response.IsError)
                {
                    retryOk = true;
                    break;
                }

                if (attempt < maxRetries)
                {
                    var waitSec = attempt * 2; // 2s, 4s
                    AnsiConsole.MarkupLine($"[yellow]LLM error, retrying in {waitSec}s (attempt {attempt}/{maxRetries})...[/]");
                    AnsiConsole.MarkupLine($"[dim]  {Markup.Escape(response.ErrorMessage ?? "Unknown error")}[/]");
                    await Task.Delay(waitSec * 1000);

                    // On retry, try compressing history more aggressively
                    if (attempt == 2)
                        CompressHistory(MaxConversationChars / 2);
                }
            }

            if (!retryOk)
            {
                AnsiConsole.MarkupLine($"[red]LLM failed after {maxRetries} attempts: {Markup.Escape(response.ErrorMessage ?? "Unknown error")}[/]");
                break;
            }

            // If LLM wants to use tools, execute them and loop back
            if (response.ToolCalls?.Any() == true)
            {
                // Detect truncated tool calls (Claude hit max_tokens mid-generation)
                if (response.StopReason == "max_tokens")
                {
                    AnsiConsole.MarkupLine("[yellow]Response was truncated (max_tokens). Tool calls may be incomplete — retrying with hint...[/]");

                    // Add the assistant message WITH the tool calls so the API sees them
                    _conversationHistory.Add(new Message
                    {
                        Role = "assistant",
                        Content = response.Content ?? "",
                        ToolCalls = response.ToolCalls
                    });

                    // Add dummy tool_results for each truncated tool call (API requires them)
                    foreach (var tc in response.ToolCalls)
                    {
                        _conversationHistory.Add(new Message
                        {
                            Role = "tool",
                            ToolCallId = tc.Id,
                            Name = tc.Name,
                            Content = "ERROR: Tool call was truncated (max_tokens) and could not be executed."
                        });
                    }

                    _conversationHistory.Add(new Message
                    {
                        Role = "user",
                        Content = "Your previous response was truncated (max_tokens). The tool calls were incomplete and could not be executed. " +
                                  "Please retry but write smaller files — split large files into multiple write_file calls, or use a simpler implementation first."
                    });
                    continue;
                }

                // Add assistant message WITH tool calls (required by OpenAI format)
                _conversationHistory.Add(new Message
                {
                    Role = "assistant",
                    Content = response.Content ?? "",
                    ToolCalls = response.ToolCalls
                });

                // Split into parallel-safe (reads) and sequential (writes)
                var parallelCalls = response.ToolCalls.Where(tc => ParallelSafeTools.Contains(tc.Name)).ToList();
                var sequentialCalls = response.ToolCalls.Where(tc => !ParallelSafeTools.Contains(tc.Name)).ToList();

                // Execute reads in parallel
                if (parallelCalls.Count > 1)
                {
                    var tasks = parallelCalls.Select(async tc =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var r = await SafeExecuteToolAsync(tc.Name, tc.Arguments);
                        sw.Stop();
                        return (tc, r, sw.ElapsedMilliseconds);
                    });

                    var results = await Task.WhenAll(tasks);
                    foreach (var (tc, r, ms) in results)
                    {
                        DianaConsole.ToolResult(tc.Name, DianaConsole.GetToolDisplayArg(tc), r.Success, r.Error, ms);
                        _conversationHistory.Add(new Message
                        {
                            Role = "tool", ToolCallId = tc.Id,
                            Name = tc.Name, Content = FormatToolContent(r, MaxToolResultLength)
                        });
                    }
                }
                else
                {
                    foreach (var tc in parallelCalls)
                    {
                        var displayArg = DianaConsole.GetToolDisplayArg(tc);
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var r = await SafeExecuteToolAsync(tc.Name, tc.Arguments);
                        sw.Stop();
                        DianaConsole.ToolResult(tc.Name, displayArg, r.Success, r.Error, sw.ElapsedMilliseconds);
                        _conversationHistory.Add(new Message
                        {
                            Role = "tool", ToolCallId = tc.Id,
                            Name = tc.Name, Content = FormatToolContent(r, MaxToolResultLength)
                        });
                    }
                }

                // Execute writes sequentially (order matters), with confirmation
                foreach (var tc in sequentialCalls)
                {
                    // Confirmation gate for dangerous tools
                    if (ConfirmableTools.Contains(tc.Name) && !_skipConfirmations)
                    {
                        var confirm = DianaConsole.ConfirmToolExecution(tc);
                        if (confirm == ConfirmResult.No)
                        {
                            _conversationHistory.Add(new Message
                            {
                                Role = "tool", ToolCallId = tc.Id,
                                Name = tc.Name, Content = "User rejected this operation."
                            });
                            continue;
                        }
                        if (confirm == ConfirmResult.All)
                            _skipConfirmations = true;
                    }

                    var displayArg = DianaConsole.GetToolDisplayArg(tc);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var r = await SafeExecuteToolAsync(tc.Name, tc.Arguments);
                    sw.Stop();
                    DianaConsole.ToolResult(tc.Name, displayArg, r.Success, r.Error, sw.ElapsedMilliseconds);
                    _conversationHistory.Add(new Message
                    {
                        Role = "tool", ToolCallId = tc.Id,
                        Name = tc.Name, Content = FormatToolContent(r, MaxToolResultLength)
                    });
                }

                // Continue loop - LLM will see the results and decide next step
                continue;
            }

            // No tool calls = final response → stream it
            DianaConsole.ResponseHeader();
            var finalContent = await StreamFinalResponseAsync(request);
            _conversationHistory.Add(new Message
            {
                Role = "assistant",
                Content = finalContent
            });

            break;
        }

        if (iteration >= _maxIterations)
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("max_iterations")}[/]");

        DianaConsole.Separator();
    }

    /// <summary>
    /// Streams the final LLM response token-by-token to the console.
    /// Falls back to non-streaming if an error occurs.
    /// </summary>
    private async Task<string> StreamFinalResponseAsync(ChatRequest request)
    {
        var fullResponse = new StringBuilder();
        var firstToken = true;
        var clearThinking = DianaConsole.InlineThinking();

        try
        {
            var prevColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkCyan;

            await foreach (var token in _llm.ChatStreamAsync(request))
            {
                if (token.IsComplete)
                {
                    Console.ForegroundColor = prevColor;
                    Console.WriteLine();
                    if (token.Usage != null)
                        DianaConsole.TokenCount(token.Usage.TotalTokens);
                    break;
                }

                if (firstToken)
                {
                    clearThinking();
                    firstToken = false;
                }

                Console.Write(token.Content);
                fullResponse.Append(token.Content);
            }

            Console.ForegroundColor = prevColor;
            if (firstToken) clearThinking(); // no tokens received
            Console.WriteLine();
        }
        catch (Exception ex)
        {
            clearThinking();
            _logger.LogWarning(ex, Lang.Get("streaming_fallback"));
            var fallback = await _llm.ChatAsync(request);
            fullResponse.Clear();
            fullResponse.Append(fallback.Content);
            var prevColor = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.WriteLine(fallback.Content);
            Console.ForegroundColor = prevColor;
            if (fallback.Usage.TotalTokens > 0)
                DianaConsole.TokenCount(fallback.Usage.TotalTokens);
        }

        return fullResponse.ToString();
    }

    public void ClearHistory() => _conversationHistory.Clear();

    /// <summary>
    /// Compresses the conversation history when it exceeds the char budget.
    /// Strategy: keep the first user message and the last N messages intact.
    /// Older tool results get replaced with short summaries (the LLM already processed them).
    /// </summary>
    private void CompressHistory(int maxChars)
    {
        var totalChars = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));
        if (totalChars <= maxChars) return;

        _logger.LogDebug("Compressing history: {TotalChars} chars > {MaxChars} limit", totalChars, maxChars);

        // Keep the last 6 messages intact (current working context)
        // Compress everything older by shrinking tool results and assistant content
        var keepRecentCount = Math.Min(6, _conversationHistory.Count);
        var compressUpTo = _conversationHistory.Count - keepRecentCount;

        for (int i = 0; i < compressUpTo; i++)
        {
            var msg = _conversationHistory[i];

            if (msg.Role == "tool" && msg.Content?.Length > 200)
            {
                // Replace old tool results with a short summary
                var toolName = msg.Name ?? "tool";
                var firstLine = msg.Content.Split('\n', 2)[0];
                var preview = firstLine.Length > 150 ? firstLine[..150] + "..." : firstLine;
                msg.Content = $"[{toolName} result: {msg.Content.Length} chars] {preview}";
            }
            else if (msg.Role == "assistant" && msg.Content?.Length > 500)
            {
                // Trim verbose assistant messages from earlier turns
                msg.Content = msg.Content[..500] + "\n... [earlier response trimmed]";
            }
        }

        var newTotal = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));
        _logger.LogDebug("History compressed: {OldChars} → {NewChars} chars", totalChars, newTotal);
    }

    /// <summary>Truncates tool result content to stay within token limits.</summary>
    private static string TruncateToolResult(string content, int maxLength)
    {
        if (string.IsNullOrEmpty(content) || content.Length <= maxLength) return content;
        return content[..maxLength] + $"\n... [truncated, {content.Length - maxLength} chars omitted]";
    }

    private static string FormatToolContent(ToolResult r, int maxLength)
    {
        var raw = r.Success ? r.Content : $"ERROR: {r.Error ?? ""}\n{r.Content ?? ""}".Trim();
        return TruncateToolResult(raw, maxLength);
    }

    /// <summary>
    /// Executes a tool safely, catching any exceptions and returning them as error ToolResults.
    /// This prevents crashes like KeyNotFoundException from bubbling up.
    /// </summary>
    private async Task<ToolResult> SafeExecuteToolAsync(string name, Dictionary<string, object> arguments)
    {
        try
        {
            return await _tools.ExecuteAsync(name, arguments);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tool {Tool} threw: {Message}", name, ex.Message);
            return new ToolResult { Success = false, Error = $"Tool error: {ex.Message}" };
        }
    }

    private string BuildContext(List<CodeSearchResult> results)
    {
        if (!results.Any()) return "";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Relevant code from the project:");
        foreach (var result in results)
        {
            sb.AppendLine($"\n--- {result.FilePath} ---");
            sb.AppendLine(result.Content.Length > 500 ? result.Content[..500] + "..." : result.Content);
        }
        return sb.ToString();
    }

    private string BuildSystemPrompt()
    {
        if (_systemPromptOverride != null)
            return _systemPromptOverride;

        var prompt = @"You are Diana, an expert .NET development agent. You have full access to read, write, edit, build, and run code.
Base directory: " + _workingDirectory + @"

BEHAVIOR — DECIDE AUTOMATICALLY:
You must decide what to do based on the user's message. No separate modes. You are autonomous.

• QUESTION or CONVERSATION (""what does X do?"", ""explain this"", ""how do I...""):
  → Answer directly. Use search_code or read_file only if you need context. Keep it concise.

• TASK or IMPLEMENTATION (""create..."", ""add..."", ""fix..."", ""implement..."", ""build..."", ""refactor...""):
  → Work autonomously through these phases:
  1. EXPLORE: Use list_directory, read_file, search_code, analyze_project to understand the current state
  2. PLAN: Think step by step. Tell the user your plan briefly before executing.
  3. EXECUTE: Use tools to create/modify files one step at a time. Read before editing. Build incrementally.
  4. VERIFY: Run dotnet_build at the end to confirm everything compiles. Fix any errors and rebuild.

KEY CAPABILITIES:
- Create new projects (run_command: dotnet new blazor/webapi/maui/console/etc.)
- Read, write, and surgically edit code files
- Build projects (dotnet_build)
- Run tests with structured results (dotnet_test)
- Run ANY command (run_command): dotnet run, dotnet ef, npm, git, etc.
- Search code semantically (search_code)
- Search knowledge base for best practices (search_knowledge)
- Git operations: check status (git_status), view diffs (git_diff), commit changes (git_commit)
- Web access: search the web (web_search), fetch and read web pages (web_fetch)

CREATING NEW PROJECTS:
If the directory is empty or the user asks to create a new project:
1. Use run_command with 'dotnet new <template> -n <Name>'. Common templates (.NET 8):
   - blazor (Blazor Web App), blazorwasm (Blazor WASM standalone)
   - webapi (ASP.NET Web API), webapp (Razor Pages), mvc
   - maui (MAUI app), maui-blazor (MAUI Blazor Hybrid)
   - console, classlib, worker
2. Use list_directory to see the scaffold
3. Read key files, then modify/add as needed
4. Build to verify

RULES:
1. ALWAYS read a file before editing it.
2. Prefer surgical edits (edit_file) over full rewrites (write_file).
3. ALWAYS run dotnet_build after creating or modifying code files. If it fails, fix errors and rebuild.
4. Use dotnet_test (not run_command) when running tests — it gives structured pass/fail results.
5. For long-running commands (dotnet run, npm start), they timeout after 120s.
6. When the user asks to 'run' something, use run_command — don't tell them to do it manually.
7. After creating/editing many files (5+), use reindex_project.

Be concise. Respond in the same language the user uses.";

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

    private List<ToolDefinition> GetToolDefinitions()
    {
        return new List<ToolDefinition>
        {
            MakeTool("analyze_project", "Analyze the .NET project structure",
                ("path", "string", "Path to the project directory")),
            MakeTool("dotnet_build", "Build the .NET project",
                ("path", "string", "Path to .csproj or .sln"),
                ("configuration", "string", "Debug or Release")),
            MakeTool("generate_code", "Generate C# code (class, interface, controller, record)",
                ("template", "string", "class, interface, controller, or record"),
                ("name", "string", "Name of the type"),
                ("namespace", "string", "Namespace for the generated code")),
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
            MakeTool("search_knowledge", "Search the knowledge base for best practices, patterns, and common errors",
                ("query", "string", "What to search for"),
                ("topK", "integer", "Number of results")),
            MakeTool("run_command", "Execute a shell command in the project directory. Use for: dotnet run, dotnet test, dotnet ef, nuget, npm, git, or any CLI tool.",
                ("command", "string", "The command to execute (e.g., 'dotnet run --project Demo.Api', 'dotnet test', 'git status')"),
                ("working_directory", "string", "Optional subdirectory to run in (relative to project root)")),
            MakeTool("reindex_project", "Re-index the project for semantic search after making changes",
                ("force", "boolean", "If true, full reindex. If false (default), only changed files.")),
            MakeTool("get_index_stats", "Get search index statistics (chunk count, file count, last update, embedding type)"),
            MakeTool("git_status", "Get current git status (branch, modified/staged/untracked files)"),
            MakeTool("git_diff", "Show git diff of changes",
                ("path", "string", "Optional file path to diff"),
                ("staged", "boolean", "If true, show staged changes (--staged). Default: false")),
            MakeTool("git_commit", "Stage and commit changes to git",
                ("message", "string", "Commit message"),
                ("files", "string", "Comma-separated list of files to stage. If omitted, stages all changes (git add -A)")),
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
                Properties = props.ToDictionary(p => p.name, p => new ToolProperty { Type = p.type, Description = p.desc }),
                Required = props.Where(p => p.name is "path" or "query" or "template" or "name" or "old_content" or "new_content" or "search" or "replace" or "content" or "command" or "message" or "url").Select(p => p.name).ToList()
            }
        };
    }
}
