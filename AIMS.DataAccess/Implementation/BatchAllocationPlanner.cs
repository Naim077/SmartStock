namespace AIMS.DataAccess.Implementation;

/// <summary>
/// A batch candidate and the quantity currently available for issue.
/// </summary>
public sealed record BatchAllocationCandidate(
    AIMS.Entities.ProductBatch Batch,
    decimal AvailableQuantity);

/// <summary>
/// One line in a batch-allocation preview.
/// </summary>
public sealed record BatchAllocationRecommendationLine(
    long ProductBatchId,
    string BatchLabel,
    DateTime? ExpiryDate,
    DateTime? FirstReceivedUtc,
    decimal AvailableQuantity,
    decimal RecommendedQuantity);

/// <summary>
/// Result of applying FEFO/FIFO to a requested stock issue.
/// </summary>
public sealed record BatchAllocationRecommendation(
    string Strategy,
    IReadOnlyList<BatchAllocationRecommendationLine> Lines,
    decimal RequestedQuantity,
    decimal RecommendedQuantity,
    decimal UnallocatedQuantity)
{
    public bool CanFulfil => UnallocatedQuantity <= 0m;
}

/// <summary>
/// One authoritative implementation of batch issue ordering. Expiry-tracked
/// products use FEFO (earliest valid expiry first); other products use FIFO.
/// Expired lots are never recommended. Posting and the sale-form preview both
/// use this planner so the preview follows the same policy as fulfilment.
/// </summary>
public static class BatchAllocationPlanner
{
    public static IOrderedEnumerable<AIMS.Entities.ProductBatch> OrderBatches(
        IEnumerable<AIMS.Entities.ProductBatch> batches,
        bool expiryTracked)
    {
        ArgumentNullException.ThrowIfNull(batches);

        if (expiryTracked)
        {
            // An expiry-tracked item without an expiry date is not safe to issue.
            // It remains visible in adjustment/count screens for correction, but
            // it is not included in sales recommendations or fulfillment.
            return batches
                .Where(batch => batch.ExpiryDate.HasValue)
                .OrderBy(batch => batch.ExpiryDate!.Value.Date)
                .ThenBy(batch => batch.FirstReceivedUtc ?? DateTime.MaxValue)
                .ThenBy(batch => batch.ProductBatchId);
        }

        return batches
            .OrderBy(batch => batch.FirstReceivedUtc ?? DateTime.MaxValue)
            .ThenBy(batch => batch.ProductBatchId);
    }

    public static BatchAllocationRecommendation Recommend(
        bool expiryTracked,
        IEnumerable<BatchAllocationCandidate> candidates,
        decimal requestedQuantity,
        DateTime businessDate)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (requestedQuantity < 0m)
            throw new ArgumentOutOfRangeException(nameof(requestedQuantity));

        var validCandidates = candidates
            .Where(candidate =>
                candidate.AvailableQuantity > 0m &&
                (!expiryTracked || candidate.Batch.ExpiryDate.HasValue) &&
                (!candidate.Batch.ExpiryDate.HasValue ||
                 candidate.Batch.ExpiryDate.Value.Date >= businessDate.Date))
            .ToList();

        var ordered = OrderBatches(validCandidates.Select(candidate => candidate.Batch), expiryTracked)
            .Select(batch => validCandidates.Single(candidate =>
                candidate.Batch.ProductBatchId == batch.ProductBatchId));

        var remaining = Quantity(requestedQuantity);
        var recommendations = new List<BatchAllocationRecommendationLine>();

        foreach (var candidate in ordered)
        {
            if (remaining <= 0m)
                break;

            var take = Math.Min(remaining, Quantity(candidate.AvailableQuantity));
            if (take <= 0m)
                continue;

            var batch = candidate.Batch;
            var label = batch.IsUnbatched
                ? "Unbatched stock"
                : string.IsNullOrWhiteSpace(batch.BatchNumber)
                    ? $"Batch #{batch.ProductBatchId}"
                    : $"Batch {batch.BatchNumber.Trim()}";

            recommendations.Add(new BatchAllocationRecommendationLine(
                batch.ProductBatchId,
                label,
                batch.ExpiryDate?.Date,
                batch.FirstReceivedUtc,
                Quantity(candidate.AvailableQuantity),
                take));

            remaining = Quantity(remaining - take);
        }

        var recommended = Quantity(recommendations.Sum(line => line.RecommendedQuantity));
        var strategy = expiryTracked ? "FEFO" : "FIFO";
        return new BatchAllocationRecommendation(
            strategy,
            recommendations,
            Quantity(requestedQuantity),
            recommended,
            Quantity(Math.Max(0m, requestedQuantity - recommended)));
    }

    private static decimal Quantity(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
