namespace AIMS.Web.Ui.Options;

public sealed class AiServiceApiOptions
{
    public const string SectionName = "AiServiceApi";

    /// <summary>
    /// Base URL of the running AIMS.Services Web API (e.g. http://localhost:5049).
    /// </summary>
    public string BaseUrl { get; set; } = "http://localhost:5049";

    /// <summary>
    /// Optional shared service key sent in X-Service-Key header (matches AIMS.Services ServiceAuth:ApiKey).
    /// </summary>
    public string? ServiceApiKey { get; set; }

    /// <summary>
    /// HTTP timeout for calls to AIMS.Services in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 60;
}
