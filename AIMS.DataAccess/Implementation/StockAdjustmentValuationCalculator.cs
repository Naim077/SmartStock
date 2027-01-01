namespace AIMS.DataAccess.Implementation;

/// <summary>
/// Input for one batch/bucket line within a stock adjustment.
/// </summary>
public sealed record StockAdjustmentValuationLine(
    decimal QuantityDelta,
    decimal? ApprovedUnitCost,
    decimal? ExplicitValueDelta);

/// <summary>
/// Product-level valuation result plus the movement value and unit cost for each
/// source line. The order of these arrays matches the input line order.
/// </summary>
public sealed record StockAdjustmentValuationResult(
    decimal EndingQuantity,
    decimal EndingInventoryValue,
    IReadOnlyList<decimal> UnitCosts,
    IReadOnlyList<decimal> LineValueDeltas);

/// <summary>
/// Calculates one product's aggregate stock/value change for a complete
/// adjustment document. Calculating once per product prevents intermediate
/// zero balances on one batch line from resetting the weighted-average cost
/// before another batch or bucket line in the same document is processed.
/// </summary>
public static class StockAdjustmentValuationCalculator
{
    public static bool TryCalculate(
        decimal currentQuantity,
        decimal currentInventoryValue,
        decimal defaultPurchaseUnitCost,
        IReadOnlyList<StockAdjustmentValuationLine> lines,
        out StockAdjustmentValuationResult? result,
        out string? error)
    {
        result = null;
        error = null;

        if (currentQuantity < 0m || currentInventoryValue < 0m)
        {
            error = "The existing warehouse product balance is negative and must be reconciled before adjustment.";
            return false;
        }

        if (lines == null || lines.Count == 0 || lines.Any(x => x.QuantityDelta == 0m))
        {
            error = "Every stock adjustment line must contain a non-zero quantity.";
            return false;
        }

        var endingQuantity = Quantity(currentQuantity + lines.Sum(x => x.QuantityDelta));
        if (endingQuantity < 0m)
        {
            error = "Adjustment would make the warehouse product quantity negative.";
            return false;
        }

        // A zero carrying value is not a usable unit cost. Fall back to the
        // product default so positive adjustments can still be valued safely.
        var weightedAverageCost = currentQuantity > 0m && currentInventoryValue > 0m
            ? Money(currentInventoryValue / currentQuantity)
            : defaultPurchaseUnitCost;

        var unitCosts = new decimal[lines.Count];
        var lineValues = new decimal[lines.Count];
        var isNetZeroReclassification =
            lines.Sum(x => x.QuantityDelta) == 0m &&
            lines.Any(x => x.QuantityDelta > 0m) &&
            lines.Any(x => x.QuantityDelta < 0m);

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var unitCost = line.ApprovedUnitCost ?? weightedAverageCost;

            // A balanced bucket reclassification does not add aggregate stock.
            // It can therefore preserve a zero carrying value without inventing
            // a purchase cost merely because its destination line is positive.
            var requiresPositiveCost =
                line.QuantityDelta > 0m &&
                !(isNetZeroReclassification && !line.ApprovedUnitCost.HasValue && unitCost == 0m);

            if (unitCost < 0m || (requiresPositiveCost && unitCost <= 0m))
            {
                error = "A valid positive unit cost is required when adding stock.";
                return false;
            }

            unitCosts[index] = unitCost;
            lineValues[index] = Money(
                line.ExplicitValueDelta ?? Money(line.QuantityDelta * unitCost));
        }

        // If the adjustment empties the product's total warehouse balance,
        // remove precisely the remaining carrying value. Apply any rounding
        // residual to the final line so movement history reconciles exactly.
        if (endingQuantity == 0m)
        {
            var targetValueDelta = -currentInventoryValue;
            var calculatedValueDelta = Money(lineValues.Sum());
            lineValues[^1] = Money(lineValues[^1] + targetValueDelta - calculatedValueDelta);
        }

        var endingInventoryValue = Money(currentInventoryValue + lineValues.Sum());
        if (endingInventoryValue < 0m)
        {
            error = "Adjustment would make the warehouse inventory value negative.";
            return false;
        }

        if (endingQuantity == 0m)
            endingInventoryValue = 0m;

        result = new StockAdjustmentValuationResult(
            endingQuantity,
            endingInventoryValue,
            unitCosts,
            lineValues);
        return true;
    }

    private static decimal Quantity(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
