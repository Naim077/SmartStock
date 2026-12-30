namespace AIMS.Services.Options;

public class AiAssistantOptions
{
    public const string SectionName = "AiAssistant";

    /// <summary>
    /// Provider identifier: "gemini" (default), "openai", or "openai-compatible".
    /// </summary>
    public string Provider { get; set; } = "gemini";

    /// <summary>
    /// Model name (e.g. "gemini-3.5-flash-lite", "gemini-3.8-flash", "gpt-4o-mini").
    /// </summary>
    public string Model { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>
    /// Optional API key override. Prefer setting via User Secrets or environment variables
    /// (AiAssistant__ApiKey, GEMINI_API_KEY, OPENAI_API_KEY, or AI_API_KEY).
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Optional custom endpoint base URL for "openai-compatible" providers
    /// (e.g. https://api.groq.com/openai/v1 or https://openrouter.ai/api/v1).
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// HTTP timeout per LLM API call in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 45;

    /// <summary>
    /// Maximum tokens requested for each assistant completion.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 1200;

    /// <summary>
    /// Sampling temperature (0.0 to 1.0). Lower values favor factual inventory summaries.
    /// </summary>
    public double Temperature { get; set; } = 0.2;

    /// <summary>
    /// Maximum tool-calling iterations allowed per user question.
    /// </summary>
    public int MaxToolRounds { get; set; } = 4;

    /// <summary>
    /// Fallback per-user rate limit when BusinessSettings.LlmRequestsPerMinute is 0.
    /// </summary>
    public int DefaultRequestsPerMinute { get; set; } = 15;
}
