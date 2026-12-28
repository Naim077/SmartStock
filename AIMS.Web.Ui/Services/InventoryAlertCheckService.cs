using System.Data;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Services;

public sealed class InventoryAlertCheckResult
{
    public long JobRunId { get; init; }
    public bool AlreadyCompleted { get; init; }
    public int LowStockConditions { get; init; }
    public int ExpiringBatches { get; init; }
    public int AlertsOpened { get; init; }
    public int AlertsResolved { get; init; }
}

public sealed class InventoryAlertCheckService
{
    private const string JobType = "InventoryAlertCheck";
    private const string LowStockKind = "LowStock";
    private const string ExpiryKind = "ExpiringBatch";

    private readonly ApplicationDbContext _db;
    private readonly ILogger<InventoryAlertCheckService> _logger;
    private readonly IConfiguration _configuration;

    public InventoryAlertCheckService(
        ApplicationDbContext db,
        ILogger<InventoryAlertCheckService> logger,
        IConfiguration configuration)
    {
        _db = db;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task<InventoryAlertCheckResult> RunDailyAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var jobKey = $"{JobType}:{now:yyyyMMdd}";
        var job = await ClaimJobAsync(jobKey, now, force, cancellationToken);
        if (job == null)
            return new InventoryAlertCheckResult { AlreadyCompleted = true };

        try
        {
            var expiryWarningDays = Math.Clamp(
                _configuration.GetValue("InventoryAlerts:ExpiryWarningDays", 30), 1, 365);

            var lowStockRows = await (
                from balance in _db.ProductStockBalances.AsNoTracking()
                join product in _db.Products.AsNoTracking()
                    on balance.ProductId equals product.ProductId
                join warehouse in _db.Warehouses.AsNoTracking()
                    on balance.WarehouseId equals warehouse.WarehouseId
                where product.IsActive && warehouse.IsActive &&
                      balance.Quantity <= product.ManualReorderPoint
                select new
                {
                    balance.WarehouseId, balance.ProductId, balance.Quantity,
                    product.Name, product.Sku, product.BaseUnit, product.ManualReorderPoint
                }).ToListAsync(cancellationToken);

            var expiryCutoff = now.Date.AddDays(expiryWarningDays);
            var expiryRows = await (
                from batch in _db.ProductBatches.AsNoTracking()
                join product in _db.Products.AsNoTracking()
                    on batch.ProductId equals product.ProductId
                join warehouse in _db.Warehouses.AsNoTracking()
                    on batch.WarehouseId equals warehouse.WarehouseId
                join balance in _db.StockBalances.AsNoTracking()
                    on new { batch.ProductBatchId, batch.ProductId }
                    equals new { balance.ProductBatchId, balance.ProductId }
                where product.IsActive && product.ExpiryTracked && warehouse.IsActive &&
                      batch.ExpiryDate.HasValue && batch.ExpiryDate.Value.Date <= expiryCutoff &&
                      balance.Bucket == "Available" && balance.Quantity > 0m
                select new
                {
                    batch.ProductBatchId, batch.ProductId, batch.WarehouseId, batch.BatchNumber,
                    ExpiryDate = batch.ExpiryDate!.Value, balance.Quantity,
                    product.Name, product.Sku, product.BaseUnit
                }).ToListAsync(cancellationToken);

            var conditions = new List<AlertCondition>(lowStockRows.Count + expiryRows.Count);
            foreach (var row in lowStockRows)
            {
                var isOutOfStock = row.Quantity <= 0m;
                conditions.Add(new AlertCondition(
                    $"LowStock:{row.WarehouseId}:{row.ProductId}",
                    LowStockKind,
                    isOutOfStock ? "High" : "Medium",
                    row.ProductId,
                    null,
                    isOutOfStock
                        ? $"{row.Name} ({row.Sku}) is out of stock at warehouse {row.WarehouseId}. Current quantity: {row.Quantity:N2} {row.BaseUnit}; reorder point: {row.ManualReorderPoint:N2}."
                        : $"{row.Name} ({row.Sku}) is below its reorder point at warehouse {row.WarehouseId}. Current quantity: {row.Quantity:N2} {row.BaseUnit}; reorder point: {row.ManualReorderPoint:N2}."));
            }

            foreach (var row in expiryRows)
            {
                var daysRemaining = (row.ExpiryDate.Date - now.Date).Days;
                var severity = daysRemaining < 0 ? "Critical" : daysRemaining <= 7 ? "High" : "Medium";
                var batchLabel = string.IsNullOrWhiteSpace(row.BatchNumber)
                    ? $"batch {row.ProductBatchId}" : $"batch {row.BatchNumber}";
                conditions.Add(new AlertCondition(
                    $"ExpiryBatch:{row.ProductBatchId}",
                    ExpiryKind,
                    severity,
                    row.ProductId,
                    row.ProductBatchId,
                    daysRemaining < 0
                        ? $"{row.Name} ({row.Sku}) {batchLabel} expired on {row.ExpiryDate:yyyy-MM-dd}. Available quantity: {row.Quantity:N2} {row.BaseUnit}."
                        : $"{row.Name} ({row.Sku}) {batchLabel} expires on {row.ExpiryDate:yyyy-MM-dd} ({daysRemaining} day(s) remaining). Available quantity: {row.Quantity:N2} {row.BaseUnit}."));
            }

            var activeKeys = conditions.Select(x => x.ConditionKey).ToHashSet(StringComparer.Ordinal);
            var opened = 0;
            var resolved = 0;
            await using (var tx = await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken))
            {
                var activeAlerts = await _db.Alerts
                    .FromSqlInterpolated(
                        $"SELECT * FROM [ss].[Alert] WITH (UPDLOCK,HOLDLOCK) WHERE [AlertKind] IN ({LowStockKind},{ExpiryKind}) AND [ResolvedUtc] IS NULL")
                    .ToListAsync(cancellationToken);

                var activeByKey = activeAlerts
                    .GroupBy(x => x.ConditionKey, StringComparer.Ordinal)
                    .ToDictionary(
                        x => x.Key,
                        x => x.OrderByDescending(y => y.LastObservedUtc).First(),
                        StringComparer.Ordinal);

                foreach (var condition in conditions)
                {
                    if (activeByKey.TryGetValue(condition.ConditionKey, out var alert))
                    {
                        alert.LastObservedUtc = now;
                        alert.JobRunId = job.JobRunId;
                        alert.SafeMessage = condition.SafeMessage;
                        alert.Severity = condition.Severity;
                        continue;
                    }

                    _db.Alerts.Add(new Alert
                    {
                        ConditionKey = condition.ConditionKey,
                        AlertKind = condition.AlertKind,
                        Severity = condition.Severity,
                        ProductId = condition.ProductId,
                        ProductBatchId = condition.ProductBatchId,
                        JobRunId = job.JobRunId,
                        SafeMessage = condition.SafeMessage,
                        RaisedUtc = now,
                        LastObservedUtc = now
                    });
                    opened++;
                }

                foreach (var alert in activeAlerts.Where(x => !activeKeys.Contains(x.ConditionKey)))
                {
                    alert.ResolvedUtc = now;
                    alert.LastObservedUtc = now;
                    resolved++;
                }

                job.Status = "Succeeded";
                job.CompletedUtc = now;
                job.LastSuccessUtc = now;
                job.CheckpointJson = JsonSerializer.Serialize(new
                {
                    CheckedUtc = now,
                    ExpiryWarningDays = expiryWarningDays,
                    LowStockConditions = lowStockRows.Count,
                    ExpiringBatches = expiryRows.Count,
                    AlertsOpened = opened,
                    AlertsResolved = resolved
                });
                await _db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
            }

            _logger.LogInformation(
                "Inventory alert check completed. JobRunId={JobRunId}, LowStock={LowStock}, ExpiringBatches={ExpiringBatches}, Opened={Opened}, Resolved={Resolved}.",
                job.JobRunId, lowStockRows.Count, expiryRows.Count, opened, resolved);

            return new InventoryAlertCheckResult
            {
                JobRunId = job.JobRunId,
                LowStockConditions = lowStockRows.Count,
                ExpiringBatches = expiryRows.Count,
                AlertsOpened = opened,
                AlertsResolved = resolved
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Inventory alert check failed for JobRunId={JobRunId}.", job.JobRunId);
            _db.ChangeTracker.Clear();
            var failedJob = await _db.JobRuns.SingleOrDefaultAsync(
                x => x.JobRunId == job.JobRunId, cancellationToken);
            if (failedJob != null)
            {
                failedJob.Status = "Failed";
                failedJob.CompletedUtc = DateTime.UtcNow;
                failedJob.SafeErrorCode = "InventoryAlertCheckFailed";
                failedJob.SafeErrorMessage =
                    "The scheduled inventory alert check failed. Review application logs; stock balances were not changed.";
                await _db.SaveChangesAsync(cancellationToken);
            }
            throw;
        }
    }

    private async Task<JobRun?> ClaimJobAsync(
        string jobKey, DateTime now, bool force, CancellationToken cancellationToken)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        var job = await _db.JobRuns
            .FromSqlInterpolated(
                $"SELECT * FROM [ss].[JobRun] WITH (UPDLOCK,HOLDLOCK) WHERE [JobType]={JobType} AND [JobKey]={jobKey}")
            .SingleOrDefaultAsync(cancellationToken);

        if (job?.Status == "Succeeded" && !force)
        {
            await tx.CommitAsync(cancellationToken);
            return null;
        }

        if (job == null)
        {
            job = new JobRun { JobType = JobType, JobKey = jobKey, Status = "Queued", QueuedUtc = now };
            _db.JobRuns.Add(job);
        }
        job.Status = "Running";
        job.StartedUtc = now;
        job.CompletedUtc = null;
        job.AttemptCount++;
        job.SafeErrorCode = null;
        job.SafeErrorMessage = null;
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return job;
    }

    private sealed record AlertCondition(
        string ConditionKey, string AlertKind, string Severity,
        long ProductId, long? ProductBatchId, string SafeMessage);
}
