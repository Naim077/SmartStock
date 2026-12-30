namespace AIMS.Web.Ui.Services;

public interface IAimsMlClient
{
    Task<MlHealthResponseDto?> GetHealthAsync(CancellationToken cancellationToken = default);

    Task<MlForecastResponseDto?> ForecastAsync(
        MlForecastRequestDto request,
        CancellationToken cancellationToken = default);
}
