using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public class DashboardController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IProductFacade _products;
    private readonly IProductStockBalanceFacade _stock;
    private readonly ISaleFacade _sales;
    private readonly IPurchaseOrderFacade _purchases;
    private readonly IDocumentFacade _documents;
    private readonly IPostingFacade _postings;
    private readonly IWarehouseFacade _warehouses;
    private readonly IBusinessSettingsFacade _settings;

    public DashboardController(
        ApplicationDbContext db,
        IProductFacade products,
        IProductStockBalanceFacade stock,
        ISaleFacade sales,
        IPurchaseOrderFacade purchases,
        IDocumentFacade documents,
        IPostingFacade postings,
        IWarehouseFacade warehouses,
        IBusinessSettingsFacade settings)
    {
        _db = db;
        _products = products;
        _stock = stock;
        _sales = sales;
        _purchases = purchases;
        _documents = documents;
        _postings = postings;
        _warehouses = warehouses;
        _settings = settings;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var settings = (await _settings.GetBusinessSettingsesAsync()).FirstOrDefault();
        var zone = ResolveTimeZone(settings?.TimeZoneId);

        var warehouses = await _warehouses.GetWarehousesAsync();
        var allowedWarehouseIds = warehouses.Select(x => x.WarehouseId).ToHashSet();

        var currentUserId = Guid.Empty;
        if (!User.IsInRole("Owner"))
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out currentUserId))
                return Forbid();

            allowedWarehouseIds.IntersectWith(await _warehouses.GetAssignedWarehouseIdsAsync(currentUserId));
        }

        var products = (await _products.GetProductsAsync())
            .Where(x => x.IsActive)
            .ToList();

        var balances = (await _stock.GetProductStockBalancesAsync())
            .Where(x => allowedWarehouseIds.Contains(x.WarehouseId))
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                x => x.Key,
                x => new
                {
                    Qty = x.Sum(b => b.Quantity),
                    Value = x.Sum(b => b.InventoryValue)
                });

        var stockRows = products
            .Select(product =>
            {
                balances.TryGetValue(product.ProductId, out var balance);
                var quantity = balance?.Qty ?? 0m;

                return new DashboardStockRowViewModel
                {
                    Name = product.Name,
                    Sku = product.Sku,
                    Unit = product.BaseUnit,
                    Quantity = quantity,
                    ReorderPoint = product.ManualReorderPoint,
                    IsOutOfStock = quantity <= 0
                };
            })
            .ToList();

        var docs = await _documents.GetDocumentsAsync();
        var saleDocumentLookup = docs
            .Where(x => x.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
                        x.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.DocumentId);
        var sales = (await _sales.GetSalesAsync())
            .Where(x => allowedWarehouseIds.Contains(x.WarehouseId))
            .ToList();

        if (User.IsInRole("Sales Staff"))
            sales = sales.Where(x =>
                saleDocumentLookup.TryGetValue(x.DocumentId, out var saleDocument) &&
                saleDocument.CreatedByUserId == currentUserId).ToList();

        var saleDocs = docs
            .Where(x =>
                x.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
                x.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.DocumentId);

        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
        var trendStartDate = today.AddDays(-29);
        var trendEndExclusive = today.AddDays(1);
        var isOwnerOrManager = User.IsInRole("Owner") || User.IsInRole("Manager");
        var isSalesStaff = User.IsInRole("Sales Staff");

        var todayPostedDocumentIds = (await _postings.GetPostingsAsync())
            .Where(x => ToLocal(x.PostedUtc, zone).Date == today)
            .Select(x => x.DocumentId)
            .ToHashSet();

        var todaySales = sales
            .Where(x =>
                todayPostedDocumentIds.Contains(x.DocumentId) &&
                saleDocs.TryGetValue(x.DocumentId, out var doc) &&
                IsPosted(doc.Status))
            .ToList();

        var salesTrend = new List<DashboardSalesTrendPointViewModel>();
        var topProducts = new List<DashboardTopProductViewModel>();
        decimal netSales30 = 0m;
        decimal cogs30 = 0m;
        decimal grossMargin30 = 0m;
        decimal grossMarginPercent30 = 0m;

        if (isOwnerOrManager || isSalesStaff)
        {
            var postedSalesQuery =
                from sale in _db.Sales.AsNoTracking()
                join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
                join posting in _db.Postings.AsNoTracking()
                    on new { sale.DocumentId, VersionNo = document.CurrentVersionNo }
                    equals new { posting.DocumentId, posting.VersionNo }
                where document.Status == "Posted" &&
                      allowedWarehouseIds.Contains(sale.WarehouseId) &&
                      posting.BusinessDate >= trendStartDate &&
                      posting.BusinessDate < trendEndExclusive
                select new
                {
                    sale.DocumentId,
                    document.CreatedByUserId,
                    BusinessDate = posting.BusinessDate.Date,
                    sale.TotalAmount
                };

            if (isSalesStaff)
                postedSalesQuery = postedSalesQuery.Where(x => x.CreatedByUserId == currentUserId);

            var postedSales30 = await postedSalesQuery.ToListAsync();
            var postedSaleIds30 = postedSales30.Select(x => x.DocumentId).ToArray();

            var dailyLookup = postedSales30
                .GroupBy(x => x.BusinessDate)
                .ToDictionary(
                    g => g.Key,
                    g => (Total: g.Sum(x => x.TotalAmount), Count: g.Count()));

            for (var d = trendStartDate; d <= today; d = d.AddDays(1))
            {
                dailyLookup.TryGetValue(d, out var bucket);
                salesTrend.Add(new DashboardSalesTrendPointViewModel
                {
                    Date = d,
                    NetSales = bucket.Total,
                    InvoiceCount = bucket.Count
                });
            }

            if (isOwnerOrManager && postedSaleIds30.Length > 0)
            {
                var lineTotals = await _db.SaleLines.AsNoTracking()
                    .Where(x => postedSaleIds30.Contains(x.DocumentId))
                    .GroupBy(x => new { x.ProductId, x.ProductNameSnapshot, x.UnitSnapshot })
                    .Select(g => new
                    {
                        g.Key.ProductId,
                        g.Key.ProductNameSnapshot,
                        g.Key.UnitSnapshot,
                        Quantity = g.Sum(x => x.Quantity),
                        NetAmount = g.Sum(x => x.NetAmount),
                        CogsValue = g.Sum(x => x.CogsValue)
                    })
                    .ToListAsync();

                var returnTotals30 = await (
                    from line in _db.SalesReturnLines.AsNoTracking()
                    join header in _db.SalesReturns.AsNoTracking()
                        on line.DocumentId equals header.DocumentId
                    join document in _db.Documents.AsNoTracking()
                        on header.DocumentId equals document.DocumentId
                    join posting in _db.Postings.AsNoTracking()
                        on new { document.DocumentId, VersionNo = document.CurrentVersionNo }
                        equals new { posting.DocumentId, posting.VersionNo }
                    where postedSaleIds30.Contains(header.OriginalSaleId) &&
                          document.DocumentKind == "SalesReturn" &&
                          document.Status == "Posted" &&
                          posting.BusinessDate < trendEndExclusive
                    group line by header.OriginalSaleId into grouped
                    select new
                    {
                        SaleId = grouped.Key,
                        CreditAmount = grouped.Sum(x => x.CreditAmount),
                        RecoveredInventoryValue = grouped.Sum(x => x.RestockValue)
                    }).ToListAsync();

                var grossSales30 = postedSales30.Sum(x => x.TotalAmount);
                var grossCogs30 = lineTotals.Sum(x => x.CogsValue);
                var totalReturnCredit = returnTotals30.Sum(x => x.CreditAmount);
                var totalRecoveredValue = returnTotals30.Sum(x => x.RecoveredInventoryValue);

                netSales30 = Math.Max(0m, grossSales30 - totalReturnCredit);
                cogs30 = Math.Max(0m, grossCogs30 - totalRecoveredValue);
                grossMargin30 = netSales30 - cogs30;
                grossMarginPercent30 = netSales30 > 0m
                    ? decimal.Round(grossMargin30 / netSales30 * 100m, 2)
                    : 0m;

                var skuLookup = products.ToDictionary(x => x.ProductId, x => x.Sku);
                topProducts = lineTotals
                    .GroupBy(x => x.ProductId)
                    .Select(g =>
                    {
                        var first = g.First();
                        var rev = g.Sum(x => x.NetAmount);
                        var cogs = g.Sum(x => x.CogsValue);
                        return new DashboardTopProductViewModel
                        {
                            ProductId = g.Key,
                            Name = first.ProductNameSnapshot,
                            Sku = skuLookup.GetValueOrDefault(g.Key, $"#{g.Key}"),
                            Unit = first.UnitSnapshot,
                            QuantitySold = g.Sum(x => x.Quantity),
                            NetRevenue = rev,
                            GrossMargin = rev - cogs
                        };
                    })
                    .OrderByDescending(x => x.NetRevenue)
                    .ThenByDescending(x => x.QuantitySold)
                    .Take(5)
                    .ToList();
            }
        }

        var purchaseOrders = isOwnerOrManager
            ? (await _purchases.GetPurchaseOrdersAsync())
                .Where(x => allowedWarehouseIds.Contains(x.WarehouseId))
                .ToList()
            : new List<PurchaseOrder>();

        var poDocs = docs
            .Where(x => x.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.DocumentId);

        var openPurchaseOrders = purchaseOrders
            .Where(x =>
                poDocs.TryGetValue(x.DocumentId, out var doc) &&
                (doc.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase) ||
                 doc.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase) ||
                 doc.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var activity = new List<DashboardActivityViewModel>();

        // Sales Staff see only their own sales. Storekeepers do not receive sales
        // or purchase-order activity in the dashboard.
        if (!User.IsInRole("Storekeeper"))
        {
            var saleIds = sales.Select(x => x.DocumentId).ToHashSet();
            var poIds = purchaseOrders.Select(x => x.DocumentId).ToHashSet();

            activity.AddRange(docs
                .Where(x => saleIds.Contains(x.DocumentId) || poIds.Contains(x.DocumentId))
                .Where(x => !User.IsInRole("Sales Staff") || saleIds.Contains(x.DocumentId))
                .OrderByDescending(x => x.CreatedUtc)
                .Take(8)
                .Select(doc => new DashboardActivityViewModel
                {
                    Reference = string.IsNullOrWhiteSpace(doc.DocumentNo)
                        ? $"{doc.DocumentKind}-{doc.DocumentId}"
                        : doc.DocumentNo,
                    Type = doc.DocumentKind,
                    Status = doc.Status,
                    CreatedLocal = ToLocal(doc.CreatedUtc, zone)
                }));
        }

        // Receiving and stock-control activity is visible only to roles allowed
        // to operate on the corresponding warehouses. Sales Staff do not see it.
        if (!User.IsInRole("Sales Staff"))
        {
            var receiptActivity = await (
                from receipt in _db.GoodsReceipts.AsNoTracking()
                join purchaseOrder in _db.PurchaseOrders.AsNoTracking()
                    on receipt.PurchaseOrderId equals purchaseOrder.DocumentId
                join document in _db.Documents.AsNoTracking()
                    on receipt.DocumentId equals document.DocumentId
                where allowedWarehouseIds.Contains(purchaseOrder.WarehouseId)
                orderby document.CreatedUtc descending
                select new
                {
                    receipt.DocumentId,
                    document.DocumentNo,
                    document.Status,
                    document.CreatedUtc
                })
                .Take(8)
                .ToListAsync();

            activity.AddRange(receiptActivity.Select(row => new DashboardActivityViewModel
            {
                Reference = string.IsNullOrWhiteSpace(row.DocumentNo) ? $"GRN-{row.DocumentId}" : row.DocumentNo,
                Type = "Goods receipt",
                Status = row.Status,
                CreatedLocal = ToLocal(row.CreatedUtc, zone)
            }));

            var stockChangeActivity = await (
                from change in _db.StockChanges.AsNoTracking()
                join document in _db.Documents.AsNoTracking()
                    on change.DocumentId equals document.DocumentId
                where change.WarehouseId.HasValue &&
                      allowedWarehouseIds.Contains(change.WarehouseId.Value) &&
                      document.DocumentKind == "StockChange"
                orderby document.CreatedUtc descending
                select new
                {
                    change.DocumentId,
                    change.ChangeKind,
                    document.DocumentNo,
                    document.Status,
                    document.CreatedUtc
                })
                .Take(8)
                .ToListAsync();

            activity.AddRange(stockChangeActivity.Select(row => new DashboardActivityViewModel
            {
                Reference = string.IsNullOrWhiteSpace(row.DocumentNo)
                    ? $"STK-{row.DocumentId}"
                    : row.DocumentNo,
                Type = string.Equals(row.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase)
                    ? "Physical count"
                    : string.Equals(row.ChangeKind, "Transfer", StringComparison.OrdinalIgnoreCase)
                        ? "Stock transfer"
                        : "Stock adjustment",
                Status = row.Status,
                CreatedLocal = ToLocal(row.CreatedUtc, zone)
            }));
        }

        activity = activity
            .OrderByDescending(x => x.CreatedLocal)
            .Take(8)
            .ToList();

        return View(new DashboardViewModel
        {
            BusinessName = string.IsNullOrWhiteSpace(settings?.BusinessName) ? "SmartStock" : settings.BusinessName,
            CurrencyCode = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode,
            BusinessDate = today,
            ActiveProducts = products.Count,
            UnitsOnHand = balances.Values.Sum(x => x.Qty),
            InventoryValue = balances.Values.Sum(x => x.Value),
            LowStockProducts = stockRows.Count(x => !x.IsOutOfStock && x.Quantity <= x.ReorderPoint),
            OutOfStockProducts = stockRows.Count(x => x.IsOutOfStock),
            TodaySales = todaySales.Sum(x => x.TotalAmount),
            TodayInvoices = todaySales.Count,
            OpenPurchaseOrders = openPurchaseOrders.Count,
            DraftPurchaseOrders = openPurchaseOrders.Count(x =>
                poDocs[x.DocumentId].Status.Equals("Draft", StringComparison.OrdinalIgnoreCase)),
            NetSalesLast30Days = netSales30,
            CostOfGoodsSoldLast30Days = cogs30,
            GrossMarginLast30Days = grossMargin30,
            GrossMarginPercentLast30Days = grossMarginPercent30,
            SalesTrend30Days = salesTrend,
            TopProductsLast30Days = topProducts,
            StockAlerts = stockRows
                .Where(x => x.IsOutOfStock || x.Quantity <= x.ReorderPoint)
                .OrderBy(x => x.Quantity)
                .Take(8)
                .ToList(),
            RecentActivity = activity
        });
    }

    private static bool IsPosted(string? status) =>
        !string.IsNullOrWhiteSpace(status) &&
        !status.Equals("Draft", StringComparison.OrdinalIgnoreCase) &&
        !status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) &&
        !status.Equals("Void", StringComparison.OrdinalIgnoreCase);

    private static TimeZoneInfo ResolveTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return BangladeshTime.Zone;

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static DateTime ToLocal(DateTime utcDate, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcDate, DateTimeKind.Utc), zone);
}
