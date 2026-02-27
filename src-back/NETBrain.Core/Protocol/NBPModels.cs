using System.Text.Json.Serialization;

namespace NETBrain.Core.Protocol;

public abstract class NBPMessage
{
    [JsonPropertyName("jsonrpc")] public string JsonRpc { get; set; } = "2.0";
    [JsonPropertyName("id")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Id { get; set; }
}

public class NBPRequest : NBPMessage
{
    [JsonPropertyName("method")] public string Method { get; set; } = string.Empty;
    [JsonPropertyName("params")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, object>? Params { get; set; }
}

public class NBPResponse : NBPMessage
{
    [JsonPropertyName("result")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public object? Result { get; set; }
    [JsonPropertyName("error")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NBPError? Error { get; set; }
}

public class NBPError
{
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("message")] public string Message { get; set; } = string.Empty;
}

public class NBPTool
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("inputSchema")] public NBPSchema InputSchema { get; set; } = new();
}

public class NBPSchema
{
    [JsonPropertyName("type")] public string Type { get; set; } = "object";
    [JsonPropertyName("properties")] public Dictionary<string, NBPProperty> Properties { get; set; } = new();
    [JsonPropertyName("required")] public List<string> Required { get; set; } = new();
}

public class NBPProperty
{
    [JsonPropertyName("type")] public string Type { get; set; } = "string";
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("enum")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Enum { get; set; }
}

public class NBPCapabilities
{
    [JsonPropertyName("tools")] public NBPToolsCapabilities? Tools { get; set; }
}

public class NBPToolsCapabilities
{
    [JsonPropertyName("listChanged")] public bool ListChanged { get; set; }
}

public class NBPServerInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "NETBrain";
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
    [JsonPropertyName("capabilities")] public NBPCapabilities Capabilities { get; set; } = new();
}

public static class NBPErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int ToolExecutionError = -32000;
}
