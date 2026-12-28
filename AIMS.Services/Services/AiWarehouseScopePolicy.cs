using AIMS.Entities;

namespace AIMS.Services.Services;

/// <summary>
/// Enforces warehouse visibility for AI-generated inventory answers.
/// Unknown alert-key formats fail closed. Reorder suggestions are business-wide
/// until their persisted model includes a warehouse key.
/// </summary>
public static class AiWarehouseScopePolicy
{
    public static bool CanViewBusinessWideSuggestions(
        IEnumerable<long> allActiveWarehouseIds,
        IReadOnlySet<long> accessibleWarehouseIds)
    {
        ArgumentNullException.ThrowIfNull(allActiveWarehouseIds);
        ArgumentNullException.ThrowIfNull(accessibleWarehouseIds);
        return allActiveWarehouseIds.All(accessibleWarehouseIds.Contains);
    }

    public static bool IsAlertVisible(
        Alert alert,
        IReadOnlySet<long> accessibleWarehouseIds,
        IReadOnlyDictionary<long, long> batchWarehouseIds)
    {
        ArgumentNullException.ThrowIfNull(alert);
        ArgumentNullException.ThrowIfNull(accessibleWarehouseIds);
        ArgumentNullException.ThrowIfNull(batchWarehouseIds);

        if (alert.ProductBatchId.HasValue)
        {
            return batchWarehouseIds.TryGetValue(alert.ProductBatchId.Value, out var batchWarehouseId) &&
                   accessibleWarehouseIds.Contains(batchWarehouseId);
        }

        var parts = alert.ConditionKey.Split(':', StringSplitOptions.RemoveEmptyEntries);
        long warehouseId;
        if (parts.Length >= 3 &&
            parts[0].Equals("LowStock", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(parts[1], out warehouseId))
        {
            return accessibleWarehouseIds.Contains(warehouseId);
        }

        if (parts.Length >= 4 &&
            parts[0].Equals("StockReconciliation", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Product", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(parts[2], out warehouseId))
        {
            return accessibleWarehouseIds.Contains(warehouseId);
        }

        return false;
    }
}
