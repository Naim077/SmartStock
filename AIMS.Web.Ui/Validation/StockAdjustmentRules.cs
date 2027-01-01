using AIMS.Web.Ui.Models;

namespace AIMS.Web.Ui.Validation;

/// <summary>
/// Validates stock-adjustment semantics that involve more than one batch/bucket line.
/// </summary>
public static class StockAdjustmentRules
{
    /// <summary>
    /// Calculates the stock variance from the system balance and the quantity
    /// physically counted by the operator. A zero count is valid.
    /// </summary>
    public static decimal CalculatePhysicalCountVariance(decimal expectedQuantity, decimal countedQuantity)
        => countedQuantity - expectedQuantity;

    /// <summary>
    /// Applies direction rules for adjustment types whose meaning determines
    /// whether stock is added, removed, or reclassified.
    /// </summary>
    public static string? ValidateChangeKind(
        string? changeKind,
        IReadOnlyCollection<StockAdjustmentLineViewModel>? lines)
    {
        var kind = changeKind?.Trim();

        if (string.Equals(kind, "Damage", StringComparison.OrdinalIgnoreCase))
            return ValidateDamageTransfer(lines);

        if (lines == null || lines.Count == 0)
            return null;

        if (string.Equals(kind, "Loss", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(kind, "Expiry", StringComparison.OrdinalIgnoreCase))
        {
            if (lines.Any(x => x.QuantityDelta >= 0m))
                return $"{kind} adjustments must use negative quantities to remove stock from the selected bucket.";
        }

        if (string.Equals(kind, "Found", StringComparison.OrdinalIgnoreCase) &&
            lines.Any(x => x.QuantityDelta <= 0m))
        {
            return "Found stock adjustments must use positive quantities in the bucket that matches the discovered stock.";
        }

        return null;
    }

    /// <summary>
    /// A Damage adjustment is a reclassification, not a write-off. Each affected
    /// batch must move the same quantity out of Available and into Damaged.
    /// </summary>
    public static string? ValidateDamageTransfer(
        IReadOnlyCollection<StockAdjustmentLineViewModel>? lines)
    {
        if (lines == null || lines.Count == 0)
            return "Add at least one batch transfer line for the damage adjustment.";

        foreach (var group in lines.GroupBy(x => (x.ProductId, x.ProductBatchId)))
        {
            var groupLines = group.ToList();
            var availableLines = groupLines
                .Where(x => string.Equals(x.Bucket?.Trim(), "Available", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var damagedLines = groupLines
                .Where(x => string.Equals(x.Bucket?.Trim(), "Damaged", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (groupLines.Count != 2 || availableLines.Count != 1 || damagedLines.Count != 1)
                return "For Damage, add exactly two lines for each product and batch: one Available line and one Damaged line.";

            var source = availableLines[0];
            var destination = damagedLines[0];

            if (source.QuantityDelta >= 0m ||
                destination.QuantityDelta <= 0m ||
                Math.Abs(source.QuantityDelta) != destination.QuantityDelta)
            {
                return "For Damage, Available must use a negative quantity and Damaged must use the same positive quantity.";
            }

            if (source.ApprovedUnitCost.HasValue || destination.ApprovedUnitCost.HasValue)
                return "A unit-cost override is not needed for Damage because stock is transferred between buckets.";
        }

        return null;
    }
}
