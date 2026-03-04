namespace NETBrain.LLM;

public class EscalationPolicy
{
    public int ErrorThreshold { get; set; } = 3;
    public bool AutoDeescalate { get; set; } = true;
    public HashSet<string> EscalationKeywords { get; set; } = new(StringComparer.OrdinalIgnoreCase) { "architect" };
}
