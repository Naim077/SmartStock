using System.Data;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Services;

public sealed class StockReconciliationResult
{
    public long JobRunId { get; init; }
    public bool AlreadyCompletedToday { get; init; }
    public int BucketDiscrepancies { get; init; }
    public int ProductDiscrepancies { get; init; }
    public int AlertsOpened { get; init; }
    public int AlertsResolved { get; init; }
}

public sealed class StockReconciliationService
{
    private const string JobType = "StockReconciliation";
    private readonly ApplicationDbContext _db;
    private readonly ILogger<StockReconciliationService> _logger;

    public StockReconciliationService(
        ApplicationDbContext db,
        ILogger<StockReconciliationService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<StockReconciliationResult> RunDailyAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var jobKey = $"{JobType}:{now:yyyyMMdd}";
        JobRun job;

        await using (var jobTransaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken))
        {
            job = await _db.JobRuns
                .FromSqlInterpolated($"SELECT * FROM [ss].[JobRun] WITH (UPDLOCK, HOLDLOCK) WHERE [JobType] = {JobType} AND [JobKey] = {jobKey}")
                .SingleOrDefaultAsync(cancellationToken) ?? new JobRun
                {
                    JobType = JobType,
                    JobKey = jobKey,
                    Status = "Queued",
                    QueuedUtc = now
                };

            if (!force && job.JobRunId != 0 && job.Status == "Succeeded")
            {
                await jobTransaction.CommitAsync(cancellationToken);
                return new StockReconciliationResult
                {
                    JobRunId = job.JobRunId,
                    AlreadyCompletedToday = true
                };
            }

            if (job.JobRunId == 0)
                _db.JobRuns.Add(job);

            job.Status = "Running";
            job.StartedUtc = now;
            job.CompletedUtc = null;
            job.AttemptCount++;
            job.SafeErrorCode = null;
            job.SafeErrorMessage = null;
            await _db.SaveChangesAsync(cancellationToken);
            await jobTransaction.CommitAsync(cancellationToken);
        }

        try
        {
            var expectedBuckets = await _db.StockMovements.AsNoTracking()
                .GroupBy(x => new { x.ProductBatchId, x.Bucket })
                .Select(g => new
                {
                    g.Key.ProductBatchId,
                    g.Key.Bucket,
                    Quantity = g.Sum(x => x.QuantityDelta)
                }).ToListAsync(cancellationToken);

            var actualBuckets = await _db.StockBalances.AsNoTracking()
                .Select(x => new { x.ProductBatchId, x.Bucket, x.ProductId, x.Quantity })
                .ToListAsync(cancellationToken);

            var expectedBucketMap = expectedBuckets.ToDictionary(
                x => BucketKey(x.ProductBatchId, x.Bucket), x => x.Quantity, StringComparer.OrdinalIgnoreCase);
            var actualBucketMap = actualBuckets.ToDictionary(
                x => BucketKey(x.ProductBatchId, x.Bucket), x => x.Quantity, StringComparer.OrdinalIgnoreCase);
            var batchProducts = await _db.ProductBatches.AsNoTracking()
                .ToDictionaryAsync(x => x.ProductBatchId, x => x.ProductId, cancellationToken);

            var expectedProductRows = await (
                from movement in _db.StockMovements.AsNoTracking()
                join batch in _db.ProductBatches.AsNoTracking()
                    on movement.ProductBatchId equals batch.ProductBatchId
                group movement by new { batch.WarehouseId, movement.ProductId } into g
                select new
                {
                    g.Key.WarehouseId,
                    g.Key.ProductId,
                    Quantity = g.Sum(x => x.QuantityDelta),
                    InventoryValue = g.Sum(x => x.ValueDelta)
                }).ToListAsync(cancellationToken);

            var actualProducts = await _db.ProductStockBalances.AsNoTracking()
                .Select(x => new
                {
                    x.WarehouseId,
                    x.ProductId,
                    x.Quantity,
                    x.InventoryValue
                }).ToListAsync(cancellationToken);

            var expectedProductMap = expectedProductRows.ToDictionary(
                x => ProductKey(x.WarehouseId, x.ProductId),
                x => (x.Quantity, x.InventoryValue));
            var actualProductMap = actualProducts.ToDictionary(
                x => ProductKey(x.WarehouseId, x.ProductId),
                x => (x.Quantity, x.InventoryValue));

            var discrepancies = new List<ReconciliationDiscrepancy>();
            var bucketKeys = expectedBucketMap.Keys.Union(actualBucketMap.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var key in bucketKeys)
            {
                var expected = Money(expectedBucketMap.GetValueOrDefault(key));
                var actual = Money(actualBucketMap.GetValueOrDefault(key));
                if (expected == actual)
                    continue;

                var parsed = key.Split('|');
                var batchId = long.Parse(parsed[0], System.Globalization.CultureInfo.InvariantCulture);
                var bucket = parsed[1];
                var productId = batchProducts.GetValueOrDefault(batchId);
                var delta = Money(actual - expected);
                discrepancies.Add(new ReconciliationDiscrepancy(
                    $"StockReconciliation:Bucket:{batchId}:{bucket.ToUpperInvariant()}",
                    "BucketBalanceMismatch",
                    productId > 0 ? productId : null,
                    batchId,
                    $"Stock bucket {bucket} for batch {batchId} differs from movement history by {delta:0.00} units (balance {actual:0.00}, movements {expected:0.00})."));
            }

            var productKeys = expectedProductMap.Keys.Union(actualProductMap.Keys, StringComparer.Ordinal);
            foreach (var key in productKeys)
            {
                var expected = expectedProductMap.GetValueOrDefault(key);
                var actual = actualProductMap.GetValueOrDefault(key);
                var quantityDelta = Money(actual.Quantity - expected.Quantity);
                var valueDelta = Money(actual.InventoryValue - expected.InventoryValue);
                if (quantityDelta == 0m && valueDelta == 0m)
                    continue;

                var parts = key.Split('|');
                var warehouseId = long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
                var productId = long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                discrepancies.Add(new ReconciliationDiscrepancy(
                    $"StockReconciliation:Product:{warehouseId}:{productId}",
                    "ProductBalanceMismatch",
                    productId,
                    null,
                    $"Warehouse {warehouseId}, product {productId} differs from movement history. Quantity delta: {quantityDelta:0.00}; inventory-value delta: BDT {valueDelta:0.00}."));
            }

            var activeKeys = discrepancies.Select(x => x.ConditionKey).ToHashSet(StringComparer.Ordinal);
            var opened = 0;
            var resolved = 0;
            await using (var reconciliationTransaction = await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken))
            {
                var activeAlerts = await _db.Alerts
                    .Where(x => x.AlertKind == JobType && x.ResolvedUtc == null)
                    .ToListAsync(cancellationToken);
                var activeByKey = activeAlerts
                    .GroupBy(x => x.ConditionKey, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LastObservedUtc).First(), StringComparer.Ordinal);

