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
    private readonly SystemPromptBuilder _promptBuilder;

    private bool _skipConfirmations;
    private readonly bool _strictTestMode;

    // --- Anti-loop: cache read-only tool calls ---
    private readonly Dictionary<string, string> _toolCallCache = new();
    private static readonly HashSet<string> CacheableTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_file", "analyze_file", "list_directory", "analyze_project", "search_code"
    };

    // --- Pinned progress: never evicted, always visible to LLM ---
    private readonly StringBuilder _progressSummary = new();
    private readonly HashSet<string> _filesExplored = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _filesWritten = new(StringComparer.OrdinalIgnoreCase);

    public AgentLoop(
        ILLMClient llm,
        ToolRegistry tools,
        IVectorStore vectorStore,
        string workingDirectory,
        ILogger<AgentLoop> logger,
        int maxTokens = 16384,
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
        _skipConfirmations = skipConfirmations;
        _strictTestMode = strictTestMode;
        _promptBuilder = new SystemPromptBuilder(workingDirectory, strictTestMode);
    }

    public async Task RunAsync(string userInput)
    {
        // Search VectorDB for relevant context
        var relevantCode = await _vectorStore.SearchAsync(userInput, 3);
        var context = BuildContext(relevantCode);

        var systemPrompt = _promptBuilder.BuildInteractivePrompt();

        // Reset per-request anti-loop state
        _toolCallCache.Clear();
        _progressSummary.Clear();
        _filesExplored.Clear();
        _filesWritten.Clear();

        // Add user message with context
        _conversationHistory.Add(new Message
        {
            Role = "user",
            Content = string.IsNullOrEmpty(context)
                ? userInput
                : $"Context from project:\n{context}\n\nUser request: {userInput}"
        });

        // Smart tool filtering: ~8 core tools instead of 22
        var wantsGit = userInput.Contains("commit", StringComparison.OrdinalIgnoreCase) ||
                       userInput.Contains("git", StringComparison.OrdinalIgnoreCase);
        var smartTools = ToolDefinitionFactory.GetSmartTools(userInput, includeGitWrite: wantsGit).ToList();
        var isExistingProject = Directory.GetFiles(_workingDirectory, "*.csproj", SearchOption.AllDirectories).Any()
                             || Directory.GetFiles(_workingDirectory, "*.sln", SearchOption.AllDirectories).Any();
        var iteration = 0;
        string? lastModel = null;

        const int MaxToolResultLength = 3000;
        const int MaxConversationChars = 300_000;

        while (iteration < _maxIterations)
        {
            iteration++;
            DianaConsole.TurnHeader(iteration, _maxIterations, lastModel);

            CompressHistory(MaxConversationChars);

            // Phase-based tools: explore-only on turn 1 for existing projects
            var availableTools = (iteration == 1 && isExistingProject)
                ? ToolDefinitionFactory.GetExploreOnlyTools().ToList()
                : smartTools;

            // Inject pinned progress into the last user message so LLM always sees it
            InjectProgressIntoLastUserMessage(iteration);

            var request = new ChatRequest
            {
                SystemPrompt = systemPrompt, // Always send — prompt caching makes this ~90% cheaper on turn 2+
                Messages = _conversationHistory.ToList(),
                Temperature = 0.3f,
                MaxTokens = _maxTokens
            };

            var response = await ExecuteWithRetryAsync(request, availableTools, iteration, MaxConversationChars);
            lastModel = response.ModelUsed;

            if (response.IsError && response.ToolCalls == null)
            {
                AnsiConsole.MarkupLine($"[red]LLM failed: {Markup.Escape(response.ErrorMessage ?? "Unknown error")}[/]");
                break;
            }

            // If LLM wants to use tools, execute them and loop back
            if (response.ToolCalls?.Any() == true)
            {
                if (await HandleToolCallsAsync(response, availableTools, MaxToolResultLength))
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
    /// Injects the pinned progress summary into the last user message.
    /// This ensures the LLM always knows what it already did, preventing loops.
    /// </summary>
    private void InjectProgressIntoLastUserMessage(int currentIteration)
    {
        // Find the last user message
        for (int i = _conversationHistory.Count - 1; i >= 0; i--)
        {
            if (_conversationHistory[i].Role == "user")
            {
                var original = _conversationHistory[i].Content ?? "";

                // Strip any previously injected progress block
                var progressStart = original.IndexOf("\n=== PROGRESS", StringComparison.Ordinal);
                if (progressStart >= 0)
                    original = original[..progressStart];

                var sb = new StringBuilder(original);

                // Append progress if we have any
                if (_progressSummary.Length > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("=== PROGRESS (already done — do NOT repeat) ===");
                    sb.Append(_progressSummary);
                    sb.AppendLine("=== END PROGRESS ===");
                }

                // Turn budget
                var remaining = _maxIterations - currentIteration;
                if (remaining <= 3)
                    sb.Append($"\n[BUDGET: {remaining} turns left — finish NOW, build and verify]");
                else if (remaining <= _maxIterations / 2)
                    sb.Append($"\n[BUDGET: {remaining} turns left — be efficient]");

                _conversationHistory[i].Content = sb.ToString();
                break;
            }
        }
    }

    /// <summary>
    /// Executes LLM call with retry logic (up to 3 attempts with exponential backoff).
    /// </summary>
    private async Task<ChatResponse> ExecuteWithRetryAsync(ChatRequest request, List<ToolDefinition> tools, int turn, int maxConversationChars)
    {
        const int maxRetries = 3;
        ChatResponse? lastResponse = null;

        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                lastResponse = await DianaConsole.WithThinkingAsync(
                    () => _llm.ChatWithToolsAsync(request, tools));

                if (!lastResponse.IsError)
                    return lastResponse;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LLM call exception on turn {Turn}, attempt {Attempt}", turn, attempt);
                lastResponse = new ChatResponse { IsError = true, ErrorMessage = ex.Message };
            }

            if (attempt < maxRetries)
            {
                var waitSec = attempt * 2;
                AnsiConsole.MarkupLine($"[yellow]LLM error, retrying in {waitSec}s (attempt {attempt}/{maxRetries})...[/]");
                AnsiConsole.MarkupLine($"[dim]  {Markup.Escape(lastResponse.ErrorMessage ?? "Unknown error")}[/]");
                await Task.Delay(waitSec * 1000);

                if (attempt == 2)
                    CompressHistory(maxConversationChars / 2);
            }
        }

        return lastResponse ?? new ChatResponse { IsError = true, ErrorMessage = "No attempts made" };
    }

    /// <summary>
    /// Handles tool calls from the LLM, including parallel execution and confirmation gates.
    /// Returns true if the loop should continue, false if we should break.
    /// </summary>
    private async Task<bool> HandleToolCallsAsync(ChatResponse response, List<ToolDefinition> tools, int maxToolResultLength)
    {
        // Detect truncated tool calls (Claude hit max_tokens mid-generation)
        if (response.StopReason == "max_tokens")
        {
            AnsiConsole.MarkupLine("[yellow]Response was truncated (max_tokens). Tool calls may be incomplete — retrying with hint...[/]");

            _conversationHistory.Add(new Message
            {
                Role = "assistant",
                Content = response.Content ?? "",
                ToolCalls = response.ToolCalls
            });

            foreach (var tc in response.ToolCalls!)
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
            return true;
        }

        // Add assistant message WITH tool calls (required by OpenAI format)
        _conversationHistory.Add(new Message
        {
            Role = "assistant",
            Content = response.Content ?? "",
            ToolCalls = response.ToolCalls
        });

        ToolResultRenderer.RenderLLMCommentary(response.Content);

        var parallelSafeTools = ToolDefinitionFactory.GetParallelSafeTools();
        var confirmableTools = ToolDefinitionFactory.GetConfirmableTools();

        // Split into parallel-safe (reads) and sequential (writes)
        var parallelCalls = response.ToolCalls!.Where(tc => parallelSafeTools.Contains(tc.Name)).ToList();
        var sequentialCalls = response.ToolCalls!.Where(tc => !parallelSafeTools.Contains(tc.Name)).ToList();

        // Execute reads in parallel
        await ExecuteParallelToolCallsAsync(parallelCalls, maxToolResultLength);

        // Execute writes sequentially (order matters), with confirmation
        await ExecuteSequentialToolCallsAsync(sequentialCalls, confirmableTools, maxToolResultLength);

        return true;
    }

    private async Task ExecuteParallelToolCallsAsync(List<ToolCall> toolCalls, int maxToolResultLength)
    {
        if (toolCalls.Count <= 1)
        {
            foreach (var tc in toolCalls)
                await ExecuteSingleToolCallAsync(tc, maxToolResultLength);
            return;
        }

        var tasks = toolCalls.Select(async tc =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (r, wasCached) = await ExecuteWithCacheAsync(tc);
            sw.Stop();
            return (tc, r, sw.ElapsedMilliseconds, wasCached);
        });

        var results = await Task.WhenAll(tasks);
        foreach (var (tc, r, ms, wasCached) in results)
        {
            var label = wasCached ? DianaConsole.GetToolDisplayArg(tc) + " [CACHED]" : DianaConsole.GetToolDisplayArg(tc);
            DianaConsole.ToolResult(tc.Name, label, r.Success, r.Error, wasCached ? 0 : ms);
            if (!wasCached) ToolResultRenderer.RenderDetail(tc, r);

            TrackProgress(tc, r);

            _conversationHistory.Add(new Message
            {
                Role = "tool",
                ToolCallId = tc.Id,
                Name = tc.Name,
                Content = FormatToolContent(r, maxToolResultLength)
            });
        }
    }

    private async Task ExecuteSequentialToolCallsAsync(List<ToolCall> toolCalls, IReadOnlySet<string> confirmableTools, int maxToolResultLength)
    {
        foreach (var tc in toolCalls)
        {
            if (confirmableTools.Contains(tc.Name) && !_skipConfirmations)
            {
                var confirm = DianaConsole.ConfirmToolExecution(tc);
                if (confirm == ConfirmResult.No)
                {
                    _conversationHistory.Add(new Message
                    {
                        Role = "tool",
                        ToolCallId = tc.Id,
                        Name = tc.Name,
                        Content = "User rejected this operation."
                    });
                    continue;
                }
                if (confirm == ConfirmResult.All)
                    _skipConfirmations = true;
            }

            await ExecuteSingleToolCallAsync(tc, maxToolResultLength);
        }
    }

    private async Task ExecuteSingleToolCallAsync(ToolCall tc, int maxToolResultLength)
    {
        var displayArg = DianaConsole.GetToolDisplayArg(tc);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (r, wasCached) = await ExecuteWithCacheAsync(tc);
        sw.Stop();

        var label = wasCached ? displayArg + " [CACHED]" : displayArg;
        DianaConsole.ToolResult(tc.Name, label, r.Success, r.Error, wasCached ? 0 : sw.ElapsedMilliseconds);
        if (!wasCached) ToolResultRenderer.RenderDetail(tc, r);

        TrackProgress(tc, r);

        _conversationHistory.Add(new Message
        {
            Role = "tool",
            ToolCallId = tc.Id,
            Name = tc.Name,
            Content = FormatToolContent(r, maxToolResultLength)
        });
    }

    /// <summary>
    /// Execute with cache for read-only tools. Returns cached result if same call was made before.
    /// This is the primary anti-loop mechanism.
    /// </summary>
    private async Task<(ToolResult result, bool wasCached)> ExecuteWithCacheAsync(ToolCall tc)
    {
        if (!CacheableTools.Contains(tc.Name))
            return (await SafeExecuteToolAsync(tc.Name, tc.Arguments), false);

        var cacheKey = BuildCacheKey(tc.Name, tc.Arguments);

        if (_toolCallCache.TryGetValue(cacheKey, out var cached))
        {
            _logger.LogInformation("Cache hit: {Tool} — skipping duplicate call", tc.Name);
            return (new ToolResult
            {
                Success = true,
                Content = $"[CACHED — already called. DO NOT call again. Proceed to write/edit code.]\n{cached}"
            }, true);
        }

        var result = await SafeExecuteToolAsync(tc.Name, tc.Arguments);
        if (result.Success && !string.IsNullOrEmpty(result.Content))
            _toolCallCache[cacheKey] = result.Content;

        return (result, false);
    }

    private static string BuildCacheKey(string toolName, Dictionary<string, object> args)
    {
        var sb = new StringBuilder(toolName);
        foreach (var kvp in args.OrderBy(k => k.Key))
            sb.Append('|').Append(kvp.Key).Append('=').Append(kvp.Value);
        return sb.ToString();
    }

    /// <summary>
    /// Track what tools have done for the pinned progress summary.
    /// </summary>
    private void TrackProgress(ToolCall tc, ToolResult result)
    {
        if (!result.Success) return;

        var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";

        switch (tc.Name)
        {
            case "read_file" or "analyze_file":
                if (!string.IsNullOrEmpty(path) && _filesExplored.Add(path))
                    _progressSummary.AppendLine($"- Explored: {path}");
                break;
            case "write_file":
                if (!string.IsNullOrEmpty(path) && _filesWritten.Add(path))
                    _progressSummary.AppendLine($"- Created: {path}");
                break;
            case "edit_file" or "insert_at_line" or "find_and_replace" or "delete_lines" or "append_to_file":
                if (!string.IsNullOrEmpty(path))
                    _progressSummary.AppendLine($"- Edited: {path}");
                break;
            case "run_command":
                var cmd = tc.Arguments.TryGetValue("command", out var c) ? c?.ToString() ?? "" : "";
                if (cmd.Length > 80) cmd = cmd[..80] + "...";
                _progressSummary.AppendLine($"- Ran: {cmd}");
                break;
            case "dotnet_build":
                _progressSummary.AppendLine($"- Build: {(result.Success ? "OK" : "FAILED")}");
                break;
            case "dotnet_test":
                _progressSummary.AppendLine($"- Tests: {(result.Success ? "PASSED" : "FAILED")}");
                break;
            case "list_directory":
                if (!string.IsNullOrEmpty(path) && _filesExplored.Add($"dir:{path}"))
                    _progressSummary.AppendLine($"- Listed: {path}");
                break;
        }
    }

    /// <summary>
    /// Streams the final LLM response token-by-token to the console.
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
            if (firstToken) clearThinking();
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

    public void ClearHistory()
    {
        _conversationHistory.Clear();
        _toolCallCache.Clear();
        _progressSummary.Clear();
        _filesExplored.Clear();
        _filesWritten.Clear();
    }

    /// <summary>
    /// Smart sliding window compression. Keeps last 16 messages full.
    /// For older messages, compresses based on tool type.
    /// </summary>
    private void CompressHistory(int maxChars)
    {
        var keepRecentCount = Math.Min(16, _conversationHistory.Count);
        var compressUpTo = _conversationHistory.Count - keepRecentCount;

        if (compressUpTo <= 0) return;

        var totalBefore = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));

        for (int i = 0; i < compressUpTo; i++)
        {
            var msg = _conversationHistory[i];

            if (msg.Role == "tool" && msg.Content?.Length > 300)
            {
                var toolName = msg.Name ?? "tool";
                var isError = msg.Content.StartsWith("ERROR");

                msg.Content = toolName switch
                {
                    "read_file" or "search_code" or "search_knowledge" =>
                        msg.Content.Length > 500
                            ? msg.Content[..500] + $"\n… [{msg.Content.Length - 500} chars trimmed]"
                            : msg.Content,

                    "write_file" or "edit_file" or "insert_at_line" or "find_and_replace"
                        or "delete_lines" or "append_to_file" =>
                        isError ? $"[{toolName}: FAILED] {msg.Content[..Math.Min(200, msg.Content.Length)]}" : $"[{toolName}: OK]",

                    "run_command" or "dotnet_build" or "dotnet_test" =>
                        isError ? $"[{toolName}: FAILED] {msg.Content[..Math.Min(300, msg.Content.Length)]}" : $"[{toolName}: OK]",

                    _ => msg.Content.Length > 300
                        ? msg.Content[..300] + "…"
                        : msg.Content
                };
            }
            else if (msg.Role == "assistant" && msg.Content?.Length > 300)
            {
                msg.Content = msg.Content[..300] + "…";
            }
        }

        var totalAfter = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));
        if (totalAfter < totalBefore)
            _logger.LogDebug("History compressed: {OldChars} → {NewChars} chars", totalBefore, totalAfter);
    }

    private static string FormatToolContent(ToolResult r, int maxLength)
    {
        var raw = r.Success ? r.Content : $"ERROR: {r.Error ?? ""}\n{r.Content ?? ""}".Trim();
        if (string.IsNullOrEmpty(raw) || raw.Length <= maxLength) return raw;
        return raw[..maxLength] + $"\n... [truncated, {raw.Length - maxLength} chars omitted — use analyze_file for structure]";
    }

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
        var relevant = results.Where(r => r.Score >= 0.3f).ToList();
        if (!relevant.Any()) return "";

        var sb = new StringBuilder();
        sb.AppendLine("Relevant code from the project:");
        foreach (var result in relevant)
        {
            sb.AppendLine($"\n--- {result.FilePath} ---");
            sb.AppendLine(result.Content.Length > 500 ? result.Content[..500] + "..." : result.Content);
        }
        return sb.ToString();
    }
}
