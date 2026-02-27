using NETBrain.Core.Protocol;

namespace NETBrain.Interactive.Agent;

/// <summary>
/// Wraps ToolRegistry with retry logic for transient failures.
/// </summary>
public class RobustToolExecutor
{
    private readonly ToolRegistry _tools;
    private const int MaxRetries = 3;
    private const int BaseDelayMs = 1000;

    public RobustToolExecutor(ToolRegistry tools)
    {
        _tools = tools;
    }

    /// <summary>
    /// Execute a tool with automatic retry on transient failures.
    /// </summary>
    public async Task<ToolResult> ExecuteWithRetryAsync(
        string toolName,
        Dictionary<string, object> parameters,
        CancellationToken ct = default)
    {
        ToolResult? lastResult = null;

        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                lastResult = await _tools.ExecuteAsync(toolName, parameters);

                if (lastResult.Success || !IsRetryableError(lastResult.Error))
                    return lastResult;

                if (attempt < MaxRetries)
                    await Task.Delay(BaseDelayMs * attempt, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (attempt >= MaxRetries || !IsRetryableError(ex.Message))
                {
                    return new ToolResult
                    {
                        Success = false,
                        Error = $"Failed after {attempt} attempts: {ex.Message}"
                    };
                }
                await Task.Delay(BaseDelayMs * attempt, ct);
            }
        }

        return lastResult ?? new ToolResult
        {
            Success = false,
            Error = $"Failed after {MaxRetries} attempts"
        };
    }

    /// <summary>
    /// Execute a tool once (no retry). Convenience wrapper.
    /// </summary>
    public Task<ToolResult> ExecuteAsync(string toolName, Dictionary<string, object> parameters)
        => _tools.ExecuteAsync(toolName, parameters);

    private static bool IsRetryableError(string? message)
    {
        if (string.IsNullOrEmpty(message)) return false;

        var lower = message.ToLowerInvariant();
        return lower.Contains("timeout")
            || lower.Contains("rate limit")
            || lower.Contains("too many requests")
            || lower.Contains("connection")
            || lower.Contains("temporarily")
            || lower.Contains("unavailable");
    }
}
