using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NETBrain.Core.Protocol;

namespace NETBrain.LLM;

public class ClaudeClient : ILLMClient
{
    public string ProviderName => "Claude";
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly ILogger<ClaudeClient> _logger;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ClaudeClient(string apiKey, string model, ILogger<ClaudeClient> logger)
    {
        _apiKey = apiKey;
        _model = model;
        _logger = logger;
        
        // SocketsHttpHandler for better connection pooling and performance
        var socketHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            EnableMultipleHttp2Connections = true
        };
        
        _httpClient = new HttpClient(new RetryHandler(logger, socketHandler))
        {
            BaseAddress = new Uri("https://api.anthropic.com/v1/")
        };
        _httpClient.DefaultRequestHeaders.Add("x-api-key", _apiKey);
        _httpClient.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");
        _httpClient.DefaultRequestHeaders.Add("anthropic-beta", "prompt-caching-2024-07-31");
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        return await ChatWithToolsAsync(request, new List<ToolDefinition>(), ct);
    }

    /// <summary>
    /// Converts the generic Message list into Claude's specific message format.
    /// Claude requires:
    ///   - Assistant messages with tool calls → content array with text + tool_use blocks
    ///   - Tool result messages (role "tool") → role "user" with tool_result content blocks
    ///   - Consecutive tool results are grouped into a single "user" message
    /// </summary>
    private static List<Dictionary<string, object>> ConvertMessages(List<Message> messages)
    {
        var result = new List<Dictionary<string, object>>();

        // Buffer for collecting consecutive tool results into one user message
        List<Dictionary<string, object>>? toolResultBuffer = null;

        foreach (var msg in messages)
        {
            if (msg.Role == "system")
                continue;

            if (msg.Role == "tool")
            {
                // Accumulate tool results into a buffer
                toolResultBuffer ??= new List<Dictionary<string, object>>();
                var toolResult = new Dictionary<string, object>
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = msg.ToolCallId ?? ""
                };
                if (!string.IsNullOrEmpty(msg.Content))
                    toolResult["content"] = msg.Content;
                toolResultBuffer.Add(toolResult);
                continue;
            }

            // Flush any buffered tool results before adding the next message
            if (toolResultBuffer != null)
            {
                result.Add(new Dictionary<string, object>
                {
                    ["role"] = "user",
                    ["content"] = toolResultBuffer
                });
                toolResultBuffer = null;
            }

            if (msg.Role == "assistant" && msg.ToolCalls?.Any() == true)
            {
                // Assistant message with tool calls → content array
                var contentBlocks = new List<Dictionary<string, object>>();

                if (!string.IsNullOrEmpty(msg.Content))
                {
                    contentBlocks.Add(new Dictionary<string, object>
                    {
                        ["type"] = "text",
                        ["text"] = msg.Content
                    });
                }

                foreach (var tc in msg.ToolCalls)
                {
                    contentBlocks.Add(new Dictionary<string, object>
                    {
                        ["type"] = "tool_use",
                        ["id"] = tc.Id,
                        ["name"] = tc.Name,
                        ["input"] = tc.Arguments
                    });
                }

                result.Add(new Dictionary<string, object>
                {
                    ["role"] = "assistant",
                    ["content"] = contentBlocks
                });
            }
            else
            {
                // Regular user or assistant message → simple string content
                result.Add(new Dictionary<string, object>
                {
                    ["role"] = msg.Role,
                    ["content"] = msg.Content ?? ""
                });
            }
        }

        // Flush any remaining tool results at the end
        if (toolResultBuffer != null)
        {
            result.Add(new Dictionary<string, object>
            {
                ["role"] = "user",
                ["content"] = toolResultBuffer
            });
        }

        // DEFENSIVE: Ensure every tool_use has a matching tool_result immediately after.
        // Claude API rejects requests where tool_use blocks lack corresponding tool_result blocks.
        for (int i = 0; i < result.Count; i++)
        {
            if (result[i].TryGetValue("role", out var role) && role is string roleStr && roleStr == "assistant"
                && result[i].TryGetValue("content", out var content) && content is List<Dictionary<string, object>> blocks)
            {
                var toolUseIds = blocks
                    .Where(b => b.TryGetValue("type", out var t) && t is string ts && ts == "tool_use")
                    .Select(b => b.TryGetValue("id", out var id) ? id as string : null)
                    .Where(id => id != null)
                    .ToHashSet();

                if (toolUseIds.Count == 0) continue;

                // Check if next message is a user message with tool_results for all IDs
                var matchedIds = new HashSet<string>();
                if (i + 1 < result.Count
                    && result[i + 1].TryGetValue("role", out var nextRole) && nextRole is string nr && nr == "user"
                    && result[i + 1].TryGetValue("content", out var nextContent) && nextContent is List<Dictionary<string, object>> nextBlocks)
                {
                    foreach (var nb in nextBlocks)
                    {
                        if (nb.TryGetValue("type", out var nbt) && nbt is string nbts && nbts == "tool_result"
                            && nb.TryGetValue("tool_use_id", out var tuid) && tuid is string tuidStr)
                        {
                            matchedIds.Add(tuidStr);
                        }
                    }
                }

                // Inject missing tool_results
                var missingIds = toolUseIds.Except(matchedIds).ToList();
                if (missingIds.Count > 0)
                {
                    var dummyResults = missingIds.Select(id => new Dictionary<string, object>
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = id!,
                        ["content"] = "ERROR: Tool result was lost from conversation history."
                    }).ToList();

                    if (matchedIds.Count > 0 && i + 1 < result.Count
                        && result[i + 1]["content"] is List<Dictionary<string, object>> existingResults)
                    {
                        // Append to existing tool_result message
                        existingResults.AddRange(dummyResults);
                    }
                    else
                    {
                        // Insert a new user message with dummy tool_results
                        result.Insert(i + 1, new Dictionary<string, object>
                        {
                            ["role"] = "user",
                            ["content"] = dummyResults
                        });
                    }
                }
            }
        }

        return result;
    }

    public async Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default)
    {
        try
        {
            var messages = ConvertMessages(request.Messages);

            var payload = new Dictionary<string, object>
            {
                ["model"] = _model,
                ["max_tokens"] = request.MaxTokens,
                ["temperature"] = request.Temperature,
                ["messages"] = messages
            };

            if (!string.IsNullOrEmpty(request.SystemPrompt))
                payload["system"] = BuildCachedSystemPrompt(request.SystemPrompt);

            if (tools.Any())
                payload["tools"] = BuildCachedTools(tools);

            _logger.LogDebug("Sending request to Claude: {Model}", _model);

            var jsonContent = new StringContent(
                JsonSerializer.Serialize(payload, s_jsonOptions), Encoding.UTF8, "application/json");

            var response = await _httpClient.PostAsync("messages", jsonContent, ct);
            var responseJson = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Claude API error: {Status} - {Response}", response.StatusCode, responseJson);
                var errorDetail = TryExtractErrorMessage(responseJson);
                return new ChatResponse
                {
                    IsError = true,
                    ErrorMessage = $"API Error: {response.StatusCode} - {errorDetail}"
                };
            }

            var result = JsonSerializer.Deserialize<ClaudeResponse>(responseJson);

            var chatResponse = new ChatResponse
            {
                Content = result?.Content?.FirstOrDefault(c => c.Type == "text")?.Text ?? string.Empty,
                StopReason = result?.StopReason,
                ModelUsed = _model,
                Usage = new UsageInfo
                {
                    InputTokens = result?.Usage?.InputTokens ?? 0,
                    OutputTokens = result?.Usage?.OutputTokens ?? 0,
                    CacheCreationTokens = result?.Usage?.CacheCreationInputTokens ?? 0,
                    CacheReadTokens = result?.Usage?.CacheReadInputTokens ?? 0
                }
            };

            // Parse ALL tool_use blocks (Claude can return multiple in one response)
            var toolUses = result?.Content?.Where(c => c.Type == "tool_use").ToList();
            if (toolUses?.Any() == true)
            {
                chatResponse.ToolCalls = toolUses.Select(tu => new ToolCall
                {
                    Id = tu.Id,
                    Name = tu.Name,
                    Arguments = tu.Input ?? new()
                }).ToList();
            }

            return chatResponse;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling Claude API");
            return new ChatResponse { IsError = true, ErrorMessage = ex.Message };
        }
    }

    public async IAsyncEnumerable<StreamToken> ChatStreamAsync(
        ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var messages = ConvertMessages(request.Messages);

        var payload = new Dictionary<string, object>
        {
            ["model"] = _model,
            ["max_tokens"] = request.MaxTokens,
            ["temperature"] = request.Temperature,
            ["messages"] = messages,
            ["stream"] = true
        };

        if (!string.IsNullOrEmpty(request.SystemPrompt))
            payload["system"] = BuildCachedSystemPrompt(request.SystemPrompt);

        var jsonContent = new StringContent(
            JsonSerializer.Serialize(payload, s_jsonOptions), Encoding.UTF8, "application/json");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "messages")
        {
            Content = jsonContent
        };

        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("Claude stream error: {Status} - {Response}", response.StatusCode, errorBody);
            yield return new StreamToken { Content = $"[Error: {response.StatusCode}]", IsComplete = true };
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        UsageInfo? usage = null;

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data: ")) continue;

            var data = line[6..];

            StreamToken? token = null;
            bool shouldBreak = false;

            try
            {
                using var doc = JsonDocument.Parse(data);
                var type = doc.RootElement.GetProperty("type").GetString();

                switch (type)
                {
                    case "message_start":
                        if (doc.RootElement.TryGetProperty("message", out var msg) &&
                            msg.TryGetProperty("usage", out var startUsage))
                        {
                            usage = new UsageInfo
                            {
                                InputTokens = startUsage.TryGetProperty("input_tokens", out var it) ? it.GetInt32() : 0
                            };
                        }
                        break;

                    case "content_block_delta":
                        if (doc.RootElement.TryGetProperty("delta", out var delta) &&
                            delta.TryGetProperty("text", out var textEl))
                        {
                            var text = textEl.GetString();
                            if (!string.IsNullOrEmpty(text))
                                token = new StreamToken { Content = text };
                        }
                        break;

                    case "message_delta":
                        if (doc.RootElement.TryGetProperty("usage", out var endUsage))
                        {
                            usage ??= new UsageInfo();
                            usage.OutputTokens = endUsage.TryGetProperty("output_tokens", out var ot) ? ot.GetInt32() : 0;
                        }
                        var finishReason = doc.RootElement.TryGetProperty("delta", out var d) &&
                            d.TryGetProperty("stop_reason", out var sr) ? sr.GetString() : "end_turn";
                        token = new StreamToken { IsComplete = true, FinishReason = finishReason, Usage = usage };
                        shouldBreak = true;
                        break;

                    case "message_stop":
                        token = new StreamToken { IsComplete = true, Usage = usage };
                        shouldBreak = true;
                        break;
                }
            }
            catch (JsonException)
            {
                continue;
            }

            if (token != null)
                yield return token;
            if (shouldBreak)
                yield break;
        }
    }

    /// <summary>
    /// Builds the system prompt as a cached content block array.
    /// Claude caches the prefix, so the system prompt (identical every turn) gets a ~90% discount.
    /// </summary>
    private static List<object> BuildCachedSystemPrompt(string systemPrompt)
    {
        return new List<object>
        {
            new Dictionary<string, object>
            {
                ["type"] = "text",
                ["text"] = systemPrompt,
                ["cache_control"] = new Dictionary<string, string> { ["type"] = "ephemeral" }
            }
        };
    }

    /// <summary>
    /// Builds tool definitions with cache_control on the last tool.
    /// Since tool definitions are identical every turn, they get cached after the first call.
    /// </summary>
    private static List<object> BuildCachedTools(List<ToolDefinition> tools)
    {
        return tools.Select((t, idx) =>
        {
            var tool = new Dictionary<string, object>
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = new Dictionary<string, object>
                {
                    ["type"] = t.Parameters.Type,
                    ["properties"] = t.Parameters.Properties.ToDictionary(
                        p => p.Key,
                        p => new Dictionary<string, string>
                        {
                            ["type"] = p.Value.Type,
                            ["description"] = p.Value.Description
                        }),
                    ["required"] = t.Parameters.Required
                }
            };

            // Cache breakpoint on last tool — everything before this gets cached
            if (idx == tools.Count - 1)
                tool["cache_control"] = new Dictionary<string, string> { ["type"] = "ephemeral" };

            return (object)tool;
        }).ToList();
    }

    private static string TryExtractErrorMessage(string responseJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseJson);
            if (doc.RootElement.TryGetProperty("error", out var error) &&
                error.TryGetProperty("message", out var message))
            {
                return message.GetString() ?? responseJson;
            }
        }
        catch { }
        return responseJson;
    }

    private class ClaudeResponse
    {
        [JsonPropertyName("content")] public List<ClaudeContent>? Content { get; set; }
        [JsonPropertyName("usage")] public ClaudeUsage? Usage { get; set; }
        [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }
    }

    private class ClaudeContent
    {
        [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
        [JsonPropertyName("text")] public string Text { get; set; } = string.Empty;
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("input")] public Dictionary<string, object>? Input { get; set; }
    }

    private class ClaudeUsage
    {
        [JsonPropertyName("input_tokens")] public int InputTokens { get; set; }
        [JsonPropertyName("output_tokens")] public int OutputTokens { get; set; }
        [JsonPropertyName("cache_creation_input_tokens")] public int CacheCreationInputTokens { get; set; }
        [JsonPropertyName("cache_read_input_tokens")] public int CacheReadInputTokens { get; set; }
    }
}
