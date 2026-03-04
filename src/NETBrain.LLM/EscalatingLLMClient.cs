using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using NETBrain.Core.Protocol;

namespace NETBrain.LLM;

/// <summary>
/// Decorator that wraps two ILLMClient instances (doer + analyst) from the same provider.
/// Automatically selects the analyst model for planning/analysis requests and escalates
/// to it after consecutive errors. De-escalates back to doer after success.
/// </summary>
public class EscalatingLLMClient : ILLMClient
{
    private readonly ILLMClient _doer;
    private readonly ILLMClient _analyst;
    private readonly EscalationPolicy _policy;
    private readonly ILogger _logger;

    private int _consecutiveErrors;
    private bool _isEscalated;

    public EscalatingLLMClient(
        ILLMClient doer,
        ILLMClient analyst,
        EscalationPolicy policy,
        ILogger logger)
    {
        _doer = doer;
        _analyst = analyst;
        _policy = policy;
        _logger = logger;
    }

    public string ProviderName
    {
        get
        {
            var active = _isEscalated ? _analyst : _doer;
            return $"{active.ProviderName}{(_isEscalated ? " [escalated]" : "")}";
        }
    }

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        var client = SelectClient(request);
        var response = await client.ChatAsync(request, ct);
        TrackResult(response);
        return response;
    }

    public async Task<ChatResponse> ChatWithToolsAsync(ChatRequest request, List<ToolDefinition> tools, CancellationToken ct = default)
    {
        var client = SelectClient(request);
        var response = await client.ChatWithToolsAsync(request, tools, ct);
        TrackResult(response);
        return response;
    }

    /// <summary>
    /// Streaming always uses the doer model for cost efficiency.
    /// </summary>
    public IAsyncEnumerable<StreamToken> ChatStreamAsync(ChatRequest request, CancellationToken ct = default)
    {
        return _doer.ChatStreamAsync(request, ct);
    }

    private ILLMClient SelectClient(ChatRequest request)
    {
        // Check for escalation keywords in system prompt
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            foreach (var keyword in _policy.EscalationKeywords)
            {
                if (request.SystemPrompt.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogDebug("Escalating to analyst: keyword '{Keyword}' found in system prompt", keyword);
                    return _analyst;
                }
            }
        }

        // Check for error-based escalation
        if (_consecutiveErrors >= _policy.ErrorThreshold)
        {
            if (!_isEscalated)
            {
                _logger.LogInformation("Escalating to analyst after {Errors} consecutive errors", _consecutiveErrors);
                _isEscalated = true;
            }
            return _analyst;
        }

        return _doer;
    }

    private void TrackResult(ChatResponse response)
    {
        if (response.IsError)
        {
            _consecutiveErrors++;
            _logger.LogDebug("Consecutive errors: {Count}/{Threshold}", _consecutiveErrors, _policy.ErrorThreshold);
        }
        else
        {
            if (_isEscalated && _policy.AutoDeescalate)
            {
                _logger.LogInformation("De-escalating back to doer after successful response");
                _isEscalated = false;
            }
            _consecutiveErrors = 0;
        }
    }
}
