namespace NETBrain.Plugins.Contracts;

public interface IPlugin
{
    string Name { get; }
    string Version { get; }
    Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default);
}

[AttributeUsage(AttributeTargets.Class)]
public class NETBrainPluginAttribute(string name, string version) : Attribute
{
    public string Name { get; } = name;
    public string Version { get; } = version;
}
