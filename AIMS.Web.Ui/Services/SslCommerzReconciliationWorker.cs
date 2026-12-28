using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Services;

public sealed class SslCommerzReconciliationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SslCommerzReconciliationWorker> _logger;

    public SslCommerzReconciliationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<SslCommerzReconciliationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<SslCommerzReconciliationService>();
                var count = await service.ReconcilePendingAsync(stoppingToken);
                if (count > 0)
                    _logger.LogInformation("SSLCommerz reconciliation updated {Count} payment records.", count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Scheduled SSLCommerz reconciliation failed.");
            }
        }
    }
}
