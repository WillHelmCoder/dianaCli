using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace NETBrain.LLM;

public class OpenAIClient : ILLMClient
{
    public string ProviderName => "OpenAI";
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly ILogger<OpenAIClient> _logger;

    public OpenAIClient(string apiKey, string model, ILogger<OpenAIClient> logger)
    {
        _apiKey = apiKey;
        _model = model;
        _logger = logger;
        _httpClient = new HttpClient(new RetryHandler(logger))
        {
            BaseAddress = new Uri("https://api.openai.com/v1/")
        };
        _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        return await ChatWithToolsAsync(request, new List<ToolDefinition>(), ct);
    }

    public async Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default)
    {
        try
        {
            var messages = BuildMessages(request);

            var payload = new
            {
                model = _model,
                messages = messages,
                temperature = request.Temperature,
                max_tokens = request.MaxTokens,
                tools = tools.Any() ? tools.Select(t => new
                {
                    type = "function",
                    function = new
                    {
                        name = t.Name,
                        description = t.Description,
                        parameters = t.Parameters
                    }
                }).ToList() : null,
                tool_choice = tools.Any() ? "auto" : null
            };

            _logger.LogDebug("Sending request to OpenAI: {Model}", _model);
            
            var response = await _httpClient.PostAsJsonAsync("chat/completions", payload, ct);
            var responseJson = await response.Content.ReadAsStringAsync(ct);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("OpenAI API error: {Status} - {Response}", response.StatusCode, responseJson);
                return new ChatResponse 
                { 
                    IsError = true, 
                    ErrorMessage = $"API Error: {response.StatusCode}" 
                };
            }

            var result = JsonSerializer.Deserialize<OpenAIResponse>(responseJson);
            
            var chatResponse = new ChatResponse
            {
                Content = result?.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty,
                Usage = new UsageInfo
                {
                    InputTokens = result?.Usage?.PromptTokens ?? 0,
                    OutputTokens = result?.Usage?.CompletionTokens ?? 0
                }
            };

            var toolCalls = result?.Choices?.FirstOrDefault()?.Message?.ToolCalls;
            if (toolCalls != null && toolCalls.Any())
            {
                chatResponse.ToolCalls = toolCalls.Select(tc => new ToolCall
                {
                    Id = tc.Id,
                    Name = tc.Function.Name,
                    Arguments = JsonSerializer.Deserialize<Dictionary<string, object>>(tc.Function.Arguments) ?? new()
                }).ToList();
            }

            return chatResponse;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling OpenAI API");
            return new ChatResponse { IsError = true, ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    /// Builds the messages array with proper OpenAI format:
    /// - assistant messages with tool_calls include the tool_calls array
    /// - tool messages include tool_call_id
    /// </summary>
    private static List<object> BuildMessages(ChatRequest request)
    {
        var messages = new List<object>();

        if (!string.IsNullOrEmpty(request.SystemPrompt))
            messages.Add(new { role = "system", content = request.SystemPrompt });

        foreach (var msg in request.Messages)
        {
            if (msg.Role == "assistant" && msg.ToolCalls?.Any() == true)
            {
                // Assistant message that requested tool calls
                messages.Add(new
                {
                    role = "assistant",
                    content = string.IsNullOrEmpty(msg.Content) ? (string?)null : msg.Content,
                    tool_calls = msg.ToolCalls.Select(tc => new
                    {
                        id = tc.Id,
                        type = "function",
                        function = new
                        {
                            name = tc.Name,
                            arguments = JsonSerializer.Serialize(tc.Arguments)
                        }
                    }).ToArray()
                });
            }
            else if (msg.Role == "tool")
            {
                // Tool response message
                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = msg.ToolCallId,
                    content = msg.Content
                });
            }
            else
            {
                // Regular user/assistant/system message
                messages.Add(new { role = msg.Role, content = msg.Content });
            }
        }

        return messages;
    }

    public async IAsyncEnumerable<StreamToken> ChatStreamAsync(
        ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var messages = BuildMessages(request);

        var payload = new
        {
            model = _model,
            messages = messages,
            temperature = request.Temperature,
            max_tokens = request.MaxTokens,
            stream = true
        };

        var jsonContent = new StringContent(
            JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = jsonContent
        };

        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("OpenAI stream error: {Status} - {Response}", response.StatusCode, errorBody);
            yield return new StreamToken { Content = $"[Error: {response.StatusCode}]", IsComplete = true };
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]")
            {
                yield return new StreamToken { IsComplete = true, FinishReason = "stop" };
                yield break;
            }

            StreamToken? token = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var choices = doc.RootElement.GetProperty("choices");
                if (choices.GetArrayLength() == 0) continue;

                var choice = choices[0];
                var delta = choice.GetProperty("delta");

                if (delta.TryGetProperty("content", out var contentEl))
                {
                    var content = contentEl.GetString();
                    if (!string.IsNullOrEmpty(content))
                        token = new StreamToken { Content = content };
                }

                if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                {
                    token ??= new StreamToken();
                    token.IsComplete = true;
                    token.FinishReason = fr.GetString();

                    // Try to get usage from final chunk
                    if (doc.RootElement.TryGetProperty("usage", out var usage))
                    {
                        token.Usage = new UsageInfo
                        {
                            InputTokens = usage.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt32() : 0,
                            OutputTokens = usage.TryGetProperty("completion_tokens", out var cpt) ? cpt.GetInt32() : 0
                        };
                    }
                }
            }
            catch (JsonException)
            {
                continue; // Skip malformed chunks
            }

            if (token != null)
                yield return token;
        }
    }

    private class OpenAIResponse
    {
        [JsonPropertyName("choices")] public List<OpenAIChoice>? Choices { get; set; }
        [JsonPropertyName("usage")] public OpenAIUsage? Usage { get; set; }
    }

    private class OpenAIChoice
    {
        [JsonPropertyName("message")] public OpenAIMessage? Message { get; set; }
    }

    private class OpenAIMessage
    {
        [JsonPropertyName("role")] public string? Role { get; set; }
        [JsonPropertyName("content")] public string? Content { get; set; }
        [JsonPropertyName("tool_calls")] public List<OpenAIToolCall>? ToolCalls { get; set; }
    }

    private class OpenAIToolCall
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("function")] public OpenAIFunction Function { get; set; } = new();
    }

    private class OpenAIFunction
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("arguments")] public string Arguments { get; set; } = string.Empty;
    }

    private class OpenAIUsage
    {
        [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
        [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    }
}
