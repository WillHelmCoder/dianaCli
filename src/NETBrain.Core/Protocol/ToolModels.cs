namespace NETBrain.Core.Protocol;

/// <summary>
/// Definition of a tool that can be called by the LLM.
/// </summary>
public class ToolDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ToolParameters Parameters { get; set; } = new();
}

/// <summary>
/// Parameters schema for a tool.
/// </summary>
public class ToolParameters
{
    public string Type { get; set; } = "object";
    public Dictionary<string, ToolProperty> Properties { get; set; } = new();
    public List<string> Required { get; set; } = new();
}

/// <summary>
/// Property definition for tool parameters.
/// </summary>
public class ToolProperty
{
    public string Type { get; set; } = "string";
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// A tool call requested by the LLM.
/// </summary>
public class ToolCall
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, object> Arguments { get; set; } = new();
}
