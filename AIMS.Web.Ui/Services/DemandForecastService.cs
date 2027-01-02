using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AIMS.Web.Ui.Services;

public sealed class DemandForecastService
{
    private const string JobType = "DemandForecast";
    private const string MethodXgboost = "XGBoost_FastAPI";
    private const string MethodMovingAverage = "MovingAverage";
    private const string CalculationVersion = "1.0.0";
    private const int MinDaysForXgboost = 28;

    private readonly ApplicationDbContext _db;
    private readonly IAimsMlClient _mlClient;
    private readonly DemandForecastOptions _options;
    private readonly ILogger<DemandForecastService> _logger;

    public DemandForecastService(
        ApplicationDbContext db,
        IAimsMlClient mlClient,
        IOptions<DemandForecastOptions> options,
        ILogger<DemandForecastService> logger)
    {
        _db = db;
        _mlClient = mlClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<DemandForecastRunSummary> RunForecastAsync(
        Guid? requestedByUserId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var forecastStartDate = BangladeshTime.Today;
        var lookbackDays = Math.Clamp(_options.HistoryLookbackDays, 28, 365);
        var horizonDays = Math.Clamp(_options.HorizonDays, 1, 7);
        var historyStart = forecastStartDate.AddDays(-lookbackDays);
        var historyEnd = forecastStartDate.AddDays(-1);

        var job = new JobRun
        {
            JobType = JobType,
            JobKey = $"{JobType}:{now:yyyyMMddHHmmss}",
            Status = "Running",
            RequestedByUserId = requestedByUserId,
            QueuedUtc = now,
            StartedUtc = now,
            AttemptCount = 1
        };
        _db.JobRuns.Add(job);
        await _db.SaveChangesAsync(cancellationToken);

        try
        {
            var mlHealth = await _mlClient.GetHealthAsync(cancellationToken);
            var mlAvailable = mlHealth != null && string.Equals(mlHealth.Status, "ready", StringComparison.OrdinalIgnoreCase);

            var products = await _db.Products.AsNoTracking()
                .Where(p => p.IsActive)
                .OrderBy(p => p.ProductId)
                .ToListAsync(cancellationToken);

            var categories = await _db.Categories.AsNoTracking()
                .ToDictionaryAsync(c => c.CategoryId, c => c.Name, cancellationToken);

            var stockByProduct = await (
                from balance in _db.ProductStockBalances.AsNoTracking()
                join warehouse in _db.Warehouses.AsNoTracking() on balance.WarehouseId equals warehouse.WarehouseId
                where warehouse.IsActive
                group balance by balance.ProductId into g
                select new
                {
                    ProductId = g.Key,
                    Quantity = g.Sum(x => x.Quantity),
                    MaxMovementVersion = g.Max(x => x.MovementVersion)
                })
                .ToDictionaryAsync(x => x.ProductId, cancellationToken);

            // Aggregate posted daily sales demand using Posting.BusinessDate.
            var dailySalesRows = await (
                from saleLine in _db.SaleLines.AsNoTracking()
                join sale in _db.Sales.AsNoTracking() on saleLine.DocumentId equals sale.DocumentId
                join doc in _db.Documents.AsNoTracking() on sale.DocumentId equals doc.DocumentId
                join posting in _db.Postings.AsNoTracking() on doc.DocumentId equals posting.DocumentId
                where doc.Status == "Posted"
                      && posting.BusinessDate >= historyStart
                      && posting.BusinessDate <= historyEnd
                group saleLine by new { saleLine.ProductId, Day = posting.BusinessDate.Date } into g
                select new
                {
                    g.Key.ProductId,
                    g.Key.Day,
                    Qty = g.Sum(x => x.Quantity)
                })
                .ToListAsync(cancellationToken);

            var salesLookup = dailySalesRows
                .GroupBy(x => x.ProductId)
                .ToDictionary(
                    g => g.Key,
                    g => g.ToDictionary(x => x.Day, x => Math.Max(0m, x.Qty)));

            int xgbCount = 0;
            int fallbackCount = 0;
            int suggestionCount = 0;

            foreach (var product in products)
            {
                cancellationToken.ThrowIfCancellationRequested();

                salesLookup.TryGetValue(product.ProductId, out var productDays);
                productDays ??= new Dictionary<DateTime, decimal>();

                var firstSaleDay = productDays.Count > 0 ? productDays.Keys.Min() : (DateTime?)null;
                var denseSeries = new List<(DateTime Date, decimal Qty)>();
                if (firstSaleDay.HasValue)
                {
                    var effectiveStart = firstSaleDay.Value < historyStart ? historyStart : firstSaleDay.Value;
                    for (var d = effectiveStart; d <= historyEnd; d = d.AddDays(1))
                    {
                        denseSeries.Add((d, productDays.TryGetValue(d, out var q) ? q : 0m));
                    }
                }

                var completeDayCount = denseSeries.Count;
                var nonzeroDayCount = denseSeries.Count(x => x.Qty > 0m);
                var (familyCode, usedDefaultFamily) = ResolveFamilyCode(product.CategoryId, categories);
                var storeNbr = Math.Clamp(_options.DefaultStoreNbr, 1, 54);

                string method = MethodMovingAverage;
                string modelVersion = "ma-v1";
                string confidence = completeDayCount >= 14 ? "Medium" : "Low";
                bool isFallback = true;
                string? warning = null;
                List<(short Horizon, decimal Qty)> predictedPoints;

                if (mlAvailable && completeDayCount >= MinDaysForXgboost)
                {
                    var request = new MlForecastRequestDto
                    {
                        ProductId = product.ProductId,
                        StoreNbr = storeNbr,
                        FamilyCode = familyCode,
                        ForecastStartDate = forecastStartDate.ToString("yyyy-MM-dd"),
                        Horizon = horizonDays,
                        History = denseSeries
                            .Select(x => new MlHistoryPointDto
                            {
                                Date = x.Date.ToString("yyyy-MM-dd"),
                                Sales = Math.Round(x.Qty, 4)
                            })
                            .ToList()
                    };

                    var response = await _mlClient.ForecastAsync(request, cancellationToken);
                    if (response != null && response.Forecasts.Count > 0)
                    {
                        method = MethodXgboost;
                        modelVersion = string.IsNullOrWhiteSpace(response.ModelVersion) ? "3.4.1" : response.ModelVersion;
                        confidence = nonzeroDayCount >= 10 ? "High" : "Medium";
                        isFallback = false;
                        xgbCount++;
                        predictedPoints = response.Forecasts
                            .OrderBy(f => f.Horizon)
                            .Select(f => ((short)f.Horizon, Math.Round(Math.Max(0m, f.PredictedQty), 2)))
                            .ToList();
                    }
                    else
                    {
                        fallbackCount++;
                        warning = "FastAPI XGBoost call failed; fell back to Moving Average.";
                        predictedPoints = ComputeMovingAverageForecast(denseSeries, horizonDays);
                    }
                }
                else
                {
                    fallbackCount++;
                    warning = !mlAvailable
                        ? "AIMS.ML FastAPI service is unavailable; used Moving Average fallback."
                        : $"Only {completeDayCount} days of history (XGBoost requires at least {MinDaysForXgboost}); used Moving Average fallback.";
                    predictedPoints = ComputeMovingAverageForecast(denseSeries, horizonDays);
                }

                var demandSigma = ComputeDailyStdDev(denseSeries);
                var avgDailyDemand = predictedPoints.Count > 0
                    ? Math.Round(predictedPoints.Average(x => x.Qty), 2)
                    : 0m;

                var inputJson = JsonSerializer.Serialize(new
                {
                    product.ProductId,
                    storeNbr,
                    familyCode,
                    lookbackDays,
                    horizonDays,
                    completeDayCount,
                    nonzeroDayCount,
                    method
                });
                var inputHash = SHA256.HashData(Encoding.UTF8.GetBytes(inputJson));

                var run = new ForecastRun
                {
                    ProductId = product.ProductId,
                    JobRunId = job.JobRunId,
                    GeneratedUtc = now,
                    Method = method,
                    ModelVersion = modelVersion,
                    Confidence = confidence,
                    HistoryStartDate = denseSeries.Count > 0 ? denseSeries[0].Date : null,
                    HistoryEndDate = denseSeries.Count > 0 ? denseSeries[^1].Date : null,
                    TrainingCutoffUtc = now,
                    RefitCutoffUtc = now,
                    CompleteDayCount = completeDayCount,
                    NonzeroDayCount = nonzeroDayCount,
                    ExcludedDayCount = 0,
                    CensoredDayCount = 0,
                    InputHash = inputHash,
                    ParametersAndPostprocessingJson = inputJson,
                    WarningText = usedDefaultFamily
                        ? string.Join(" ", new[] { warning, "Category is not mapped in DemandForecast:CategoryFamilyMap; used default family code." }.Where(x => !string.IsNullOrWhiteSpace(x)))
                        : warning
                };
                _db.ForecastRuns.Add(run);
                await _db.SaveChangesAsync(cancellationToken);

                // Persist recent observations (last 60 days) for auditability.
                foreach (var obs in denseSeries.TakeLast(60))
                {
                    _db.ForecastObservations.Add(new ForecastObservation
                    {
                        ForecastRunId = run.ForecastRunId,
                        SnapshotPhase = "Training",
                        ObservationDate = obs.Date,
                        NetDemand = Math.Round(obs.Qty, 2),
                        IsComplete = true,
                        IsCensored = false,
                        KnownAsOfUtc = now
                    });
                }

                // Persist daily forecast points with +/- z * sigma intervals.
                var z = _options.DefaultSafetyFactor;
                foreach (var pt in predictedPoints)
                {
                    var spread = Math.Round(z * demandSigma * (decimal)Math.Sqrt(pt.Horizon), 2);
                    _db.ForecastPoints.Add(new ForecastPoint
                    {
                        ForecastRunId = run.ForecastRunId,
                        HorizonDays = pt.Horizon,
                        PredictedQuantity = pt.Qty,
                        LowerQuantity = Math.Max(0m, pt.Qty - spread),
                        UpperQuantity = pt.Qty + spread,
                        NominalCoverage = 0.95m
                    });
                }

                // Compute baseline validation metric explicitly labeled as MovingAverage14_Baseline
                // (never mislabeled as XGBoost_FastAPI).
                var metric = ComputeBaselineMetric(run.ForecastRunId, "MovingAverage14_Baseline", denseSeries);
                _db.ForecastMetrics.Add(metric);

                // Build reorder suggestion using forecasted daily demand + safety stock.
                var leadTimeDays = Math.Max(1, _options.DefaultLeadTimeDays);
                var reviewPeriodDays = Math.Max(1, _options.DefaultReviewPeriodDays);
                var safetyFactor = Math.Max(0m, _options.DefaultSafetyFactor);
                var saleableQty = stockByProduct.TryGetValue(product.ProductId, out var bal) ? bal.Quantity : 0m;
                var movementVersion = bal?.MaxMovementVersion ?? 0L;

                var safetyStock = Math.Round(safetyFactor * demandSigma * (decimal)Math.Sqrt(leadTimeDays), 2);
                var calculatedRop = Math.Round((avgDailyDemand * leadTimeDays) + safetyStock, 2);
                var effectiveRop = isFallback && product.ManualReorderPoint > 0m
                    ? Math.Max(product.ManualReorderPoint, calculatedRop)
                    : calculatedRop;
                var targetQty = Math.Round(avgDailyDemand * (leadTimeDays + reviewPeriodDays) + safetyStock, 2);

                // When the ML forecast falls back, demand history may be missing or incomplete.
                // Do not let a zero/low fallback demand erase the configured manual replenishment target.
                // The manual reorder point becomes the minimum target until reliable model demand is available.
                if (isFallback && product.ManualReorderPoint > 0m)
                    targetQty = Math.Max(targetQty, effectiveRop);

                var rawSuggested = Math.Max(0m, targetQty - saleableQty);
                var roundedSuggested = ApplyOrderQuantities(rawSuggested, product);
                var unitCost = product.DefaultPurchaseUnitCost > 0m ? (decimal?)product.DefaultPurchaseUnitCost : null;
                var estimatedCost = unitCost.HasValue && roundedSuggested > 0m
                    ? Math.Round(unitCost.Value * roundedSuggested, 2)
                    : (decimal?)null;
                var daysOfStock = avgDailyDemand > 0m ? Math.Round(saleableQty / avgDailyDemand, 2) : (decimal?)null;

                // Mark any earlier Pending suggestions for this product as Superseded
                // so only the latest forecast suggestion stays active per product.
                var existingPending = await _db.ReorderSuggestions
                    .Where(x => x.ProductId == product.ProductId && x.Status == "Pending")
                    .ToListAsync(cancellationToken);
                foreach (var old in existingPending)
                {
                    old.Status = "Superseded";
                    old.OutcomeUtc = now;
                    old.OutcomeReason = "Superseded by a newer forecast run.";
                }

                var suggestion = new ReorderSuggestion
                {
                    OpportunityKey = Guid.NewGuid(),
                    ProductId = product.ProductId,
                    SupplierId = product.PreferredSupplierId,
                    ForecastRunId = run.ForecastRunId,
                    GeneratedUtc = now,
                    InputAsOfUtc = now,
                    CalculationVersion = CalculationVersion,
                    InputHash = inputHash,
                    InputSnapshotJson = inputJson,
                    Status = roundedSuggested > 0m ? "Pending" : "Healthy",
                    ReorderModeSnapshot = product.ReorderMode ?? "Auto",
                    ProductMovementVersion = movementVersion,
                    SaleableQuantity = saleableQty,
                    EligibleOnOrderQuantity = 0m,
                    UncertainOnOrderQuantity = 0m,
                    FutureOnOrderQuantity = 0m,
                    PendingDraftQuantity = 0m,
                    DailyDemand = avgDailyDemand,
                    DemandSigma = demandSigma,
                    LeadTimeDays = leadTimeDays,
                    LeadTimeSource = "DefaultConfig",
                    LeadTimeSampleCount = 0,
                    ReviewPeriodDays = (short)reviewPeriodDays,
                    SafetyFactor = safetyFactor,
                    QuantityIncrement = product.QuantityIncrement ?? 1m,
                    PackQuantity = product.PackQuantity > 0m ? product.PackQuantity : null,
                    MinimumOrderQuantity = product.MinimumOrderQuantity > 0m ? product.MinimumOrderQuantity : null,
                    ProposedUnitCost = unitCost,
                    SavedManualRop = product.ManualReorderPoint,
                    CalculatedRop = calculatedRop,
                    EffectiveRop = effectiveRop,
                    SafetyStock = safetyStock,
                    TargetQuantity = targetQty,
                    RawSuggestedQuantity = rawSuggested,
                    SuggestedQuantity = roundedSuggested,
                    EstimatedCost = estimatedCost,
                    DaysOfStock = daysOfStock,
                    IsFallback = isFallback,
                    Explanation = isFallback
                        ? $"Fallback {method}: avg demand {avgDailyDemand:N2}/day, ROP {effectiveRop:N2}, suggested {roundedSuggested:N2}."
                        : $"XGBoost ({modelVersion}): avg demand {avgDailyDemand:N2}/day over {horizonDays}d, ROP {effectiveRop:N2}, suggested {roundedSuggested:N2}.",
                    MissingInputsJson = JsonSerializer.Serialize(BuildMissingInputs(
                        completeDayCount,
                        mlAvailable,
                        isFallback))
                };
                _db.ReorderSuggestions.Add(suggestion);
                suggestionCount++;
            }

            job.Status = "Completed";
            job.CompletedUtc = DateTime.UtcNow;
            job.LastSuccessUtc = DateTime.UtcNow;
            job.CheckpointJson = JsonSerializer.Serialize(new
            {
                products = products.Count,
                xgbCount,
                fallbackCount,
                suggestionCount,
                mlAvailable
            });
            await _db.SaveChangesAsync(cancellationToken);

            return new DemandForecastRunSummary
            {
                JobRunId = job.JobRunId,
                ProductsProcessed = products.Count,
                XgboostForecasts = xgbCount,
                FallbackForecasts = fallbackCount,
                SuggestionsCreated = suggestionCount,
                MlServiceAvailable = mlAvailable,
                Notice = mlAvailable
                    ? null
                    : "AIMS.ML FastAPI service was unreachable, so Moving Average fallback was used."
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Demand forecast job {JobRunId} failed.", job.JobRunId);
            job.Status = "Failed";
            job.CompletedUtc = DateTime.UtcNow;
            job.SafeErrorCode = ex.GetType().Name;
            job.SafeErrorMessage = "Demand forecast run failed. Check server logs for details.";
            await _db.SaveChangesAsync(cancellationToken);
            throw;
        }
    }

    private static string[] BuildMissingInputs(int completeDayCount, bool mlAvailable, bool isFallback)
    {
        var missingInputs = new List<string>();

        if (completeDayCount < MinDaysForXgboost)
            missingInputs.Add("InsufficientSalesHistory");

        if (!mlAvailable)
            missingInputs.Add("MlServiceUnavailable");
        else if (isFallback && completeDayCount >= MinDaysForXgboost)
            missingInputs.Add("MlForecastUnavailable");

        return missingInputs.ToArray();
    }

    private (int FamilyCode, bool UsedDefault) ResolveFamilyCode(long categoryId, Dictionary<long, string> categories)
    {
        if (categories.TryGetValue(categoryId, out var name) &&
            !string.IsNullOrWhiteSpace(name) &&
            _options.CategoryFamilyMap.TryGetValue(name.Trim(), out var mapped))
        {
            return (Math.Clamp(mapped, 0, 32), false);
        }

        return (Math.Clamp(_options.DefaultFamilyCode, 0, 32), true);
    }

    private static List<(short Horizon, decimal Qty)> ComputeMovingAverageForecast(
        List<(DateTime Date, decimal Qty)> denseSeries,
        int horizonDays)
    {
        var window = denseSeries.TakeLast(14).Select(x => x.Qty).ToList();
        var avg = window.Count > 0 ? Math.Round(window.Average(), 2) : 0m;
        return Enumerable.Range(1, horizonDays)
            .Select(h => ((short)h, avg))
            .ToList();
    }

    private static decimal ComputeDailyStdDev(List<(DateTime Date, decimal Qty)> denseSeries)
    {
        var values = denseSeries.TakeLast(28).Select(x => (double)x.Qty).ToList();
        if (values.Count < 2)
            return 0m;

        var mean = values.Average();
        var variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
        return Math.Round((decimal)Math.Sqrt(Math.Max(0.0, variance)), 2);
    }

    private static ForecastMetric ComputeBaselineMetric(
        long forecastRunId,
        string method,
        List<(DateTime Date, decimal Qty)> denseSeries)
    {
        if (denseSeries.Count < 14)
        {
            return new ForecastMetric
            {
                ForecastRunId = forecastRunId,
                Method = method,
                FitSucceeded = true,
                SampleCount = denseSeries.Count,
                MapeIncludedCount = 0,
                MapeExcludedCount = denseSeries.Count
            };
        }

        var eval = denseSeries.TakeLast(7).ToList();
        var trainMean = denseSeries.SkipLast(7).TakeLast(14).Average(x => x.Qty);
        var absErrors = eval.Select(x => Math.Abs(x.Qty - trainMean)).ToList();
        var mae = Math.Round(absErrors.Average(), 2);
        var sumActual = eval.Sum(x => x.Qty);
        var wape = sumActual > 0m ? Math.Round(absErrors.Sum() / sumActual * 100m, 2) : (decimal?)null;
        var nonzero = eval.Where(x => x.Qty > 0m).ToList();
        var mape = nonzero.Count > 0
            ? Math.Round(nonzero.Average(x => Math.Abs(x.Qty - trainMean) / x.Qty) * 100m, 2)
            : (decimal?)null;

        return new ForecastMetric
        {
            ForecastRunId = forecastRunId,
            Method = method,
            FitSucceeded = true,
            SampleCount = eval.Count,
            Mae = mae,
            Wape = wape,
            Mape = mape,
            MapeIncludedCount = nonzero.Count,
            MapeExcludedCount = eval.Count - nonzero.Count
        };
    }

    private static decimal ApplyOrderQuantities(decimal rawQty, Product product)
    {
        if (rawQty <= 0m)
            return 0m;

        var qty = rawQty;
        if (product.MinimumOrderQuantity > 0m && qty < product.MinimumOrderQuantity)
            qty = product.MinimumOrderQuantity;

        var step = product.PackQuantity > 0m
            ? product.PackQuantity
            : (product.QuantityIncrement.HasValue && product.QuantityIncrement.Value > 0m
                ? product.QuantityIncrement.Value
                : 1m);

        return Math.Ceiling(qty / step) * step;
    }
}