                foreach (var discrepancy in discrepancies)
                {
                    if (activeByKey.TryGetValue(discrepancy.ConditionKey, out var alert))
                    {
                        alert.LastObservedUtc = now;
                        alert.JobRunId = job.JobRunId;
                        alert.SafeMessage = discrepancy.SafeMessage;
                        alert.Severity = "High";
                        continue;
                    }

                    _db.Alerts.Add(new Alert
                    {
                        ConditionKey = discrepancy.ConditionKey,
                        AlertKind = JobType,
                        Severity = "High",
                        ProductId = discrepancy.ProductId,
                        ProductBatchId = discrepancy.ProductBatchId,
                        JobRunId = job.JobRunId,
                        SafeMessage = discrepancy.SafeMessage,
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
                    BucketDiscrepancies = discrepancies.Count(x => x.ProductBatchId.HasValue),
                    ProductDiscrepancies = discrepancies.Count(x => !x.ProductBatchId.HasValue),
                    AlertsOpened = opened,
                    AlertsResolved = resolved
                });
                await _db.SaveChangesAsync(cancellationToken);
                await reconciliationTransaction.CommitAsync(cancellationToken);
            }

            _logger.LogInformation(
                "Stock reconciliation completed. JobRunId={JobRunId}, BucketDiscrepancies={BucketDiscrepancies}, ProductDiscrepancies={ProductDiscrepancies}.",
                job.JobRunId,
                discrepancies.Count(x => x.ProductBatchId.HasValue),
                discrepancies.Count(x => !x.ProductBatchId.HasValue));

            return new StockReconciliationResult
            {
                JobRunId = job.JobRunId,
                BucketDiscrepancies = discrepancies.Count(x => x.ProductBatchId.HasValue),
                ProductDiscrepancies = discrepancies.Count(x => !x.ProductBatchId.HasValue),
                AlertsOpened = opened,
                AlertsResolved = resolved
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stock reconciliation failed for JobRunId={JobRunId}.", job.JobRunId);
            _db.ChangeTracker.Clear();
            var failedJob = await _db.JobRuns.SingleOrDefaultAsync(x => x.JobRunId == job.JobRunId, cancellationToken);
            if (failedJob != null)
            {
                failedJob.Status = "Failed";
                failedJob.CompletedUtc = DateTime.UtcNow;
                failedJob.SafeErrorCode = "StockReconciliationFailed";
                failedJob.SafeErrorMessage = "Stock reconciliation failed. Review application logs; stock balances were not changed.";
                await _db.SaveChangesAsync(cancellationToken);
            }
            throw;
        }
    }

    private static string BucketKey(long batchId, string bucket) => $"{batchId}|{bucket}";
    private static string ProductKey(long warehouseId, long productId) => $"{warehouseId}|{productId}";
    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed record ReconciliationDiscrepancy(
        string ConditionKey,
        string Kind,
        long? ProductId,
        long? ProductBatchId,
        string SafeMessage);
}
