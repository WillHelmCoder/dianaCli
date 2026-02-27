using System.Runtime.CompilerServices;

namespace NETBrain.LLM;

public interface ILLMClient
{
    string ProviderName { get; }
    Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default);
    Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default);

    /// <summary>
    /// Streaming chat - yields tokens as they arrive via SSE.
    /// </summary>
    IAsyncEnumerable<StreamToken> ChatStreamAsync(ChatRequest request, CancellationToken ct = default);
}

public class ChatRequest
{
    public List<Message> Messages { get; set; } = new();
    public string? SystemPrompt { get; set; }
    public float Temperature { get; set; } = 0.7f;
    public int MaxTokens { get; set; } = 4000;
}

public class ChatResponse
{
    public string Content { get; set; } = string.Empty;
    public List<ToolCall>? ToolCalls { get; set; }
    public UsageInfo Usage { get; set; } = new();
    public bool IsError { get; set; }
    public string? ErrorMessage { get; set; }
    public string? StopReason { get; set; }
}

public class Message
{
    public string Role { get; set; } = "user"; // system, user, assistant, tool
    public string Content { get; set; } = string.Empty;
    public string? ToolCallId { get; set; }
    public string? Name { get; set; } // For tool responses
    public List<ToolCall>? ToolCalls { get; set; } // For assistant messages that request tools
}

public class ToolDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ToolParameters Parameters { get; set; } = new();
}

public class ToolParameters
{
    public string Type { get; set; } = "object";
    public Dictionary<string, ToolProperty> Properties { get; set; } = new();
    public List<string> Required { get; set; } = new();
}

public class ToolProperty
{
    public string Type { get; set; } = "string";
    public string Description { get; set; } = string.Empty;
}

public class ToolCall
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, object> Arguments { get; set; } = new();
}

public class UsageInfo
{
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int TotalTokens => InputTokens + OutputTokens;
}

/// <summary>
/// A single token/chunk streamed from the LLM via SSE.
/// </summary>
public class StreamToken
{
    public string Content { get; set; } = string.Empty;
    public bool IsComplete { get; set; }
    public string? FinishReason { get; set; }
    public UsageInfo? Usage { get; set; }
}
