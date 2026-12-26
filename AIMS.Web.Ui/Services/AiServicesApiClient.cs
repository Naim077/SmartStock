using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AIMS.Web.Ui.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AIMS.Web.Ui.Services;

/// <summary>
/// HTTP client that delegates all AI Assistant operations to the AIMS.Services Web API.
/// </summary>
public sealed class AiServicesApiClient : IAiAssistantService
{
    private const string ServiceKeyHeader = "X-Service-Key";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiServiceApiOptions _options;
    private readonly ILogger<AiServicesApiClient> _logger;

    public AiServicesApiClient(
        IHttpClientFactory httpClientFactory,
        IOptions<AiServiceApiOptions> options,
        ILogger<AiServicesApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<AiAssistantStatus> GetStatusAsync(
        Guid userId,
        bool isOwner,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/status?userId={Uri.EscapeDataString(userId.ToString())}&isOwner={isOwner.ToString().ToLowerInvariant()}";
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return OfflineStatus($"AIMS.Services returned HTTP {(int)response.StatusCode} while checking AI status.");

            var status = await response.Content.ReadFromJsonAsync<AiAssistantStatus>(JsonOptions, cancellationToken);
            return status ?? OfflineStatus("AIMS.Services returned an empty status response.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not reach AIMS.Services AI API at {BaseUrl}", _options.BaseUrl);
            return OfflineStatus($"Cannot reach AIMS.Services API at {_options.BaseUrl}. Start AIMS.Services and refresh this page.");
        }
    }

    public async Task<AiAssistantResponse> AskAsync(
        AiAssistantRequest request,
        CancellationToken cancellationToken = default)
    {
        var sessionId = request.SessionId ?? Guid.NewGuid();
        try
        {
            var client = CreateClient();
            var payload = new
            {
                userId = request.UserId,
                isOwner = request.IsOwner,
                sessionId = request.SessionId,
                question = request.Question,
                history = request.History
            };

            using var response = await client.PostAsJsonAsync("api/ai/ask", payload, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                return new AiAssistantResponse(
                    null, sessionId, "Forbidden", null, null, null, 0, 0, 0,
                    "FORBIDDEN", "You do not have permission to continue this conversation.", DateTime.UtcNow, []);
            }

            if (!response.IsSuccessStatusCode)
            {
                var err = await TryReadErrorMessageAsync(response, cancellationToken)
                    ?? $"AIMS.Services returned HTTP {(int)response.StatusCode}.";
                return new AiAssistantResponse(
                    null, sessionId, "Failed", null, null, null, 0, 0, 0,
                    $"SERVICE_HTTP_{(int)response.StatusCode}", err, DateTime.UtcNow, []);
            }

            var result = await response.Content.ReadFromJsonAsync<AiAssistantResponse>(JsonOptions, cancellationToken);
            return result ?? new AiAssistantResponse(
                null, sessionId, "Failed", null, null, null, 0, 0, 0,
                "EMPTY_SERVICE_RESPONSE", "AIMS.Services returned an empty response.", DateTime.UtcNow, []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to call AIMS.Services /api/ai/ask at {BaseUrl}", _options.BaseUrl);
            return new AiAssistantResponse(
                null, sessionId, "Failed", null, null, null, 0, 0, 0,
                "SERVICE_UNREACHABLE",
                $"Cannot reach AIMS.Services API at {_options.BaseUrl}. Ensure AIMS.Services is running and try again.",
                DateTime.UtcNow, []);
        }
    }

    public async Task<List<AiSessionSummaryDto>> GetSessionsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/sessions?userId={Uri.EscapeDataString(userId.ToString())}";
            var result = await client.GetFromJsonAsync<List<AiSessionSummaryDto>>(url, JsonOptions, cancellationToken);
            return result ?? [];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to load chat sessions from AIMS.Services at {BaseUrl}", _options.BaseUrl);
            return [];
        }
    }

    public async Task<AiSessionDetailDto?> GetSessionAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/sessions/{sessionId}?userId={Uri.EscapeDataString(userId.ToString())}";
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadFromJsonAsync<AiSessionDetailDto>(JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to load session {SessionId} from AIMS.Services", sessionId);
            return null;
        }
    }

    public async Task<AiDeleteResult> DeleteSessionAsync(
        Guid sessionId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/sessions/{sessionId}?userId={Uri.EscapeDataString(userId.ToString())}";
            using var response = await client.DeleteAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new AiDeleteResult(true, (int)response.StatusCode);

            var msg = await TryReadErrorMessageAsync(response, cancellationToken)
                ?? "The conversation could not be deleted.";
            return new AiDeleteResult(false, (int)response.StatusCode, msg);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to delete session {SessionId} via AIMS.Services", sessionId);
            return new AiDeleteResult(false, 503, $"Cannot reach AIMS.Services API at {_options.BaseUrl}.");
        }
    }

    public async Task<AiChatDetailDto?> GetChatDetailAsync(
        long chatLogId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/chats/{chatLogId}?userId={Uri.EscapeDataString(userId.ToString())}";
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadFromJsonAsync<AiChatDetailDto>(JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to load chat {ChatLogId} from AIMS.Services", chatLogId);
            return null;
        }
    }

    public async Task<AiDeleteResult> DeleteChatAsync(
        long chatLogId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var client = CreateClient();
            var url = $"api/ai/chats/{chatLogId}?userId={Uri.EscapeDataString(userId.ToString())}";
            using var response = await client.DeleteAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
                return new AiDeleteResult(true, (int)response.StatusCode);

            var msg = await TryReadErrorMessageAsync(response, cancellationToken)
                ?? "The conversation could not be deleted.";
            return new AiDeleteResult(false, (int)response.StatusCode, msg);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Failed to delete chat {ChatLogId} via AIMS.Services", chatLogId);
            return new AiDeleteResult(false, 503, $"Cannot reach AIMS.Services API at {_options.BaseUrl}.");
        }
    }

    private HttpClient CreateClient()
    {
        var client = _httpClientFactory.CreateClient("AiServicesApi");
        var baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? "http://localhost:5049"
            : _options.BaseUrl.Trim().TrimEnd('/') + "/";
        client.BaseAddress = new Uri(baseUrl);
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 10, 120));

        client.DefaultRequestHeaders.Remove(ServiceKeyHeader);
        if (!string.IsNullOrWhiteSpace(_options.ServiceApiKey))
        {
            client.DefaultRequestHeaders.Add(ServiceKeyHeader, _options.ServiceApiKey.Trim());
        }

        return client;
    }

    private static AiAssistantStatus OfflineStatus(string message) =>
        new(
            IsReady: false,
            EnabledInSettings: true,
            HasSettingsRow: false,
            HasApiKey: false,
            ApiKeySource: "none",
            MaskedApiKeyHint: null,
            Provider: "—",
            Model: "—",
            BaseUrl: null,
            RequestsPerMinuteLimit: 0,
            MonthlyTokenBudget: 0,
            MonthlyTokensUsed: 0,
            AccessibleWarehouses: [],
            StatusMessage: message);

    private static async Task<string?> TryReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("errorMessage", out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
        }
        catch { }
        return null;
    }
}
