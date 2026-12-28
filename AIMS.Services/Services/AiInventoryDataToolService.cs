using System.Text.Json;
using AIMS.Entities;
using AIMS.Facade.Interface;

namespace AIMS.Services.Services;

public sealed class AiInventoryDataToolService : IAiInventoryDataToolService
{
    private const int DefaultMaxRows = 25;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static readonly HashSet<string> InactiveDocStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Draft", "Cancelled", "Void"
    };

    private readonly IWarehouseFacade _warehouseFacade;
    private readonly IProductFacade _productFacade;
    private readonly ICategoryFacade _categoryFacade;
    private readonly IProductStockBalanceFacade _stockBalanceFacade;
    private readonly IProductBatchFacade _productBatchFacade;
    private readonly IStockBalanceFacade _batchStockFacade;
    private readonly ISaleFacade _saleFacade;
    private readonly ISaleLineFacade _saleLineFacade;
    private readonly IPurchaseOrderFacade _purchaseOrderFacade;
    private readonly IPurchaseOrderLineFacade _purchaseOrderLineFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly IPostingFacade _postingFacade;
    private readonly ISupplierFacade _supplierFacade;
    private readonly IReorderSuggestionFacade _reorderSuggestionFacade;
    private readonly IAlertFacade _alertFacade;

    private static readonly IReadOnlyList<AiToolDefinition> Definitions = BuildDefinitions();

    public AiInventoryDataToolService(
        IWarehouseFacade warehouseFacade,
        IProductFacade productFacade,
        ICategoryFacade categoryFacade,
        IProductStockBalanceFacade stockBalanceFacade,
        IProductBatchFacade productBatchFacade,
        IStockBalanceFacade batchStockFacade,
        ISaleFacade saleFacade,
        ISaleLineFacade saleLineFacade,
        IPurchaseOrderFacade purchaseOrderFacade,
        IPurchaseOrderLineFacade purchaseOrderLineFacade,
        IDocumentFacade documentFacade,
        IPostingFacade postingFacade,
        ISupplierFacade supplierFacade,
        IReorderSuggestionFacade reorderSuggestionFacade,
        IAlertFacade alertFacade)
    {
        _warehouseFacade = warehouseFacade;
        _productFacade = productFacade;
        _categoryFacade = categoryFacade;
        _stockBalanceFacade = stockBalanceFacade;
        _productBatchFacade = productBatchFacade;
        _batchStockFacade = batchStockFacade;
        _saleFacade = saleFacade;
        _saleLineFacade = saleLineFacade;
        _purchaseOrderFacade = purchaseOrderFacade;
        _purchaseOrderLineFacade = purchaseOrderLineFacade;
        _documentFacade = documentFacade;
        _postingFacade = postingFacade;
        _supplierFacade = supplierFacade;
        _reorderSuggestionFacade = reorderSuggestionFacade;
        _alertFacade = alertFacade;
    }

    public IReadOnlyList<AiToolDefinition> GetToolDefinitions() => Definitions;

    public async Task<AiToolExecutionResult> ExecuteToolAsync(
        string toolName,
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        string timeZoneId,
        int defaultExpiryWarningDays,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var asOfUtc = DateTime.UtcNow;

        if (accessibleWarehouseIds.Count == 0)
        {
            return BuildResult(
                toolName,
                new { message = "No active warehouses are assigned to this user.", warehouseCount = 0 },
                new { rowCount = 0, reason = "no_accessible_warehouses" },
                wasTruncated: false,
                asOfUtc,
                "NO_SCOPE");
        }

        try
        {
            return toolName switch
            {
                "get_inventory_summary" => await GetInventorySummaryAsync(
                    accessibleWarehouseIds, currencyCode, asOfUtc),
                "search_products_stock" => await SearchProductsStockAsync(
                    arguments, accessibleWarehouseIds, currencyCode, asOfUtc),
                "get_expiring_batches" => await GetExpiringBatchesAsync(
                    arguments, accessibleWarehouseIds, defaultExpiryWarningDays, asOfUtc),
                "get_sales_summary" => await GetSalesSummaryAsync(
                    arguments, accessibleWarehouseIds, currencyCode, timeZoneId, asOfUtc),
                "get_purchase_orders" => await GetPurchaseOrdersAsync(
                    arguments, accessibleWarehouseIds, currencyCode, asOfUtc),
                "get_reorder_suggestions" => await GetReorderSuggestionsAsync(
                    arguments, accessibleWarehouseIds, currencyCode, asOfUtc),
                _ => BuildResult(
                    toolName,
                    new { error = $"Unknown tool '{toolName}'." },
                    new { error = "unknown_tool" },
                    wasTruncated: false,
                    asOfUtc,
                    "UNKNOWN_TOOL")
            };
        }
        catch (Exception)
        {
            return BuildResult(
                toolName,
                new { error = "The requested inventory lookup failed." },
                new { error = "execution_failed" },
                wasTruncated: false,
                asOfUtc,
                "ERROR");
        }
    }

    private async Task<AiToolExecutionResult> GetInventorySummaryAsync(
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        DateTime asOfUtc)
    {
        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .OrderBy(w => w.Name)
            .ToList();

        var products = (await _productFacade.GetProductsAsync())
            .Where(p => p.IsActive)
            .ToList();

        var balances = (await _stockBalanceFacade.GetProductStockBalancesAsync())
            .Where(b => accessibleWarehouseIds.Contains(b.WarehouseId))
            .ToList();

        var balanceByProduct = balances
            .GroupBy(b => b.ProductId)
            .ToDictionary(
                g => g.Key,
                g => (Qty: g.Sum(x => x.Quantity), Value: g.Sum(x => x.InventoryValue)));

        var lowStockCount = 0;
        var outOfStockCount = 0;
        foreach (var product in products)
        {
            var qty = balanceByProduct.TryGetValue(product.ProductId, out var bal) ? bal.Qty : 0m;
            if (qty <= 0) outOfStockCount++;
            else if (qty <= product.ManualReorderPoint) lowStockCount++;
        }

        var docs = await _documentFacade.GetDocumentsAsync();
        var poDocs = docs
            .Where(d => d.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DocumentId);

        var purchaseOrders = (await _purchaseOrderFacade.GetPurchaseOrdersAsync())
            .Where(po => accessibleWarehouseIds.Contains(po.WarehouseId))
            .ToList();

        var openPoCount = purchaseOrders.Count(po =>
            poDocs.TryGetValue(po.DocumentId, out var doc) &&
            (doc.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase) ||
             doc.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase) ||
             doc.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase)));

        var summaryBatchWarehouses = (await _productBatchFacade.GetProductBatchesAsync())
            .ToDictionary(b => b.ProductBatchId, b => b.WarehouseId);
        var unresolvedAlerts = (await _alertFacade.GetAlertsAsync())
            .Count(a => a.ResolvedUtc == null &&
                        IsAlertInAccessibleWarehouses(a, accessibleWarehouseIds, summaryBatchWarehouses));

        // Suggestions are currently persisted without a first-class warehouse key. Do not expose
        // business-wide suggestions to a user whose assigned warehouse scope is narrower.
        var allActiveWarehouseIds = (await _warehouseFacade.GetWarehousesAsync())
            .Select(w => w.WarehouseId)
            .ToHashSet();
        var canViewBusinessWideSuggestions = allActiveWarehouseIds.IsSubsetOf(accessibleWarehouseIds);
        var allSuggestions = canViewBusinessWideSuggestions
            ? await _reorderSuggestionFacade.GetReorderSuggestionsAsync()
            : [];
        var pendingSuggestions = allSuggestions.Count(s => s.OutcomeUtc == null);

        var payload = new
        {
            asOfUtc,
            currency = currencyCode,
            warehouses = warehouses.Select(w => new { w.WarehouseId, w.Code, w.Name }).ToList(),
            activeProducts = products.Count,
            totalUnitsOnHand = Math.Round(balances.Sum(b => b.Quantity), 2),
            totalInventoryValue = Math.Round(balances.Sum(b => b.InventoryValue), 2),
            lowStockProducts = lowStockCount,
            outOfStockProducts = outOfStockCount,
            openPurchaseOrders = openPoCount,
            unresolvedAlerts,
            pendingReorderSuggestions = pendingSuggestions
        };

        return BuildResult(
            "get_inventory_summary",
            payload,
            new
            {
                warehouseCount = warehouses.Count,
                activeProducts = products.Count,
                lowStockProducts = lowStockCount,
                outOfStockProducts = outOfStockCount
            },
            wasTruncated: false,
            asOfUtc,
            "OK");
    }

    private async Task<AiToolExecutionResult> SearchProductsStockAsync(
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        DateTime asOfUtc)
    {
        var query = GetStringArg(arguments, "query")?.Trim();
        var lowStockOnly = GetBoolArg(arguments, "low_stock_only");
        var outOfStockOnly = GetBoolArg(arguments, "out_of_stock_only");
        var limit = Math.Clamp(GetIntArg(arguments, "limit", 15), 1, DefaultMaxRows);

        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .ToDictionary(w => w.WarehouseId, w => w.Name);

        var categories = (await _categoryFacade.GetCategoriesAsync())
            .ToDictionary(c => c.CategoryId, c => c.Name);

        var products = (await _productFacade.GetProductsAsync())
            .Where(p => p.IsActive)
            .ToList();

        if (!string.IsNullOrWhiteSpace(query))
        {
            products = products.Where(p =>
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Sku.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(p.Barcode) && p.Barcode.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                    (categories.TryGetValue(p.CategoryId, out var catName) &&
                     catName.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var balances = (await _stockBalanceFacade.GetProductStockBalancesAsync())
            .Where(b => accessibleWarehouseIds.Contains(b.WarehouseId))
            .ToList();

        var rows = products.Select(p =>
            {
                var pBalances = balances.Where(b => b.ProductId == p.ProductId).ToList();
                var totalQty = pBalances.Sum(b => b.Quantity);
                var totalValue = pBalances.Sum(b => b.InventoryValue);
                return new
                {
                    p.ProductId,
                    p.Sku,
                    p.Name,
                    Category = categories.GetValueOrDefault(p.CategoryId, "Uncategorized"),
                    Unit = p.BaseUnit,
                    TotalQuantity = Math.Round(totalQty, 2),
                    ReorderPoint = Math.Round(p.ManualReorderPoint, 2),
                    InventoryValue = Math.Round(totalValue, 2),
                    SellingPrice = Math.Round(p.SellingUnitPrice, 2),
                    DefaultPurchaseCost = Math.Round(p.DefaultPurchaseUnitCost, 2),
                    Status = totalQty <= 0 ? "OutOfStock" : totalQty <= p.ManualReorderPoint ? "LowStock" : "InStock",
                    ByWarehouse = pBalances
                        .Where(b => b.Quantity != 0)
                        .Select(b => new
                        {
                            Warehouse = warehouses.GetValueOrDefault(b.WarehouseId, $"WH-{b.WarehouseId}"),
                            Quantity = Math.Round(b.Quantity, 2)
                        })
                        .ToList()
                };
            })
            .ToList();

        if (outOfStockOnly)
            rows = rows.Where(r => r.Status == "OutOfStock").ToList();
        else if (lowStockOnly)
            rows = rows.Where(r => r.Status is "LowStock" or "OutOfStock").ToList();

        rows = rows
            .OrderBy(r => r.Status == "OutOfStock" ? 0 : r.Status == "LowStock" ? 1 : 2)
            .ThenBy(r => r.TotalQuantity)
            .ThenBy(r => r.Name)
            .ToList();

        var totalMatched = rows.Count;
        var truncated = totalMatched > limit;
        var returned = rows.Take(limit).ToList();

        return BuildResult(
            "search_products_stock",
            new { currency = currencyCode, totalMatched, returnedCount = returned.Count, items = returned },
            new { totalMatched, returnedCount = returned.Count, lowStockOnly, outOfStockOnly },
            truncated,
            asOfUtc,
            totalMatched == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetExpiringBatchesAsync(
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        int defaultExpiryWarningDays,
        DateTime asOfUtc)
    {
        var daysAhead = Math.Clamp(
            GetIntArg(arguments, "days_ahead", Math.Max(1, defaultExpiryWarningDays)),
            1,
            365);
        var includeExpired = GetBoolArg(arguments, "include_expired", defaultValue: true);
        var cutoffDate = asOfUtc.Date.AddDays(daysAhead);

        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .ToDictionary(w => w.WarehouseId, w => w.Name);

        var products = (await _productFacade.GetProductsAsync())
            .ToDictionary(p => p.ProductId);

        var batches = (await _productBatchFacade.GetProductBatchesAsync())
            .Where(b => accessibleWarehouseIds.Contains(b.WarehouseId) && b.ExpiryDate.HasValue)
            .Where(b => b.ExpiryDate!.Value.Date <= cutoffDate)
            .Where(b => includeExpired || b.ExpiryDate!.Value.Date >= asOfUtc.Date)
            .ToList();

        var batchIds = batches.Select(b => b.ProductBatchId).ToHashSet();
        var stockByBatch = (await _batchStockFacade.GetStockBalancesAsync())
            .Where(sb => batchIds.Contains(sb.ProductBatchId) && sb.Quantity > 0)
            .GroupBy(sb => sb.ProductBatchId)
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    TotalQty = g.Sum(x => x.Quantity),
                    Buckets = g.Select(x => new { x.Bucket, Quantity = Math.Round(x.Quantity, 2) }).ToList()
                });

        var items = batches
            .Where(b => stockByBatch.ContainsKey(b.ProductBatchId))
            .OrderBy(b => b.ExpiryDate)
            .Select(b =>
            {
                var product = products.GetValueOrDefault(b.ProductId);
                var stock = stockByBatch[b.ProductBatchId];
                var daysRemaining = (b.ExpiryDate!.Value.Date - asOfUtc.Date).Days;
                return new
                {
                    BatchNumber = b.BatchNumber ?? (b.IsUnbatched ? "Unbatched" : $"BATCH-{b.ProductBatchId}"),
                    Product = product?.Name ?? $"Product #{b.ProductId}",
                    Sku = product?.Sku ?? "â€”",
                    Warehouse = warehouses.GetValueOrDefault(b.WarehouseId, $"WH-{b.WarehouseId}"),
                    ExpiryDate = b.ExpiryDate.Value.ToString("yyyy-MM-dd"),
                    DaysRemaining = daysRemaining,
                    Status = daysRemaining < 0 ? "Expired" : "ExpiringSoon",
                    Quantity = Math.Round(stock.TotalQty, 2),
                    stock.Buckets
                };
            })
            .ToList();

        var truncated = items.Count > DefaultMaxRows;
        var returned = items.Take(DefaultMaxRows).ToList();

        return BuildResult(
            "get_expiring_batches",
            new { daysAhead, totalMatched = items.Count, returnedCount = returned.Count, items = returned },
            new { daysAhead, totalMatched = items.Count, returnedCount = returned.Count },
            truncated,
            asOfUtc,
            items.Count == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetSalesSummaryAsync(
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        string timeZoneId,
        DateTime asOfUtc)
    {
        var days = Math.Clamp(GetIntArg(arguments, "days", 30), 1, 365);
        var zone = ResolveTimeZone(timeZoneId);
        var localToday = TimeZoneInfo.ConvertTimeFromUtc(asOfUtc, zone).Date;
        var fromLocalDate = localToday.AddDays(-(days - 1));

        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .ToDictionary(w => w.WarehouseId, w => w.Name);

        var docs = (await _documentFacade.GetDocumentsAsync())
            .Where(d =>
                d.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
                d.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DocumentId);

        var postingDates = (await _postingFacade.GetPostingsAsync())
            .GroupBy(p => p.DocumentId)
            .ToDictionary(g => g.Key, g => g.Max(p => p.PostedUtc));

        var sales = (await _saleFacade.GetSalesAsync())
            .Where(s => accessibleWarehouseIds.Contains(s.WarehouseId))
            .Where(s => docs.TryGetValue(s.DocumentId, out var d) && !InactiveDocStatuses.Contains(d.Status))
            .Select(s =>
            {
                var doc = docs[s.DocumentId];
                var effectiveUtc = postingDates.TryGetValue(s.DocumentId, out var posted)
                    ? posted
                    : doc.CreatedUtc;
                var localDate = TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(effectiveUtc, DateTimeKind.Utc), zone).Date;
                return new { Sale = s, Doc = doc, LocalDate = localDate };
            })
            .Where(x => x.LocalDate >= fromLocalDate && x.LocalDate <= localToday)
            .ToList();

        var saleDocIds = sales.Select(x => x.Sale.DocumentId).ToHashSet();
        var saleLines = (await _saleLineFacade.GetSaleLinesAsync())
            .Where(l => saleDocIds.Contains(l.DocumentId))
            .ToList();

        var topProducts = saleLines
            .GroupBy(l => new { l.ProductId, l.ProductNameSnapshot })
            .Select(g => new
            {
                Product = g.Key.ProductNameSnapshot,
                UnitsSold = Math.Round(g.Sum(l => l.Quantity), 2),
                NetRevenue = Math.Round(g.Sum(l => l.NetAmount), 2),
                Cogs = Math.Round(g.Sum(l => l.CogsValue), 2)
            })
            .OrderByDescending(x => x.NetRevenue)
            .Take(10)
            .ToList();

        var totalRevenue = sales.Sum(x => x.Sale.TotalAmount);
        var invoiceCount = sales.Count;

        var recentInvoices = sales
            .OrderByDescending(x => x.LocalDate)
            .ThenByDescending(x => x.Sale.DocumentId)
            .Take(10)
            .Select(x => new
            {
                DocumentNo = x.Doc.DocumentNo ?? $"SALE-{x.Sale.DocumentId}",
                Date = x.LocalDate.ToString("yyyy-MM-dd"),
                Warehouse = warehouses.GetValueOrDefault(x.Sale.WarehouseId, $"WH-{x.Sale.WarehouseId}"),
                Status = x.Doc.Status,
                Amount = Math.Round(x.Sale.TotalAmount, 2)
            })
            .ToList();

        var payload = new
        {
            currency = currencyCode,
            periodDays = days,
            fromDate = fromLocalDate.ToString("yyyy-MM-dd"),
            toDate = localToday.ToString("yyyy-MM-dd"),
            invoiceCount,
            totalRevenue = Math.Round(totalRevenue, 2),
            averageInvoiceValue = invoiceCount > 0 ? Math.Round(totalRevenue / invoiceCount, 2) : 0m,
            totalCogs = Math.Round(saleLines.Sum(l => l.CogsValue), 2),
            topProducts,
            recentInvoices
        };

        return BuildResult(
            "get_sales_summary",
            payload,
            new { days, invoiceCount, totalRevenue = Math.Round(totalRevenue, 2) },
            wasTruncated: sales.Count > 10,
            asOfUtc,
            invoiceCount == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetPurchaseOrdersAsync(
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        DateTime asOfUtc)
    {
        var statusFilter = GetStringArg(arguments, "status")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", 15), 1, DefaultMaxRows);

        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .ToDictionary(w => w.WarehouseId, w => w.Name);

        var suppliers = (await _supplierFacade.GetSuppliersAsync())
            .ToDictionary(s => s.SupplierId, s => s.Name);

        var poDocs = (await _documentFacade.GetDocumentsAsync())
            .Where(d => d.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DocumentId);

        var poLines = (await _purchaseOrderLineFacade.GetPurchaseOrderLinesAsync())
            .GroupBy(l => l.DocumentId)
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    LineCount = g.Count(),
                    OrderedQty = g.Sum(l => l.OrderedQuantity),
                    ReceivedQty = g.Sum(l => l.NetReceivedQuantity),
                    EstimatedValue = g.Sum(l => l.OrderedQuantity * l.UnitCost)
                });

        var orders = (await _purchaseOrderFacade.GetPurchaseOrdersAsync())
            .Where(po => accessibleWarehouseIds.Contains(po.WarehouseId))
            .Where(po => poDocs.ContainsKey(po.DocumentId))
            .Select(po => new { Po = po, Doc = poDocs[po.DocumentId] })
            .ToList();

        if (!string.IsNullOrWhiteSpace(statusFilter) && !statusFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (statusFilter.Equals("Open", StringComparison.OrdinalIgnoreCase))
            {
                orders = orders.Where(x =>
                    x.Doc.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase) ||
                    x.Doc.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase) ||
                    x.Doc.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else
            {
                orders = orders.Where(x =>
                    x.Doc.Status.Equals(statusFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            }
        }

        orders = orders
            .OrderByDescending(x => x.Doc.CreatedUtc)
            .ToList();

        var totalMatched = orders.Count;
        var truncated = totalMatched > limit;

        var returned = orders.Take(limit).Select(x =>
        {
            poLines.TryGetValue(x.Po.DocumentId, out var lines);
            return new
            {
                DocumentNo = x.Doc.DocumentNo ?? $"PO-{x.Po.DocumentId}",
                Status = x.Doc.Status,
                Supplier = !string.IsNullOrWhiteSpace(x.Po.SupplierNameSnapshot)
                    ? x.Po.SupplierNameSnapshot
                    : suppliers.GetValueOrDefault(x.Po.SupplierId, $"Supplier #{x.Po.SupplierId}"),
                Warehouse = warehouses.GetValueOrDefault(x.Po.WarehouseId, $"WH-{x.Po.WarehouseId}"),
                ExpectedDate = x.Po.ExpectedDate?.ToString("yyyy-MM-dd") ?? "â€”",
                CreatedDate = x.Doc.CreatedUtc.ToString("yyyy-MM-dd"),
                LineCount = lines?.LineCount ?? 0,
                OrderedQty = Math.Round(lines?.OrderedQty ?? 0m, 2),
                ReceivedQty = Math.Round(lines?.ReceivedQty ?? 0m, 2),
                EstimatedValue = Math.Round(lines?.EstimatedValue ?? 0m, 2)
            };
        }).ToList();

        return BuildResult(
            "get_purchase_orders",
            new { currency = currencyCode, filter = statusFilter ?? "All", totalMatched, returnedCount = returned.Count, orders = returned },
            new { filter = statusFilter ?? "All", totalMatched, returnedCount = returned.Count },
            truncated,
            asOfUtc,
            totalMatched == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetReorderSuggestionsAsync(
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        DateTime asOfUtc)
    {
        var statusFilter = GetStringArg(arguments, "status")?.Trim();
        var includeAlerts = GetBoolArg(arguments, "include_alerts", defaultValue: true);

        var products = (await _productFacade.GetProductsAsync())
            .ToDictionary(p => p.ProductId);

        // ReorderSuggestion has no warehouse FK. Its input snapshot can aggregate stock across
        // locations, so only expose it when the caller can see every active warehouse.
        var allActiveWarehouseIds = (await _warehouseFacade.GetWarehousesAsync())
            .Select(w => w.WarehouseId)
            .ToHashSet();
        var canViewBusinessWideSuggestions = allActiveWarehouseIds.IsSubsetOf(accessibleWarehouseIds);
        var suggestions = canViewBusinessWideSuggestions
            ? await _reorderSuggestionFacade.GetReorderSuggestionsAsync()
            : [];
        if (!string.IsNullOrWhiteSpace(statusFilter) && !statusFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            suggestions = suggestions
                .Where(s => s.Status.Equals(statusFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        suggestions = suggestions
            .OrderByDescending(s => s.GeneratedUtc)
            .ToList();

        var totalSuggestions = suggestions.Count;
        var truncated = totalSuggestions > 15;
        var topSuggestions = suggestions.Take(15).Select(s =>
        {
            var product = products.GetValueOrDefault(s.ProductId);
            return new
            {
                s.SuggestionId,
                Product = product?.Name ?? $"Product #{s.ProductId}",
                Sku = product?.Sku ?? "â€”",
                s.Status,
                SaleableQty = Math.Round(s.SaleableQuantity, 2),
                EffectiveRop = s.EffectiveRop.HasValue ? Math.Round(s.EffectiveRop.Value, 2) : (decimal?)null,
                SuggestedQuantity = s.SuggestedQuantity.HasValue ? Math.Round(s.SuggestedQuantity.Value, 2) : (decimal?)null,
                EstimatedCost = s.EstimatedCost.HasValue ? Math.Round(s.EstimatedCost.Value, 2) : (decimal?)null,
                DaysOfStock = s.DaysOfStock.HasValue ? Math.Round(s.DaysOfStock.Value, 1) : (decimal?)null,
                GeneratedDate = s.GeneratedUtc.ToString("yyyy-MM-dd"),
                s.IsFallback,
                Explanation = s.Explanation.Length > 240 ? s.Explanation[..240] + "..." : s.Explanation
            };
        }).ToList();

        object? activeAlerts = null;
        if (includeAlerts)
        {
            var batchWarehouses = (await _productBatchFacade.GetProductBatchesAsync())
                .ToDictionary(b => b.ProductBatchId, b => b.WarehouseId);

            activeAlerts = (await _alertFacade.GetAlertsAsync())
                .Where(a => a.ResolvedUtc == null)
                .Where(a => IsAlertInAccessibleWarehouses(a, accessibleWarehouseIds, batchWarehouses))
                .OrderByDescending(a => a.LastObservedUtc)
                .Take(15)
                .Select(a => new
                {
                    a.AlertId,
                    a.AlertKind,
                    a.Severity,
                    Product = a.ProductId.HasValue && products.TryGetValue(a.ProductId.Value, out var p) ? p.Name : null,
                    a.SafeMessage,
                    LastObserved = a.LastObservedUtc.ToString("yyyy-MM-dd HH:mm")
                })
                .ToList();
        }

        return BuildResult(
            "get_reorder_suggestions",
            new
            {
                currency = currencyCode,
                totalSuggestions,
                returnedSuggestions = topSuggestions.Count,
                suggestions = topSuggestions,
                suggestionsScopeMessage = canViewBusinessWideSuggestions
                    ? null
                    : "Reorder suggestions are hidden because they are not yet stored with a warehouse-specific scope.",
                activeAlerts
            },
            new { totalSuggestions, returnedSuggestions = topSuggestions.Count, includeAlerts },
            truncated,
            asOfUtc,
            totalSuggestions == 0 ? "NO_DATA" : "OK",
            forecastRunId: suggestions.FirstOrDefault()?.ForecastRunId,
            suggestionId: suggestions.FirstOrDefault()?.SuggestionId);
    }

    private static bool IsAlertInAccessibleWarehouses(
        Alert alert,
        IReadOnlySet<long> accessibleWarehouseIds,
        IReadOnlyDictionary<long, long> batchWarehouseIds)
    {
        if (alert.ProductBatchId.HasValue)
        {
            return batchWarehouseIds.TryGetValue(alert.ProductBatchId.Value, out var batchWarehouseId) &&
                   accessibleWarehouseIds.Contains(batchWarehouseId);
        }

        // Known product-level alert keys encode the warehouse. Unknown formats fail closed.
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

    private static AiToolExecutionResult BuildResult(
        string toolName,
        object payload,
        object descriptor,
        bool wasTruncated,
        DateTime asOfUtc,
        string outcomeCode,
        long? forecastRunId = null,
        long? suggestionId = null)
    {
        return new AiToolExecutionResult(
            toolName,
            JsonSerializer.Serialize(payload, JsonOptions),
            JsonSerializer.Serialize(descriptor, JsonOptions),
            wasTruncated,
            asOfUtc,
            outcomeCode,
            forecastRunId,
            suggestionId);
    }

    private static string? GetStringArg(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        return args.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static int GetIntArg(JsonElement args, string name, int defaultValue)
    {
        if (args.ValueKind != JsonValueKind.Object) return defaultValue;
        if (args.TryGetProperty(name, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
                return val;
            if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var parsed))
                return parsed;
        }
        return defaultValue;
    }

    private static bool GetBoolArg(JsonElement args, string name, bool defaultValue = false)
    {
        if (args.ValueKind != JsonValueKind.Object) return defaultValue;
        if (args.TryGetProperty(name, out var prop))
        {
            if (prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return prop.GetBoolean();
            if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var parsed))
                return parsed;
        }
        return defaultValue;
    }

    private static TimeZoneInfo ResolveTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch { return TimeZoneInfo.Utc; }
    }

    private static JsonElement ParseSchema(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static IReadOnlyList<AiToolDefinition> BuildDefinitions() =>
    [
        new(
            "get_inventory_summary",
            "Get high-level SmartStock inventory KPIs across the user's accessible warehouses: active product count, total units on hand, total inventory value, low-stock and out-of-stock counts, open purchase orders, unresolved alerts, and pending reorder suggestions.",
            ParseSchema("""{"type":"object","properties":{}}""")),
        new(
            "search_products_stock",
            "Search active products and their current stock balances across accessible warehouses. Can filter by product name, SKU, barcode, category, low stock, or out of stock.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Optional search keyword for product name, SKU, barcode, or category." },
                "low_stock_only": { "type": "boolean", "description": "When true, return only low-stock and out-of-stock products." },
                "out_of_stock_only": { "type": "boolean", "description": "When true, return only out-of-stock products." },
                "limit": { "type": "integer", "description": "Maximum number of products to return (1 to 25). Defaults to 15." }
              }
            }
            """)),
        new(
            "get_expiring_batches",
            "List product batches in accessible warehouses that are expired or expiring within a specified number of days, with remaining bucket quantities.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "days_ahead": { "type": "integer", "description": "Number of days ahead to check (1 to 365). Defaults to business expiry warning days." },
                "include_expired": { "type": "boolean", "description": "Whether to include already-expired batches. Defaults to true." }
              }
            }
            """)),
        new(
            "get_sales_summary",
            "Summarize posted sales across accessible warehouses for the last N days: invoice count, total revenue, average invoice value, COGS, top 10 products by revenue, and recent invoices.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "days": { "type": "integer", "description": "Lookback window in days (1 to 365). Defaults to 30." }
              }
            }
            """)),
        new(
            "get_purchase_orders",
            "List purchase orders in accessible warehouses with supplier, warehouse, status, ordered/received quantities, expected date, and estimated value.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "status": { "type": "string", "description": "Filter by status: Open, Draft, Approved, PartiallyReceived, Closed, Cancelled, or All." },
                "limit": { "type": "integer", "description": "Maximum number of purchase orders to return (1 to 25). Defaults to 15." }
              }
            }
            """)),
        new(
            "get_reorder_suggestions",
            "Retrieve recent Smart Reorder suggestions and optionally active unresolved inventory alerts.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "status": { "type": "string", "description": "Optional status filter or All." },
                "include_alerts": { "type": "boolean", "description": "Whether to include active unresolved alerts. Defaults to true." }
              }
            }
            """))
    ];
}
