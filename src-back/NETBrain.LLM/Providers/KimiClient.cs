using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace NETBrain.LLM;

public class KimiClient : ILLMClient
{
    public string ProviderName => "Kimi";
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly ILogger<KimiClient> _logger;

    public KimiClient(string apiKey, string model, ILogger<KimiClient> logger)
    {
        _apiKey = apiKey;
        _model = model;
        _logger = logger;
        _httpClient = new HttpClient(new RetryHandler(logger))
        {
            BaseAddress = new Uri("https://api.moonshot.cn/v1/")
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
                }).ToList() : null
            };

            _logger.LogDebug("Sending request to Kimi: {Model}", _model);
            
            var response = await _httpClient.PostAsJsonAsync("chat/completions", payload, ct);
            var responseJson = await response.Content.ReadAsStringAsync(ct);
            
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Kimi API error: {Status} - {Response}", response.StatusCode, responseJson);
                return new ChatResponse 
                { 
                    IsError = true, 
                    ErrorMessage = $"API Error: {response.StatusCode}" 
                };
            }

            var result = JsonSerializer.Deserialize<KimiResponse>(responseJson);
            
            var chatResponse = new ChatResponse
            {
                Content = result?.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty,
                Usage = new UsageInfo
                {
                    InputTokens = result?.Usage?.PromptTokens ?? 0,
                    OutputTokens = result?.Usage?.CompletionTokens ?? 0
                }
            };

            // Parse tool calls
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
            _logger.LogError(ex, "Error calling Kimi API");
            return new ChatResponse { IsError = true, ErrorMessage = ex.Message };
        }
    }

    private static List<object> BuildMessages(ChatRequest request)
    {
        var messages = new List<object>();
        if (!string.IsNullOrEmpty(request.SystemPrompt))
            messages.Add(new { role = "system", content = request.SystemPrompt });

        foreach (var msg in request.Messages)
        {
            if (msg.Role == "assistant" && msg.ToolCalls?.Any() == true)
            {
                messages.Add(new
                {
                    role = "assistant",
                    content = string.IsNullOrEmpty(msg.Content) ? (string?)null : msg.Content,
                    tool_calls = msg.ToolCalls.Select(tc => new
                    {
                        id = tc.Id, type = "function",
                        function = new { name = tc.Name, arguments = JsonSerializer.Serialize(tc.Arguments) }
                    }).ToArray()
                });
            }
            else if (msg.Role == "tool")
            {
                messages.Add(new { role = "tool", tool_call_id = msg.ToolCallId, content = msg.Content });
            }
            else
            {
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
            _logger.LogError("Kimi stream error: {Status} - {Response}", response.StatusCode, errorBody);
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
                continue;
            }

            if (token != null)
                yield return token;
        }
    }

    private class KimiResponse
    {
        [JsonPropertyName("choices")] public List<KimiChoice>? Choices { get; set; }
        [JsonPropertyName("usage")] public KimiUsage? Usage { get; set; }
    }

    private class KimiChoice
    {
        [JsonPropertyName("message")] public KimiMessage? Message { get; set; }
    }

    private class KimiMessage
    {
        [JsonPropertyName("role")] public string? Role { get; set; }
        [JsonPropertyName("content")] public string? Content { get; set; }
        [JsonPropertyName("tool_calls")] public List<KimiToolCall>? ToolCalls { get; set; }
    }

    private class KimiToolCall
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("function")] public KimiFunction Function { get; set; } = new();
    }

    private class KimiFunction
    {
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("arguments")] public string Arguments { get; set; } = string.Empty;
    }

    private class KimiUsage
    {
        [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
        [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    }
}
