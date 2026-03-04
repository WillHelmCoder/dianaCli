using Microsoft.Extensions.Logging;

namespace NETBrain.LLM;

public static class LLMFactory
{
    public static ILLMClient Create(LLMConfig config, ILoggerFactory loggerFactory)
    {
        var doer = CreateSingleClient(config.Provider, config.ApiKey, config.Model, loggerFactory);

        // If AnalysisModel is configured and different from Model, wrap with escalation
        if (!string.IsNullOrEmpty(config.AnalysisModel)
            && !string.Equals(config.AnalysisModel, config.Model, StringComparison.OrdinalIgnoreCase))
        {
            var analyst = CreateSingleClient(config.Provider, config.ApiKey, config.AnalysisModel, loggerFactory);
            var policy = new EscalationPolicy();
            if (config.EscalationErrorThreshold > 0)
                policy.ErrorThreshold = config.EscalationErrorThreshold;

            var logger = loggerFactory.CreateLogger<EscalatingLLMClient>();
            logger.LogInformation("Escalation enabled: doer={Doer}, analyst={Analyst}", config.Model, config.AnalysisModel);
            return new EscalatingLLMClient(doer, analyst, policy, logger);
        }

        return doer;
    }

    private static ILLMClient CreateSingleClient(string provider, string apiKey, string? model, ILoggerFactory loggerFactory)
    {
        return provider.ToLower() switch
        {
            "kimi" => new KimiClient(apiKey, model ?? "kimi-k2-turbo-preview", loggerFactory.CreateLogger<KimiClient>()),
            "openai" => new OpenAIClient(apiKey, model ?? "gpt-4", loggerFactory.CreateLogger<OpenAIClient>()),
            "claude" or "anthropic" => new ClaudeClient(apiKey, model ?? "claude-sonnet-4-6", loggerFactory.CreateLogger<ClaudeClient>()),
            _ => throw new ArgumentException($"Unknown provider: {provider}")
        };
    }
}

public class LLMConfig
{
    public string Provider { get; set; } = "kimi"; // kimi, openai, claude
    public string ApiKey { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? AnalysisModel { get; set; } // Thinker model for analysis/planning
    public string? BaseUrl { get; set; } // For custom endpoints
    public int MaxTokens { get; set; } = 4000;
    public int EscalationErrorThreshold { get; set; } // 0 = default (3)
}
