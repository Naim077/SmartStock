using AIMS.Web.Ui.Validation;
using Xunit;

namespace AIMS.Tests;

public sealed class PhysicalStockCountRulesTests
{
    [Theory]
    [InlineData(11m, 6m, -5m)]
    [InlineData(11m, 11m, 0m)]
    [InlineData(11m, 16m, 5m)]
    [InlineData(11m, 0m, -11m)]
    public void CalculatePhysicalCountVariance_UsesCountedMinusExpected(
        decimal expectedQuantity,
        decimal countedQuantity,
        decimal expectedVariance)
    {
        var variance = StockAdjustmentRules.CalculatePhysicalCountVariance(
            expectedQuantity,
            countedQuantity);

        Assert.Equal(expectedVariance, variance);
    }
}
