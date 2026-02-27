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

        var availableTools = ToolDefinitionFactory.GetAllTools().ToList();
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
                SystemPrompt = systemPrompt,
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
    /// Compresses the conversation history when it exceeds the char budget.
    /// </summary>
    private void CompressHistory(int maxChars)
    {
        var totalChars = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));
        if (totalChars <= maxChars) return;

        _logger.LogDebug("Compressing history: {TotalChars} chars > {MaxChars} limit", totalChars, maxChars);

        var keepRecentCount = Math.Min(6, _conversationHistory.Count);
        var compressUpTo = _conversationHistory.Count - keepRecentCount;

        for (int i = 0; i < compressUpTo; i++)
        {
            var msg = _conversationHistory[i];

            if (msg.Role == "tool" && msg.Content?.Length > 200)
            {
                var toolName = msg.Name ?? "tool";
                var firstLine = msg.Content.Split('\n', 2)[0];
                var preview = firstLine.Length > 150 ? firstLine[..150] + "..." : firstLine;
                msg.Content = $"[{toolName} result: {msg.Content.Length} chars] {preview}";
            }
            else if (msg.Role == "assistant" && msg.Content?.Length > 500)
            {
                msg.Content = msg.Content[..500] + "\n... [earlier response trimmed]";
            }
        }

        var newTotal = _conversationHistory.Sum(m => (m.Content?.Length ?? 0));
        _logger.LogDebug("History compressed: {OldChars} → {NewChars} chars", totalChars, newTotal);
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
        if (!results.Any()) return "";

        var sb = new StringBuilder();
        sb.AppendLine("Relevant code from the project:");
        foreach (var result in results)
        {
            sb.AppendLine($"\n--- {result.FilePath} ---");
            sb.AppendLine(result.Content.Length > 500 ? result.Content[..500] + "..." : result.Content);
        }
        return sb.ToString();
    }
}
