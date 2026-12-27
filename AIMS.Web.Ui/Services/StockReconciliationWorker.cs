using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Services;

public sealed class StockReconciliationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StockReconciliationWorker> _logger;

    public StockReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<StockReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<StockReconciliationService>();
                var result = await service.RunDailyAsync(cancellationToken: stoppingToken);
                if (!result.AlreadyCompletedToday)
                {
                    _logger.LogInformation(
                        "Stock reconciliation JobRunId={JobRunId}: bucket discrepancies={BucketDiscrepancies}, product discrepancies={ProductDiscrepancies}, alerts opened={AlertsOpened}, resolved={AlertsResolved}.",
                        result.JobRunId,
                        result.BucketDiscrepancies,
                        result.ProductDiscrepancies,
                        result.AlertsOpened,
                        result.AlertsResolved);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Daily stock movement reconciliation failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
