namespace NETBrain.Interactive.DependencyInjection;

/// <summary>
/// Wrapper for optional services that may not be configured.
/// Works around DI limitations with nullable service types.
/// </summary>
public class OptionalService<T> where T : class
{
    public T? Value { get; }
    public bool HasValue => Value != null;

    public OptionalService(T? value)
    {
        Value = value;
    }
}
