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
        _skipConfirmations = skipConfirmations;
        _strictTestMode = strictTestMode;
        _promptBuilder = new SystemPromptBuilder(workingDirectory, strictTestMode);

        // Allow override, otherwise use centralized builder
        if (systemPromptOverride != null)
        {
            _promptBuilder = new SystemPromptBuilder(workingDirectory, strictTestMode);
            // Note: We can't easily override the builder, so we'd need a different approach
            // For now, we'll pass the override to the Build method
        }
    }

    public async Task RunAsync(string userInput)
    {
        // Search VectorDB for relevant context
        var relevantCode = await _vectorStore.SearchAsync(userInput, 3);
        var context = BuildContext(relevantCode);

        var systemPrompt = _promptBuilder.BuildInteractivePrompt();

        // Add user message with context
        _conversationHistory.Add(new Message
        {
            Role = "user",
            Content = string.IsNullOrEmpty(context)
                ? userInput
                : $"Context from project:\n{context}\n\nUser request: {userInput}"
        });

        // Only include git_commit tool when user explicitly asks for git operations
        var wantsGit = userInput.Contains("commit", StringComparison.OrdinalIgnoreCase) ||
                       userInput.Contains("git", StringComparison.OrdinalIgnoreCase);
        var availableTools = ToolDefinitionFactory.GetInteractiveTools(includeGitWrite: wantsGit).ToList();
        var iteration = 0;

        // Limit: truncate tool result content to avoid exceeding token limits
        const int MaxToolResultLength = 6000;
        const int MaxConversationChars = 300_000;

        while (iteration < _maxIterations)
        {
            iteration++;
            DianaConsole.TurnHeader(iteration, _maxIterations);

            CompressHistory(MaxConversationChars);

            var request = new ChatRequest
            {
                // Send system prompt only on first iteration; API retains it in cache
                SystemPrompt = iteration == 1 ? systemPrompt : null,
                Messages = _conversationHistory.ToList(),
                Temperature = 0.3f,
                MaxTokens = _maxTokens
            };

            var response = await ExecuteWithRetryAsync(request, availableTools, iteration, MaxConversationChars);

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
            {
                await ExecuteSingleToolCallAsync(tc, maxToolResultLength);
            }
            return;
        }

        var tasks = toolCalls.Select(async tc =>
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
            ToolResultRenderer.RenderDetail(tc, r);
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
            // Confirmation gate for dangerous tools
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
        var r = await SafeExecuteToolAsync(tc.Name, tc.Arguments);
        sw.Stop();
        DianaConsole.ToolResult(tc.Name, displayArg, r.Success, r.Error, sw.ElapsedMilliseconds);
        ToolResultRenderer.RenderDetail(tc, r);
        _conversationHistory.Add(new Message
        {
            Role = "tool",
            ToolCallId = tc.Id,
            Name = tc.Name,
            Content = FormatToolContent(r, maxToolResultLength)
        });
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

    public void ClearHistory() => _conversationHistory.Clear();

    /// <summary>
    /// Smart sliding window compression. Keeps last 16 messages full.
    /// For older messages, compresses based on tool type:
    /// - read_file: keeps first 500 chars (structure matters for context)
    /// - write_file/edit_file: compressed to "[wrote path: OK]" (LLM already knows what it wrote)
    /// - run_command/dotnet_build: compressed to success/fail + errors only
    /// - assistant: trimmed to 300 chars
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
                    // Keep file content preview (LLM needs to remember what it read)
                    "read_file" or "search_code" or "search_knowledge" =>
                        msg.Content.Length > 500
                            ? msg.Content[..500] + $"\n… [{msg.Content.Length - 500} chars trimmed]"
                            : msg.Content,

                    // LLM already knows what it wrote — just confirm
                    "write_file" or "edit_file" or "insert_at_line" or "find_and_replace"
                        or "delete_lines" or "append_to_file" =>
                        isError ? $"[{toolName}: FAILED] {msg.Content[..Math.Min(200, msg.Content.Length)]}" : $"[{toolName}: OK]",

                    // Commands: keep errors, compress success
                    "run_command" or "dotnet_build" or "dotnet_test" =>
                        isError ? $"[{toolName}: FAILED] {msg.Content[..Math.Min(300, msg.Content.Length)]}" : $"[{toolName}: OK]",

                    // Everything else: moderate trim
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
