using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace NETBrain.LLM;

/// <summary>
/// HTTP DelegatingHandler that retries on rate-limit (429) and server overload (503/529)
/// with exponential backoff. Parses Retry-After header or extracts wait time from response body.
/// </summary>
public partial class RetryHandler : DelegatingHandler
{
    private readonly ILogger _logger;
    private const int MaxRetries = 4;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);

    public RetryHandler(ILogger logger, HttpMessageHandler? innerHandler = null) 
        : base(innerHandler ?? new SocketsHttpHandler())
    {
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage? response = null;

        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            // Clone the request for retries (original content stream is consumed)
            using var cloned = await CloneRequest(request);

            try
            {
                response = await base.SendAsync(
                    attempt == 0 ? request : cloned, cancellationToken);
            }
            catch (HttpRequestException ex) when (attempt < MaxRetries)
            {
                // Transient network error (connection reset, timeout, etc.) — retry
                _logger.LogWarning("Network error: {Message}. Retrying in {Delay}s (attempt {Attempt}/{Max})...",
                    ex.InnerException?.Message ?? ex.Message,
                    Math.Pow(2, attempt + 1), attempt + 1, MaxRetries);
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt + 1)), cancellationToken);
                continue;
            }

            if (!IsRetryable(response))
                return response;

            if (attempt == MaxRetries)
                break;

            var delay = await GetRetryDelay(response, attempt);

            _logger.LogWarning(
                "Rate limited ({Status}). Retrying in {Delay:F1}s (attempt {Attempt}/{Max})...",
                (int)response.StatusCode, delay.TotalSeconds, attempt + 1, MaxRetries);

            // Dispose the failed response before waiting
            response.Dispose();

            await Task.Delay(delay, cancellationToken);
        }

        return response!;
    }

    private static bool IsRetryable(HttpResponseMessage response)
    {
        return response.StatusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.ServiceUnavailable
            or (HttpStatusCode)529; // Overloaded (Anthropic)
    }

    private async Task<TimeSpan> GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        // 1. Try Retry-After header
        if (response.Headers.RetryAfter?.Delta is { } delta)
            return Clamp(delta);

        if (response.Headers.RetryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                return Clamp(wait);
        }

        // 2. Try to parse wait time from response body (OpenAI pattern: "Please try again in 8.166s")
        try
        {
            var body = await response.Content.ReadAsStringAsync();
            var match = RetryAfterPattern().Match(body);
            if (match.Success && double.TryParse(match.Groups[1].Value,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            {
                return Clamp(TimeSpan.FromSeconds(seconds + 0.5)); // small buffer
            }
        }
        catch
        {
            // Ignore parse errors
        }

        // 3. Exponential backoff: 2s, 4s, 8s, 16s
        var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
        return Clamp(backoff);
    }

    private static TimeSpan Clamp(TimeSpan delay)
    {
        if (delay < TimeSpan.FromSeconds(1)) return TimeSpan.FromSeconds(1);
        if (delay > MaxDelay) return MaxDelay;
        return delay;
    }

    private static async Task<HttpRequestMessage> CloneRequest(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri);

        // Copy headers
        foreach (var header in original.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        // Copy content
        if (original.Content != null)
        {
            var contentBytes = await original.Content.ReadAsByteArrayAsync();
            var newContent = new ByteArrayContent(contentBytes);

            foreach (var header in original.Content.Headers)
                newContent.Headers.TryAddWithoutValidation(header.Key, header.Value);

            clone.Content = newContent;
        }

        return clone;
    }

    [GeneratedRegex(@"try again in (\d+\.?\d*)s", RegexOptions.IgnoreCase)]
    private static partial Regex RetryAfterPattern();
}
