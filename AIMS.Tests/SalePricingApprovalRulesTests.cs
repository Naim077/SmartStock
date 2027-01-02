using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using Xunit;

namespace AIMS.Tests;

public sealed class DiscountApprovalThresholdTests
{
    private static (Sale Sale, List<SaleLine> Lines, Dictionary<long, decimal> Costs) BuildSampleSale(
        decimal unitPrice = 100m,
        decimal quantity = 2m,
        decimal discount = 10m,
        decimal unitCost = 60m)
    {
        var gross = unitPrice * quantity;
        var net = gross - discount;
        var sale = new Sale
        {
            DocumentId = 1,
            CustomerId = 10,
            WarehouseId = 1,
            TotalAmount = net
        };
        var lines = new List<SaleLine>
        {
            new()
            {
                LineId = 1,
                DocumentId = 1,
                ProductId = 5,
                Quantity = quantity,
                UnitPrice = unitPrice,
                GrossAmount = gross,
                ExplicitDiscountAmount = discount,
                InvoiceDiscountAllocation = 0m,
                NetAmount = net
            }
        };
        var costs = new Dictionary<long, decimal> { [5] = unitCost };
        return (sale, lines, costs);
    }

    [Fact]
    public void ZeroThreshold_RequiresApprovalForAnyDiscount()
    {
        var (sale, lines, costs) = BuildSampleSale(discount: 1m); // 0.5% discount
        var result = SalePricingApprovalRules.Assess(sale, 1, lines, costs, discountApprovalPercent: 0m);

        Assert.True(result.HasDiscount);
        Assert.True(result.RequiresApproval);
    }

    [Fact]
    public void DiscountWithinThreshold_DoesNotRequireApproval_WhenAboveCost()
    {
        var (sale, lines, costs) = BuildSampleSale(unitPrice: 100m, quantity: 2m, discount: 10m, unitCost: 60m); // 5%
        var result = SalePricingApprovalRules.Assess(sale, 1, lines, costs, discountApprovalPercent: 10m);

        Assert.False(result.HasDiscount);
        Assert.False(result.HasBelowCostLine);
        Assert.False(result.RequiresApproval);
    }

    [Fact]
    public void DiscountExceedingThreshold_RequiresApproval()
    {
        var (sale, lines, costs) = BuildSampleSale(unitPrice: 100m, quantity: 2m, discount: 30m, unitCost: 60m); // 15%
        var result = SalePricingApprovalRules.Assess(sale, 1, lines, costs, discountApprovalPercent: 10m);

        Assert.True(result.HasDiscount);
        Assert.True(result.RequiresApproval);
    }

    [Fact]
    public void BelowCostLine_AlwaysRequiresApproval_EvenWithinDiscountThreshold()
    {
        // 5% discount (within 10% threshold), net unit price = 95, cost = 100 -> below cost!
        var (sale, lines, costs) = BuildSampleSale(unitPrice: 100m, quantity: 2m, discount: 10m, unitCost: 100m);
        var result = SalePricingApprovalRules.Assess(sale, 1, lines, costs, discountApprovalPercent: 10m);

        Assert.False(result.HasDiscount);
        Assert.True(result.HasBelowCostLine);
        Assert.True(result.RequiresApproval);
    }
}
