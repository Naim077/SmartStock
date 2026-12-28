using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Services;

public sealed class InventoryAlertCheckWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InventoryAlertCheckWorker> _logger;

    public InventoryAlertCheckWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<InventoryAlertCheckWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<InventoryAlertCheckService>();
                var result = await service.RunDailyAsync(cancellationToken: stoppingToken);
                if (!result.AlreadyCompleted)
                {
                    _logger.LogInformation(
                        "Inventory alert job {JobRunId}: low-stock={LowStock}, expiry={Expiry}, opened={Opened}, resolved={Resolved}.",
                        result.JobRunId, result.LowStockConditions, result.ExpiringBatches,
                        result.AlertsOpened, result.AlertsResolved);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Scheduled low-stock and expiry alert check failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
