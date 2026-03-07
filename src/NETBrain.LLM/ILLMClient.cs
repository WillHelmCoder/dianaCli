using System.Runtime.CompilerServices;
using NETBrain.Core.Protocol;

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
    public string? ModelUsed { get; set; }
}

public class Message
{
    public string Role { get; set; } = "user"; // system, user, assistant, tool
    public string Content { get; set; } = string.Empty;
    public string? ToolCallId { get; set; }
    public string? Name { get; set; } // For tool responses
    public List<ToolCall>? ToolCalls { get; set; } // For assistant messages that request tools
}

public class UsageInfo
{
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CacheCreationTokens { get; set; }
    public int CacheReadTokens { get; set; }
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
