using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NETBrain.Core.Protocol;

namespace NETBrain.LLM;

/// <summary>
/// Base class for LLM clients that provides common functionality.
/// Eliminates duplication between KimiClient, OpenAIClient, and ClaudeClient.
/// </summary>
public abstract class BaseLLMClient : ILLMClient
{
    protected readonly HttpClient HttpClient;
    protected readonly string ApiKey;
    protected readonly string Model;
    protected readonly ILogger Logger;
    protected readonly string ProviderNameInternal;

    protected BaseLLMClient(
        string providerName,
        string apiKey,
        string model,
        string baseUrl,
        ILogger logger)
    {
        ProviderNameInternal = providerName;
        ApiKey = apiKey;
        Model = model;
        Logger = logger;

        // SocketsHttpHandler for better connection pooling and performance
        var socketHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true,
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always
        };

        HttpClient = new HttpClient(new RetryHandler(logger, socketHandler))
        {
            BaseAddress = new Uri(baseUrl)
        };
        HttpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
    }

    public string ProviderName => ProviderNameInternal;

    public virtual Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        return ChatWithToolsAsync(request, new List<ToolDefinition>(), ct);
    }

    public abstract Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default);

    public abstract IAsyncEnumerable<StreamToken> ChatStreamAsync(ChatRequest request, CancellationToken ct = default);

    /// <summary>
    /// Builds the message array for the API request.
    /// </summary>
    protected List<object> BuildMessages(ChatRequest request)
    {
        var messages = new List<object>();

        // Add conversation history
        foreach (var msg in request.Messages)
        {
            if (msg.Role == "tool")
            {
                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = msg.ToolCallId,
                    name = msg.Name,
                    content = msg.Content
                });
            }
            else if (msg.Role == "assistant" && msg.ToolCalls?.Any() == true)
            {
                messages.Add(new
                {
                    role = "assistant",
                    content = msg.Content ?? "",
                    tool_calls = msg.ToolCalls.Select(tc => new
                    {
                        id = tc.Id,
                        type = "function",
                        function = new
                        {
                            name = tc.Name,
                            arguments = JsonSerializer.Serialize(tc.Arguments)
                        }
                    }).ToList()
                });
            }
            else
            {
                messages.Add(new
                {
                    role = msg.Role,
                    content = msg.Content
                });
            }
        }

        return messages;
    }

    /// <summary>
    /// Creates the standard tool format used by OpenAI-compatible APIs.
    /// </summary>
    protected List<object>? BuildToolsPayload(List<ToolDefinition> tools)
    {
        if (!tools.Any()) return null;

        return tools.Select(t => new
        {
            type = "function",
            function = new
            {
                name = t.Name,
                description = t.Description,
                parameters = t.Parameters
            }
        }).ToList<object>();
    }

    /// <summary>
    /// Parses tool calls from API response.
    /// </summary>
    protected List<ToolCall>? ParseToolCalls(List<FunctionCallInfo>? toolCalls)
    {
        if (toolCalls == null || !toolCalls.Any()) return null;

        return toolCalls.Select(tc => new ToolCall
        {
            Id = tc.Id,
            Name = tc.Function.Name,
            Arguments = JsonSerializer.Deserialize<Dictionary<string, object>>(tc.Function.Arguments) ?? new()
        }).ToList();
    }

    /// <summary>
    /// Handles API error responses consistently.
    /// </summary>
    protected ChatResponse CreateErrorResponse(HttpStatusCode statusCode, string responseBody)
    {
        Logger.LogError("{Provider} API error: {Status} - {Response}", ProviderNameInternal, statusCode, responseBody);
        return new ChatResponse
        {
            IsError = true,
            ErrorMessage = $"API Error: {statusCode}"
        };
    }

    /// <summary>
    /// Creates a successful response from parsed data.
    /// </summary>
    protected ChatResponse CreateSuccessResponse(
        string? content,
        UsageInfo usage,
        List<ToolCall>? toolCalls = null,
        string? stopReason = null)
    {
        return new ChatResponse
        {
            Content = content ?? string.Empty,
            Usage = usage,
            ToolCalls = toolCalls,
            StopReason = stopReason,
            ModelUsed = Model
        };
    }

    /// <summary>
    /// Handles exceptions consistently across clients.
    /// </summary>
    protected ChatResponse HandleException(Exception ex, string operation)
    {
        Logger.LogError(ex, "{Provider} {Operation} failed: {Message}", ProviderNameInternal, operation, ex.Message);
        return new ChatResponse
        {
            IsError = true,
            ErrorMessage = $"{operation} failed: {ex.Message}"
        };
    }

    // JSON response models for deserialization
    protected class LLMResponseBase
    {
        [JsonPropertyName("choices")] public List<ChoiceInfo>? Choices { get; set; }
        [JsonPropertyName("usage")] public UsageDetails? Usage { get; set; }
    }

    protected class ChoiceInfo
    {
        [JsonPropertyName("message")] public MessageInfo? Message { get; set; }
        [JsonPropertyName("delta")] public DeltaInfo? Delta { get; set; }
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
    }

    protected class MessageInfo
    {
        [JsonPropertyName("role")] public string? Role { get; set; }
        [JsonPropertyName("content")] public string? Content { get; set; }
        [JsonPropertyName("tool_calls")] public List<FunctionCallInfo>? ToolCalls { get; set; }
    }

    protected class DeltaInfo
    {
        [JsonPropertyName("content")] public string? Content { get; set; }
    }

    protected class FunctionCallInfo
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("function")] public FunctionInfo Function { get; set; } = new();
    }

    protected class FunctionInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("arguments")] public string Arguments { get; set; } = "{}";
    }

    protected class UsageDetails
    {
        [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
        [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    }
}
