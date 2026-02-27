using NETBrain.Core.Protocol;

namespace NETBrain.Interactive;

public class ToolRegistry
{
    private readonly Dictionary<string, IToolHandler> _tools = new();

    public void Register(IToolHandler tool) => _tools[tool.Name] = tool;

    public Task<ToolResult> ExecuteAsync(string name, Dictionary<string, object> parameters)
    {
        if (!_tools.TryGetValue(name, out var tool))
            return Task.FromResult(new ToolResult { Success = false, Error = "Tool not found: " + name });
        
        return tool.ExecuteAsync(parameters);
    }

    public IEnumerable<IToolHandler> GetAll() => _tools.Values;
}
