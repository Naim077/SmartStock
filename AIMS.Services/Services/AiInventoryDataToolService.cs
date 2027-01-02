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
        bool isOwner = false,
        Guid? actorUserId = null,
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
                    arguments, accessibleWarehouseIds, isOwner, asOfUtc),
                "get_customers" => await GetCustomersAsync(
                    arguments, accessibleWarehouseIds, isOwner, asOfUtc),
                "get_categories" => await GetCategoriesAsync(
                    accessibleWarehouseIds, isOwner, asOfUtc),
                "get_warehouses" => await GetWarehousesAsync(
                    accessibleWarehouseIds, currencyCode, asOfUtc),
                "get_payments_summary" => await GetPaymentsSummaryAsync(
                    arguments, accessibleWarehouseIds, isOwner, currencyCode, asOfUtc),
                "add_category" => await AddCategoryAsync(arguments, isOwner, asOfUtc),
                "add_supplier" => await AddSupplierAsync(arguments, isOwner, asOfUtc),
                "add_warehouse" => await AddWarehouseAsync(arguments, isOwner, asOfUtc),
                "add_product" => await AddProductAsync(arguments, isOwner, asOfUtc),
                "update_product_image" => await UpdateProductImageAsync(arguments, isOwner, asOfUtc),
                "update_reorder_suggestion" => await UpdateReorderSuggestionAsync(arguments, isOwner, actorUserId, asOfUtc),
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
                    ImageUrl = p.ImageAssetReference,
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
        IReadOnlySet<long> accessibleWarehouseIds,
        bool isOwner,
        DateTime asOfUtc)
    {
        var activeOnly = GetBoolArg(arguments, "active_only", true);
        var query = GetStringArg(arguments, "query")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", DefaultMaxRows), 1, 50);

        var allSuppliers = (await _supplierFacade.GetSuppliersAsync()).ToList();
        if (!isOwner)
        {
            var scopedPoSuppliers = (await _purchaseOrderFacade.GetPurchaseOrdersAsync())
                .Where(po => accessibleWarehouseIds.Contains(po.WarehouseId))
                .Select(po => po.SupplierId)
                .ToHashSet();
            allSuppliers = allSuppliers
                .Where(s => scopedPoSuppliers.Contains(s.SupplierId))
                .ToList();
        }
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
        IReadOnlySet<long> accessibleWarehouseIds,
        bool isOwner,
        DateTime asOfUtc)
    {
        var activeOnly = GetBoolArg(arguments, "active_only", true);
        var query = GetStringArg(arguments, "query")?.Trim();
        var limit = Math.Clamp(GetIntArg(arguments, "limit", DefaultMaxRows), 1, 50);

        var allCustomers = (await _customerFacade.GetCustomersAsync()).ToList();
        if (!isOwner)
        {
            var scopedCustomers = (await _saleFacade.GetSalesAsync())
                .Where(s => accessibleWarehouseIds.Contains(s.WarehouseId))
                .Select(s => s.CustomerId)
                .ToHashSet();
            allCustomers = allCustomers
                .Where(c => scopedCustomers.Contains(c.CustomerId))
                .ToList();
        }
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

    private async Task<AiToolExecutionResult> GetCategoriesAsync(
        IReadOnlySet<long> accessibleWarehouseIds,
        bool isOwner,
        DateTime asOfUtc)
    {
        var categories = (await _categoryFacade.GetCategoriesAsync()).OrderBy(c => c.Name).ToList();
        var activeProducts = (await _productFacade.GetProductsAsync()).Where(p => p.IsActive).ToList();
        if (!isOwner)
        {
            var scopedProductIds = (await _stockBalanceFacade.GetProductStockBalancesAsync())
                .Where(b => accessibleWarehouseIds.Contains(b.WarehouseId))
                .Select(b => b.ProductId)
                .ToHashSet();
            activeProducts = activeProducts
                .Where(p => scopedProductIds.Contains(p.ProductId))
                .ToList();
        }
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
        IReadOnlySet<long> accessibleWarehouseIds,
        bool isOwner,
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

        if (!isOwner)
        {
            var scopedSales = (await _saleFacade.GetSalesAsync())
                .Where(s => accessibleWarehouseIds.Contains(s.WarehouseId))
                .Select(s => s.DocumentId)
                .ToHashSet();
            var scopedPos = (await _purchaseOrderFacade.GetPurchaseOrdersAsync())
                .Where(po => accessibleWarehouseIds.Contains(po.WarehouseId))
                .Select(po => po.DocumentId)
                .ToHashSet();

            // Fail closed: exclude unlinked payments for partial-warehouse users.
            payments = payments
                .Where(p =>
                    (p.AppliedToSaleId.HasValue && scopedSales.Contains(p.AppliedToSaleId.Value)) ||
                    (p.PurchaseOrderId.HasValue && scopedPos.Contains(p.PurchaseOrderId.Value)))
                .ToList();
        }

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

    private AiToolExecutionResult ForbiddenWrite(string toolName, DateTime asOfUtc) =>
        BuildResult(
            toolName,
            new { error = "Only an Owner can perform write operations via the AI Assistant." },
            new { error = "forbidden_non_owner" },
            wasTruncated: false,
            asOfUtc,
            "FORBIDDEN");

    private async Task<AiToolExecutionResult> AddCategoryAsync(JsonElement arguments, bool isOwner, DateTime asOfUtc)
    {
        if (!isOwner) return ForbiddenWrite("add_category", asOfUtc);

        var name = GetStringArg(arguments, "name")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return BuildResult("add_category", new { error = "Category name is required." }, new { error = "missing_name" }, false, asOfUtc, "INVALID_INPUT");

        var normalized = name.ToUpperInvariant();
        var existing = (await _categoryFacade.GetCategoriesAsync())
            .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return BuildResult("add_category", new { error = $"Category '{name}' already exists (ID {existing.CategoryId}).", existing.CategoryId }, new { error = "duplicate" }, false, asOfUtc, "DUPLICATE");

        var parentId = GetIntArg(arguments, "parent_category_id", 0);
        var category = new Category
        {
            Name = name,
            NormalizedName = normalized,
            ParentCategoryId = parentId > 0 ? parentId : null
        };
        await _categoryFacade.AddCategoryAsync(category);

        return BuildResult(
            "add_category",
            new { created = true, category.CategoryId, category.Name, category.ParentCategoryId },
            new { created = true, categoryId = category.CategoryId },
            false,
            asOfUtc,
            "OK");
    }

    private async Task<AiToolExecutionResult> AddSupplierAsync(JsonElement arguments, bool isOwner, DateTime asOfUtc)
    {
        if (!isOwner) return ForbiddenWrite("add_supplier", asOfUtc);

        var name = GetStringArg(arguments, "name")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return BuildResult("add_supplier", new { error = "Supplier name is required." }, new { error = "missing_name" }, false, asOfUtc, "INVALID_INPUT");

        var existing = (await _supplierFacade.GetSuppliersAsync())
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return BuildResult("add_supplier", new { error = $"Supplier '{name}' already exists (ID {existing.SupplierId}).", existing.SupplierId }, new { error = "duplicate" }, false, asOfUtc, "DUPLICATE");

        var paymentTerms = (short)Math.Clamp(GetIntArg(arguments, "payment_terms_days", 0), 0, 365);
        var leadTime = GetDecimalArg(arguments, "lead_time_days");

        var supplier = new Supplier
        {
            Name = name,
            ContactName = GetStringArg(arguments, "contact_name")?.Trim(),
            Email = GetStringArg(arguments, "email")?.Trim(),
            Phone = GetStringArg(arguments, "phone")?.Trim(),
            Address = GetStringArg(arguments, "address")?.Trim(),
            PaymentTermsDays = paymentTerms,
            ConfiguredLeadTimeDays = leadTime.HasValue && leadTime.Value > 0 ? Math.Round(leadTime.Value, 2) : null,
            IsActive = true
        };
        await _supplierFacade.AddSupplierAsync(supplier);

        return BuildResult(
            "add_supplier",
            new { created = true, supplier.SupplierId, supplier.Name, supplier.ContactName, supplier.PaymentTermsDays, supplier.ConfiguredLeadTimeDays, supplier.IsActive },
            new { created = true, supplierId = supplier.SupplierId },
            false,
            asOfUtc,
            "OK");
    }

    private async Task<AiToolExecutionResult> AddWarehouseAsync(JsonElement arguments, bool isOwner, DateTime asOfUtc)
    {
        if (!isOwner) return ForbiddenWrite("add_warehouse", asOfUtc);

        var code = GetStringArg(arguments, "code")?.Trim();
        var name = GetStringArg(arguments, "name")?.Trim();
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
            return BuildResult("add_warehouse", new { error = "Both warehouse code and name are required." }, new { error = "missing_fields" }, false, asOfUtc, "INVALID_INPUT");

        var existing = (await _warehouseFacade.GetWarehousesAsync())
            .FirstOrDefault(w => string.Equals(w.Code, code, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return BuildResult("add_warehouse", new { error = $"Warehouse code '{code}' already exists (ID {existing.WarehouseId}).", existing.WarehouseId }, new { error = "duplicate" }, false, asOfUtc, "DUPLICATE");

        var warehouse = new Warehouse
        {
            Code = code,
            Name = name,
            Address = GetStringArg(arguments, "address")?.Trim(),
            IsActive = true,
            CreatedUtc = asOfUtc
        };
        await _warehouseFacade.AddWarehouseAsync(warehouse);

        return BuildResult(
            "add_warehouse",
            new { created = true, warehouse.WarehouseId, warehouse.Code, warehouse.Name, warehouse.Address, warehouse.IsActive },
            new { created = true, warehouseId = warehouse.WarehouseId },
            false,
            asOfUtc,
            "OK");
    }

    private async Task<AiToolExecutionResult> AddProductAsync(JsonElement arguments, bool isOwner, DateTime asOfUtc)
    {
        if (!isOwner) return ForbiddenWrite("add_product", asOfUtc);

        var sku = GetStringArg(arguments, "sku")?.Trim();
        var name = GetStringArg(arguments, "name")?.Trim();
        var baseUnit = GetStringArg(arguments, "base_unit")?.Trim();
        if (string.IsNullOrWhiteSpace(sku) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUnit))
            return BuildResult("add_product", new { error = "sku, name, and base_unit are required." }, new { error = "missing_fields" }, false, asOfUtc, "INVALID_INPUT");

        var existing = (await _productFacade.GetProductsAsync())
            .FirstOrDefault(p => string.Equals(p.Sku, sku, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return BuildResult("add_product", new { error = $"Product SKU '{sku}' already exists (ID {existing.ProductId}).", existing.ProductId }, new { error = "duplicate" }, false, asOfUtc, "DUPLICATE");

        var categories = (await _categoryFacade.GetCategoriesAsync()).ToList();
        var categoryId = GetIntArg(arguments, "category_id", 0);
        var categoryName = GetStringArg(arguments, "category_name")?.Trim();
        var category = categoryId > 0
            ? categories.FirstOrDefault(c => c.CategoryId == categoryId)
            : !string.IsNullOrWhiteSpace(categoryName)
                ? categories.FirstOrDefault(c => string.Equals(c.Name, categoryName, StringComparison.OrdinalIgnoreCase))
                : null;
        if (category == null)
            return BuildResult("add_product", new { error = "A valid category_id or existing category_name is required. Use get_categories or add_category first." }, new { error = "category_not_found" }, false, asOfUtc, "INVALID_INPUT");

        long? supplierId = null;
        var rawSupplierId = GetIntArg(arguments, "supplier_id", 0);
        var supplierName = GetStringArg(arguments, "supplier_name")?.Trim();
        if (rawSupplierId > 0)
            supplierId = rawSupplierId;
        else if (!string.IsNullOrWhiteSpace(supplierName))
            supplierId = (await _supplierFacade.GetSuppliersAsync())
                .FirstOrDefault(s => string.Equals(s.Name, supplierName, StringComparison.OrdinalIgnoreCase))?.SupplierId;

        var sellingPrice = Math.Max(0m, GetDecimalArg(arguments, "selling_price") ?? 0m);
        var purchaseCost = Math.Max(0m, GetDecimalArg(arguments, "purchase_cost") ?? 0m);
        var reorderPoint = Math.Max(0m, GetDecimalArg(arguments, "reorder_point") ?? 0m);
        var barcode = GetStringArg(arguments, "barcode")?.Trim();
        var imageUrl = GetStringArg(arguments, "image_url")?.Trim();
        if (!string.IsNullOrWhiteSpace(imageUrl) && !IsValidImageReference(imageUrl))
            return BuildResult(
                "add_product",
                new { error = "image_url must be a valid http(s) image URL or an application-relative path beginning with '/'. Protocol-relative URLs are not allowed." },
                new { error = "invalid_image_url" },
                false,
                asOfUtc,
                "INVALID_INPUT");

        if (imageUrl?.Length > 500)
            return BuildResult("add_product", new { error = "image_url must be 500 characters or fewer." }, new { error = "image_url_too_long" }, false, asOfUtc, "INVALID_INPUT");

        var product = new Product
        {
            CategoryId = category.CategoryId,
            PreferredSupplierId = supplierId,
            Sku = sku,
            NormalizedSku = sku.ToUpperInvariant(),
            Barcode = barcode,
            NormalizedBarcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.ToUpperInvariant(),
            Name = name,
            BaseUnit = baseUnit,
            QuantityScale = 2,
            QuantityIncrement = 1m,
            SellingUnitPrice = Math.Round(sellingPrice, 2),
            DefaultPurchaseUnitCost = Math.Round(purchaseCost, 2),
            ReorderMode = "Auto",
            ManualReorderPoint = Math.Round(reorderPoint, 2),
            PackQuantity = 1m,
            MinimumOrderQuantity = 1m,
            ExpiryTracked = GetBoolArg(arguments, "expiry_tracked", false),
            ImageAssetReference = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl,
            IsActive = true,
            ActivatedUtc = asOfUtc
        };
        await _productFacade.AddProductAsync(product);

        return BuildResult(
            "add_product",
            new
            {
                created = true,
                product.ProductId,
                product.Sku,
                product.Name,
                categoryName = category.Name,
                product.BaseUnit,
                product.SellingUnitPrice,
                product.DefaultPurchaseUnitCost,
                product.ManualReorderPoint,
                product.ExpiryTracked,
                product.ImageAssetReference
            },
            new { created = true, productId = product.ProductId },
            false,
            asOfUtc,
            "OK");
    }

    private async Task<AiToolExecutionResult> UpdateProductImageAsync(
        JsonElement arguments,
        bool isOwner,
        DateTime asOfUtc)
    {
        if (!isOwner)
            return ForbiddenWrite("update_product_image", asOfUtc);

        var productId = GetIntArg(arguments, "product_id", 0);
        var imageUrl = GetStringArg(arguments, "image_url");
        if (productId <= 0 || imageUrl == null)
            return BuildResult(
                "update_product_image",
                new { error = "product_id and image_url are required. Use an empty image_url to remove the current image." },
                new { error = "missing_fields" },
                false,
                asOfUtc,
                "INVALID_INPUT");

        imageUrl = imageUrl.Trim();
        if (imageUrl.Length > 500)
            return BuildResult(
                "update_product_image",
                new { error = "image_url must be 500 characters or fewer." },
                new { error = "image_url_too_long" },
                false,
                asOfUtc,
                "INVALID_INPUT");

        if (!string.IsNullOrWhiteSpace(imageUrl) && !IsValidImageReference(imageUrl))
            return BuildResult(
                "update_product_image",
                new { error = "image_url must be a valid http(s) image URL or an application-relative path beginning with '/'. Protocol-relative URLs are not allowed." },
                new { error = "invalid_image_url" },
                false,
                asOfUtc,
                "INVALID_INPUT");

        var product = await _productFacade.GetProductByIdAsync(productId);
        if (product == null)
            return BuildResult(
                "update_product_image",
                new { error = $"Product #{productId} was not found." },
                new { error = "product_not_found" },
                false,
                asOfUtc,
                "NO_DATA");

        var previousImageUrl = product.ImageAssetReference;
        product.ImageAssetReference = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl;
        var updated = await _productFacade.UpdateProductAsync(product);
        if (!updated)
            return BuildResult(
                "update_product_image",
                new { error = $"Product #{productId} could not be updated." },
                new { error = "update_failed" },
                false,
                asOfUtc,
                "ERROR");

        return BuildResult(
            "update_product_image",
            new
            {
                updated = true,
                product.ProductId,
                product.Sku,
                product.Name,
                previousImageUrl,
                imageUrl = product.ImageAssetReference,
                imageRemoved = product.ImageAssetReference == null
            },
            new
            {
                updated = true,
                productId = product.ProductId,
                imageRemoved = product.ImageAssetReference == null
            },
            false,
            asOfUtc,
            "OK");
    }

    private static bool IsValidImageReference(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 500)
            return false;

        if (value.StartsWith("//", StringComparison.Ordinal) ||
            value.Contains('\\'))
            return false;

        if (value.StartsWith("/", StringComparison.Ordinal))
            return true;

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               !string.IsNullOrWhiteSpace(uri.Host) &&
               string.IsNullOrEmpty(uri.UserInfo);
    }

    private async Task<AiToolExecutionResult> UpdateReorderSuggestionAsync(
        JsonElement arguments,
        bool isOwner,
        Guid? actorUserId,
        DateTime asOfUtc)
    {
        if (!isOwner) return ForbiddenWrite("update_reorder_suggestion", asOfUtc);

        var suggestionId = GetIntArg(arguments, "suggestion_id", 0);
        var action = GetStringArg(arguments, "action")?.Trim();
        var reason = GetStringArg(arguments, "reason")?.Trim();

        if (suggestionId <= 0 || string.IsNullOrWhiteSpace(action))
            return BuildResult("update_reorder_suggestion", new { error = "suggestion_id and action ('Approve', 'Reject', or 'Note') are required." }, new { error = "missing_fields" }, false, asOfUtc, "INVALID_INPUT");

        var suggestion = await _reorderSuggestionFacade.GetReorderSuggestionByIdAsync(suggestionId);
        if (suggestion == null)
            return BuildResult("update_reorder_suggestion", new { error = $"Reorder suggestion #{suggestionId} not found." }, new { error = "not_found" }, false, asOfUtc, "NO_DATA");

        if (action.Equals("Approve", StringComparison.OrdinalIgnoreCase))
            suggestion.Status = "Approved";
        else if (action.Equals("Reject", StringComparison.OrdinalIgnoreCase))
            suggestion.Status = "Rejected";
        else if (!action.Equals("Note", StringComparison.OrdinalIgnoreCase))
            return BuildResult("update_reorder_suggestion", new { error = "action must be 'Approve', 'Reject', or 'Note'." }, new { error = "invalid_action" }, false, asOfUtc, "INVALID_INPUT");

        suggestion.OutcomeByUserId = actorUserId;
        suggestion.OutcomeUtc = asOfUtc;
        suggestion.OutcomeReason = string.IsNullOrWhiteSpace(reason)
            ? $"Updated via AI Assistant ({suggestion.Status})."
            : reason;

        var updated = await _reorderSuggestionFacade.UpdateReorderSuggestionAsync(suggestion);
        return BuildResult(
            "update_reorder_suggestion",
            new { updated, suggestion.SuggestionId, suggestion.ProductId, suggestion.Status, suggestion.OutcomeReason },
            new { updated, suggestionId = suggestion.SuggestionId, status = suggestion.Status },
            false,
            asOfUtc,
            updated ? "OK" : "ERROR",
            suggestionId: suggestion.SuggestionId);
    }

    private static decimal? GetDecimalArg(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        if (args.TryGetProperty(name, out var prop))
        {
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var val))
                return val;
            if (prop.ValueKind == JsonValueKind.String && decimal.TryParse(prop.GetString(), out var parsed))
                return parsed;
        }
        return null;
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
        if (string.IsNullOrWhiteSpace(id)) return BangladeshTime.Zone;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch { return BangladeshTime.Zone; }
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
            """)),
        new(
            "add_category",
            "Owner-only write tool: create a new product category.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["name"],
              "properties": {
                "name": { "type": "string", "description": "Unique category name." },
                "parent_category_id": { "type": "integer", "description": "Optional parent category ID." }
              }
            }
            """)),
        new(
            "add_supplier",
            "Owner-only write tool: create a new active supplier.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["name"],
              "properties": {
                "name": { "type": "string", "description": "Unique supplier name." },
                "contact_name": { "type": "string" },
                "email": { "type": "string" },
                "phone": { "type": "string" },
                "address": { "type": "string" },
                "payment_terms_days": { "type": "integer", "description": "Payment terms in days (0-365)." },
                "lead_time_days": { "type": "number", "description": "Expected delivery lead time in days." }
              }
            }
            """)),
        new(
            "add_warehouse",
            "Owner-only write tool: create a new active warehouse.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["code", "name"],
              "properties": {
                "code": { "type": "string", "description": "Unique short warehouse code (e.g. WH-3)." },
                "name": { "type": "string", "description": "Warehouse display name." },
                "address": { "type": "string" }
              }
            }
            """)),
        new(
            "add_product",
            "Owner-only write tool: create a new active product in SmartStock.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["sku", "name", "base_unit", "selling_price", "purchase_cost"],
              "properties": {
                "sku": { "type": "string", "description": "Unique product SKU." },
                "name": { "type": "string", "description": "Product name." },
                "category_id": { "type": "integer", "description": "Existing category ID (or provide category_name)." },
                "category_name": { "type": "string", "description": "Existing category name (or provide category_id)." },
                "base_unit": { "type": "string", "description": "Unit of measure (e.g. kg, pcs, L)." },
                "selling_price": { "type": "number", "description": "Selling unit price." },
                "purchase_cost": { "type": "number", "description": "Default purchase unit cost." },
                "reorder_point": { "type": "number", "description": "Manual reorder point." },
                "supplier_id": { "type": "integer" },
                "supplier_name": { "type": "string" },
                "barcode": { "type": "string" },
                "expiry_tracked": { "type": "boolean" },
                "image_url": { "type": "string", "maxLength": 500, "description": "Optional product image URL. Use an https:// URL or an app-relative path such as /images/products/item.jpg. Omit it to use the default placeholder." }
              }
            }
            """)),
        new(
            "update_product_image",
            "Owner-only write tool: set, replace, or remove the image URL for an existing product. Use an existing product_id from search_products_stock. Pass an empty image_url string to remove the image.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["product_id", "image_url"],
              "properties": {
                "product_id": { "type": "integer", "description": "Existing SmartStock product ID." },
                "image_url": { "type": "string", "maxLength": 500, "description": "An https:// image URL or application-relative path such as /images/products/item.jpg. Pass an empty string to remove the current image." }
              }
            }
            """)),
        new(
            "update_reorder_suggestion",
            "Owner-only write tool: Approve, Reject, or add a review Note to an existing Smart Reorder suggestion.",
            ParseSchema("""
            {
              "type": "object",
              "required": ["suggestion_id", "action"],
              "properties": {
                "suggestion_id": { "type": "integer", "description": "ID of the ReorderSuggestion to update." },
                "action": { "type": "string", "description": "One of: Approve, Reject, Note." },
                "reason": { "type": "string", "description": "Optional explanation or review note." }
              }
            }
            """))
    ];
}
