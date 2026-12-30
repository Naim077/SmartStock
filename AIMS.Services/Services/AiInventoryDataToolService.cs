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
    private readonly ICustomerFacade _customerFacade;
    private readonly IPaymentFacade _paymentFacade;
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
        ICustomerFacade customerFacade,
        IPaymentFacade paymentFacade,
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
        _customerFacade = customerFacade;
        _paymentFacade = paymentFacade;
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
                "get_suppliers" => await GetSuppliersAsync(
                    arguments, asOfUtc),
                "get_customers" => await GetCustomersAsync(
                    arguments, asOfUtc),
                "get_categories" => await GetCategoriesAsync(
                    asOfUtc),
                "get_warehouses" => await GetWarehousesAsync(
                    accessibleWarehouseIds, currencyCode, asOfUtc),
                "get_payments_summary" => await GetPaymentsSummaryAsync(
                    arguments, currencyCode, asOfUtc),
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
                        AiWarehouseScopePolicy.IsAlertVisible(a, accessibleWarehouseIds, summaryBatchWarehouses));

        // Suggestions are currently persisted without a first-class warehouse key. Do not expose
        // business-wide suggestions to a user whose assigned warehouse scope is narrower.
        var allActiveWarehouseIds = (await _warehouseFacade.GetWarehousesAsync())
            .Select(w => w.WarehouseId)
            .ToHashSet();
        var canViewBusinessWideSuggestions = AiWarehouseScopePolicy.CanViewBusinessWideSuggestions(allActiveWarehouseIds, accessibleWarehouseIds);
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
        var canViewBusinessWideSuggestions = AiWarehouseScopePolicy.CanViewBusinessWideSuggestions(allActiveWarehouseIds, accessibleWarehouseIds);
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
                .Where(a => AiWarehouseScopePolicy.IsAlertVisible(a, accessibleWarehouseIds, batchWarehouses))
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

    private async Task<AiToolExecutionResult> GetSuppliersAsync(
        JsonElement arguments,
        DateTime asOfUtc)
    {
        var activeOnly = GetBoolArg(arguments, "active_only", true);
        var query = GetStringArg(arguments, "query")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", DefaultMaxRows), 1, 50);

        var allSuppliers = (await _supplierFacade.GetSuppliersAsync()).ToList();
        var filtered = allSuppliers.AsEnumerable();

        if (activeOnly)
            filtered = filtered.Where(s => s.IsActive);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(s =>
                (!string.IsNullOrEmpty(s.Name) && s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(s.ContactName) && s.ContactName.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(s.Email) && s.Email.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        var matched = filtered.OrderBy(s => s.Name).ToList();
        var rows = matched.Take(limit).Select(s => new
        {
            s.SupplierId,
            s.Name,
            s.ContactName,
            s.IsActive,
            s.PaymentTermsDays,
            s.ConfiguredLeadTimeDays
        }).ToList();

        var activeCount = allSuppliers.Count(s => s.IsActive);
        var inactiveCount = allSuppliers.Count - activeCount;

        return BuildResult(
            "get_suppliers",
            new
            {
                activeOnly,
                totalSuppliers = allSuppliers.Count,
                activeCount,
                inactiveCount,
                matchedCount = matched.Count,
                returnedCount = rows.Count,
                suppliers = rows
            },
            new { activeOnly, totalMatched = matched.Count, returnedCount = rows.Count },
            wasTruncated: matched.Count > rows.Count,
            asOfUtc,
            rows.Count == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetCustomersAsync(
        JsonElement arguments,
        DateTime asOfUtc)
    {
        var activeOnly = GetBoolArg(arguments, "active_only", true);
        var query = GetStringArg(arguments, "query")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", DefaultMaxRows), 1, 50);

        var allCustomers = (await _customerFacade.GetCustomersAsync()).ToList();
        var filtered = allCustomers.AsEnumerable();

        if (activeOnly)
            filtered = filtered.Where(c => c.IsActive);

        if (!string.IsNullOrWhiteSpace(query))
            filtered = filtered.Where(c => !string.IsNullOrEmpty(c.Name) && c.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

        var matched = filtered.OrderBy(c => c.Name).ToList();
        var rows = matched.Take(limit).Select(c => new
        {
            c.CustomerId,
            c.Name,
            c.IsActive,
            c.IsWalkIn,
            c.CreditLimit
        }).ToList();

        var activeCount = allCustomers.Count(c => c.IsActive);
        return BuildResult(
            "get_customers",
            new
            {
                activeOnly,
                totalCustomers = allCustomers.Count,
                activeCount,
                inactiveCount = allCustomers.Count - activeCount,
                walkInCount = allCustomers.Count(c => c.IsWalkIn),
                matchedCount = matched.Count,
                returnedCount = rows.Count,
                customers = rows
            },
            new { activeOnly, totalMatched = matched.Count, returnedCount = rows.Count },
            wasTruncated: matched.Count > rows.Count,
            asOfUtc,
            rows.Count == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetCategoriesAsync(DateTime asOfUtc)
    {
        var categories = (await _categoryFacade.GetCategoriesAsync()).OrderBy(c => c.Name).ToList();
        var activeProducts = (await _productFacade.GetProductsAsync()).Where(p => p.IsActive).ToList();
        var counts = activeProducts
            .GroupBy(p => p.CategoryId)
            .ToDictionary(g => g.Key, g => g.Count());

        var rows = categories.Select(c => new
        {
            c.CategoryId,
            c.Name,
            c.ParentCategoryId,
            activeProductCount = counts.TryGetValue(c.CategoryId, out var count) ? count : 0
        }).ToList();

        return BuildResult(
            "get_categories",
            new
            {
                totalCategories = rows.Count,
                categories = rows
            },
            new { totalCategories = rows.Count },
            wasTruncated: false,
            asOfUtc,
            rows.Count == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetWarehousesAsync(
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        DateTime asOfUtc)
    {
        var warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(w => accessibleWarehouseIds.Contains(w.WarehouseId))
            .OrderBy(w => w.Name)
            .ToList();

        var balances = (await _stockBalanceFacade.GetProductStockBalancesAsync())
            .Where(b => accessibleWarehouseIds.Contains(b.WarehouseId))
            .GroupBy(b => b.WarehouseId)
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    ProductCount = g.Select(x => x.ProductId).Distinct().Count(),
                    TotalUnits = g.Sum(x => x.Quantity),
                    TotalValue = g.Sum(x => x.InventoryValue)
                });

        var rows = warehouses.Select(w =>
        {
            balances.TryGetValue(w.WarehouseId, out var stats);
            return new
            {
                w.WarehouseId,
                w.Code,
                w.Name,
                w.IsActive,
                skuCount = stats?.ProductCount ?? 0,
                totalUnits = stats?.TotalUnits ?? 0m,
                totalValue = stats?.TotalValue ?? 0m
            };
        }).ToList();

        return BuildResult(
            "get_warehouses",
            new
            {
                currency = currencyCode,
                warehouseCount = rows.Count,
                warehouses = rows
            },
            new { warehouseCount = rows.Count },
            wasTruncated: false,
            asOfUtc,
            rows.Count == 0 ? "NO_DATA" : "OK");
    }

    private async Task<AiToolExecutionResult> GetPaymentsSummaryAsync(
        JsonElement arguments,
        string currencyCode,
        DateTime asOfUtc)
    {
        var days = Math.Clamp(GetIntArg(arguments, "days", 30), 1, 365);
        var kindFilter = GetStringArg(arguments, "payment_kind")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", 15), 1, 25);
        var cutoff = asOfUtc.AddDays(-days);

        var documents = (await _documentFacade.GetDocumentsAsync())
            .ToDictionary(d => d.DocumentId);

        var payments = (await _paymentFacade.GetPaymentsAsync())
            .Where(p => documents.TryGetValue(p.DocumentId, out var doc) && doc.CreatedUtc >= cutoff)
            .ToList();

        if (!string.IsNullOrWhiteSpace(kindFilter) && !kindFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            payments = payments.Where(p => string.Equals(p.PaymentKind, kindFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        var byKind = payments
            .GroupBy(p => p.PaymentKind)
            .Select(g => new { paymentKind = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.totalAmount)
            .ToList();

        var byMethod = payments
            .GroupBy(p => p.Method)
            .Select(g => new { method = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.totalAmount)
            .ToList();

        var recent = payments
            .OrderByDescending(p => documents[p.DocumentId].CreatedUtc)
            .Take(limit)
            .Select(p =>
            {
                var doc = documents[p.DocumentId];
                return new
                {
                    p.DocumentId,
                    doc.DocumentNo,
                    doc.Status,
                    doc.CreatedUtc,
                    p.PaymentKind,
                    p.Method,
                    p.Amount,
                    p.CustomerId,
                    p.SupplierId
                };
            })
            .ToList();

        return BuildResult(
            "get_payments_summary",
            new
            {
                currency = currencyCode,
                days,
                paymentCount = payments.Count,
                totalAmount = payments.Sum(p => p.Amount),
                byKind,
                byMethod,
                recentPayments = recent
            },
            new { days, paymentCount = payments.Count, returnedCount = recent.Count },
            wasTruncated: payments.Count > recent.Count,
            asOfUtc,
            payments.Count == 0 ? "NO_DATA" : "OK");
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
            """)),
        new(
            "get_suppliers",
            "List suppliers and return exact active/inactive supplier counts, names, contact names, payment terms, and configured lead times.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "active_only": { "type": "boolean", "description": "When true (default), return only active suppliers." },
                "query": { "type": "string", "description": "Optional search keyword for supplier name, contact name, or email." },
                "limit": { "type": "integer", "description": "Maximum number of suppliers to return (1 to 50). Defaults to 25." }
              }
            }
            """)),
        new(
            "get_customers",
            "List customers and return exact active/inactive/walk-in customer counts, names, and credit limits (no PII).",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "active_only": { "type": "boolean", "description": "When true (default), return only active customers." },
                "query": { "type": "string", "description": "Optional search keyword for customer name." },
                "limit": { "type": "integer", "description": "Maximum number of customers to return (1 to 50). Defaults to 25." }
              }
            }
            """)),
        new(
            "get_categories",
            "List product categories and the number of active products in each category.",
            ParseSchema("""{"type":"object","properties":{}}""")),
        new(
            "get_warehouses",
            "List accessible warehouses with code, name, active status, SKU count, total units, and total inventory value.",
            ParseSchema("""{"type":"object","properties":{}}""")),
        new(
            "get_payments_summary",
            "Summarize payments over the last N days grouped by payment kind and method, with recent payment records.",
            ParseSchema("""
            {
              "type": "object",
              "properties": {
                "days": { "type": "integer", "description": "Lookback window in days (1 to 365). Defaults to 30." },
                "payment_kind": { "type": "string", "description": "Optional filter by payment kind or All." },
                "limit": { "type": "integer", "description": "Maximum recent payments to return (1 to 25). Defaults to 15." }
              }
            }
            """))
    ];
}
