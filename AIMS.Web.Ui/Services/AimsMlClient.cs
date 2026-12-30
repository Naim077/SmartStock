using System.Net.Http.Json;
using AIMS.Web.Ui.Options;
using Microsoft.Extensions.Options;

namespace AIMS.Web.Ui.Services;

public sealed class AimsMlClient : IAimsMlClient
{
    private readonly HttpClient _httpClient;
    private readonly DemandForecastOptions _options;
    private readonly ILogger<AimsMlClient> _logger;

    public AimsMlClient(
        HttpClient httpClient,
        IOptions<DemandForecastOptions> options,
        ILogger<AimsMlClient> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;

        var baseUrl = string.IsNullOrWhiteSpace(_options.MlServiceBaseUrl)
            ? "http://localhost:8000"
            : _options.MlServiceBaseUrl.TrimEnd('/');
        _httpClient.BaseAddress = new Uri(baseUrl + "/");
        _httpClient.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 2, 120));

        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _httpClient.DefaultRequestHeaders.Remove("X-API-Key");
            _httpClient.DefaultRequestHeaders.Add("X-API-Key", _options.ApiKey);
        }
    }

    public async Task<MlHealthResponseDto?> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<MlHealthResponseDto>("health", cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "AIMS.ML FastAPI health check failed.");
            return null;
        }
    }

    public async Task<MlForecastResponseDto?> ForecastAsync(
        MlForecastRequestDto request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync("api/v1/forecast", request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogWarning(
                    "AIMS.ML forecast returned HTTP {StatusCode} for product {ProductId}: {Body}",
                    (int)response.StatusCode,
                    request.ProductId,
                    body);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<MlForecastResponseDto>(cancellationToken: cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "AIMS.ML forecast request failed for product {ProductId}.", request.ProductId);
            return null;
        }
    }
}
