using AIMS.Web.Ui.Validation;
using Xunit;

namespace AIMS.Tests;

public sealed class PhysicalStockCountRulesTests
{
    [Theory]
    [InlineData(11, 6, -5)]
    [InlineData(11, 11, 0)]
    [InlineData(11, 16, 5)]
    [InlineData(11, 0, -11)]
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
