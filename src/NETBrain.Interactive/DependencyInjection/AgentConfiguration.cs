namespace NETBrain.Interactive.DependencyInjection;

/// <summary>
/// Configuration for the InteractiveAgent.
/// </summary>
public class AgentConfiguration
{
    public string WorkingDirectory { get; set; } = string.Empty;
    public bool SkipConfirmations { get; set; }
    public bool StrictTestMode { get; set; }
    public int MaxIterations { get; set; } = 30;
}
