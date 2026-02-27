using Microsoft.Extensions.Logging;

namespace NETBrain.LLM;

public static class LLMFactory
{
    public static ILLMClient Create(LLMConfig config, ILoggerFactory loggerFactory)
    {
        return config.Provider.ToLower() switch
        {
            "kimi" => new KimiClient(config.ApiKey, config.Model ?? "kimi-latest", loggerFactory.CreateLogger<KimiClient>()),
            "openai" => new OpenAIClient(config.ApiKey, config.Model ?? "gpt-4", loggerFactory.CreateLogger<OpenAIClient>()),
            "claude" or "anthropic" => new ClaudeClient(config.ApiKey, config.Model ?? "claude-sonnet-4-6", loggerFactory.CreateLogger<ClaudeClient>()),
            _ => throw new ArgumentException($"Unknown provider: {config.Provider}")
        };
    }
}

public class LLMConfig
{
    public string Provider { get; set; } = "kimi"; // kimi, openai, claude
    public string ApiKey { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? BaseUrl { get; set; } // For custom endpoints
    public int MaxTokens { get; set; } = 4000;
}
