using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NETBrain.Core.Protocol;

public class ProtocolHandler
{
    private readonly Dictionary<string, IToolHandler> _tools = new();
    private readonly ILogger<ProtocolHandler> _logger;
    private readonly JsonSerializerOptions _jsonOptions;

    public ProtocolHandler(ILogger<ProtocolHandler> logger)
    {
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    }

    public void RegisterTool(IToolHandler tool) { _tools[tool.Name] = tool; _logger.LogInformation("Tool: {Name}", tool.Name); }

    public async Task<string> ProcessMessageAsync(string messageJson, CancellationToken ct = default)
    {
        try
        {
            var request = JsonSerializer.Deserialize<NBPRequest>(messageJson, _jsonOptions);
            if (request == null) return CreateError(null, NBPErrorCodes.ParseError, "Parse error");

            var result = request.Method switch
            {
                "initialize" => new { protocolVersion = "2024-11-05", serverInfo = new NBPServerInfo() },
                "tools/list" => new { tools = _tools.Values.Select(t => new NBPTool { Name = t.Name, Description = t.Description, InputSchema = t.InputSchema }) },
                "tools/call" => await HandleToolCall(request, ct),
                _ => throw new NBPException(NBPErrorCodes.MethodNotFound, $"Method: {request.Method}")
            };
            return CreateSuccess(request.Id, result);
        }
        catch (NBPException ex) { return CreateError(null, ex.ErrorCode, ex.Message); }
        catch (Exception ex) { return CreateError(null, NBPErrorCodes.InternalError, ex.Message); }
    }

    private async Task<object> HandleToolCall(NBPRequest request, CancellationToken ct)
    {
        var toolName = GetParamString(request.Params, "name");
        if (string.IsNullOrEmpty(toolName) || !_tools.TryGetValue(toolName, out var tool))
            throw new NBPException(NBPErrorCodes.MethodNotFound, $"Tool: {toolName}");
        var args = GetParamDict(request.Params, "arguments");
        var toolResult = await tool.ExecuteAsync(args, ct);
        var text = toolResult.Success ? toolResult.Content : toolResult.Error ?? "Unknown error";
        return new { content = new[] { new { type = "text", text } }, isError = !toolResult.Success };
    }

    private static string? GetParamString(Dictionary<string, object>? param, string key)
    {
        if (param == null || !param.TryGetValue(key, out var value)) return null;
        if (value is JsonElement je) return je.GetString();
        return value?.ToString();
    }

    private static Dictionary<string, object> GetParamDict(Dictionary<string, object>? param, string key)
    {
        if (param == null || !param.TryGetValue(key, out var value)) return new();
        if (value is JsonElement je && je.ValueKind == JsonValueKind.Object)
        {
            var dict = new Dictionary<string, object>();
            foreach (var prop in je.EnumerateObject())
                dict[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString()!,
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => prop.Value.GetRawText()
                };
            return dict;
        }
        return value as Dictionary<string, object> ?? new();
    }

    private string CreateSuccess(string? id, object result) => JsonSerializer.Serialize(new NBPResponse { Id = id, Result = result }, _jsonOptions);
    private string CreateError(string? id, int code, string msg) => JsonSerializer.Serialize(new NBPResponse { Id = id, Error = new NBPError { Code = code, Message = msg } }, _jsonOptions);
}

public class NBPException : Exception { public int ErrorCode { get; } public NBPException(int code, string msg) : base(msg) { ErrorCode = code; } }
