using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Services;

public sealed class CheckoutReservationCleanupWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CheckoutReservationCleanupWorker> _logger;

    public CheckoutReservationCleanupWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<CheckoutReservationCleanupWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider
                    .GetRequiredService<CustomerCheckoutReservationService>();
                var released = await service.ReleaseExpiredAsync();
                if (released > 0)
                    _logger.LogInformation(
                        "Released {Count} expired SmartStock customer checkout reservations.",
                        released);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Customer checkout reservation cleanup failed.");
            }
        }
    }
}
