using AIMS.Entities;
using AIMS.Services.Services;
using Xunit;

namespace AIMS.Tests;

public sealed class AiWarehouseScopePolicyTests
{
    [Fact]
    public void LowStockAlert_IsVisibleOnlyToItsWarehouse()
    {
        var alert = new Alert { ConditionKey = "LowStock:12:45" };
        Assert.True(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 12 }, new Dictionary<long, long>()));
        Assert.False(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 13 }, new Dictionary<long, long>()));
    }

    [Fact]
    public void ProductReconciliationAlert_IsVisibleOnlyToItsWarehouse()
    {
        var alert = new Alert { ConditionKey = "StockReconciliation:Product:12:45" };
        Assert.True(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 12 }, new Dictionary<long, long>()));
        Assert.False(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 13 }, new Dictionary<long, long>()));
    }

    [Fact]
    public void BatchAlert_UsesTheBatchWarehouse()
    {
        var alert = new Alert { ProductBatchId = 100, ConditionKey = "Expiry:100" };
        var batchWarehouses = new Dictionary<long, long> { [100] = 12 };
        Assert.True(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 12 }, batchWarehouses));
        Assert.False(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 13 }, batchWarehouses));
    }

    [Theory]
    [InlineData("Unknown:12:45")]
    [InlineData("StockReconciliation:Unknown:12:45")]
    [InlineData("")]
    public void UnknownAlertKey_FailsClosed(string conditionKey)
    {
        var alert = new Alert { ConditionKey = conditionKey };
        Assert.False(AiWarehouseScopePolicy.IsAlertVisible(alert, new HashSet<long> { 12 }, new Dictionary<long, long>()));
    }

    [Fact]
    public void BusinessWideSuggestions_AreHiddenFromPartialWarehouseScope()
    {
        Assert.False(AiWarehouseScopePolicy.CanViewBusinessWideSuggestions(new long[] { 12, 13 }, new HashSet<long> { 12 }));
    }

    [Fact]
    public void BusinessWideSuggestions_AreVisibleWhenAllActiveWarehousesAreAccessible()
    {
        Assert.True(AiWarehouseScopePolicy.CanViewBusinessWideSuggestions(new long[] { 12, 13 }, new HashSet<long> { 12, 13, 14 }));
    }
}
