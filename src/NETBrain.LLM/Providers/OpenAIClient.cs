using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NETBrain.Core.Protocol;

namespace NETBrain.LLM;

public class OpenAIClient : BaseLLMClient
{
    public OpenAIClient(string apiKey, string model, ILogger<OpenAIClient> logger)
        : base("OpenAI", apiKey, model, "https://api.openai.com/v1/", logger)
    {
    }

    public override async Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default)
    {
        try
        {
            var messages = BuildMessages(request);
            var toolsPayload = BuildToolsPayload(tools);

            var payload = new
            {
                model = Model,
                messages = messages,
                temperature = request.Temperature,
                max_tokens = request.MaxTokens,
                tools = toolsPayload,
                tool_choice = tools.Any() ? "auto" : null
            };

            Logger.LogDebug("Sending request to OpenAI: {Model}", Model);

            var response = await HttpClient.PostAsJsonAsync("chat/completions", payload, ct);
            var responseJson = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                return CreateErrorResponse(response.StatusCode, responseJson);
            }

            var result = JsonSerializer.Deserialize<LLMResponseBase>(responseJson);
            var choice = result?.Choices?.FirstOrDefault();

            var usage = new UsageInfo
            {
                InputTokens = result?.Usage?.PromptTokens ?? 0,
                OutputTokens = result?.Usage?.CompletionTokens ?? 0
            };

            var toolCalls = ParseToolCalls(choice?.Message?.ToolCalls);

            return CreateSuccessResponse(
                choice?.Message?.Content,
                usage,
                toolCalls,
                choice?.FinishReason);
        }
        catch (Exception ex)
        {
            return HandleException(ex, "Chat");
        }
    }

    public override async IAsyncEnumerable<StreamToken> ChatStreamAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var messages = BuildMessages(request);

        var payload = new
        {
            model = Model,
            messages = messages,
            temperature = request.Temperature,
            max_tokens = request.MaxTokens,
            stream = true
        };

        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, "chat/completions");
        requestMessage.Content = JsonContent.Create(payload);
        requestMessage.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await HttpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            Logger.LogError("OpenAI streaming error: {Status} - {Body}", response.StatusCode, errorBody);
            yield return new StreamToken { IsComplete = true };
            yield break;
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        await foreach (var token in ProcessStreamAsync(reader, ct))
        {
            yield return token;
        }
    }

    private async IAsyncEnumerable<StreamToken> ProcessStreamAsync(StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]") break;

            StreamToken? token = null;
            
            // Handle parsing outside try-catch to avoid CS1626
            try
            {
                var chunk = JsonSerializer.Deserialize<LLMResponseBase>(data);
                var delta = chunk?.Choices?.FirstOrDefault()?.Delta;

                if (delta?.Content != null)
                {
                    token = new StreamToken { Content = delta.Content };
                }
            }
            catch (JsonException)
            {
                // Ignore malformed chunks
            }

            if (token != null)
            {
                yield return token;
            }
        }

        yield return new StreamToken { IsComplete = true };
    }
}
