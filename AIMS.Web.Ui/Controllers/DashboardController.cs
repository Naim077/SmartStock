using System.Security.Claims;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public class DashboardController : Controller
{
    private readonly IProductFacade _products;
    private readonly IProductStockBalanceFacade _stock;
    private readonly ISaleFacade _sales;
    private readonly IPurchaseOrderFacade _purchases;
    private readonly IDocumentFacade _documents;
    private readonly IPostingFacade _postings;
    private readonly IWarehouseFacade _warehouses;
    private readonly IBusinessSettingsFacade _settings;

    public DashboardController(
        IProductFacade products,
        IProductStockBalanceFacade stock,
        ISaleFacade sales,
        IPurchaseOrderFacade purchases,
        IDocumentFacade documents,
        IPostingFacade postings,
        IWarehouseFacade warehouses,
        IBusinessSettingsFacade settings)
    {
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

        var purchaseOrders = User.IsInRole("Owner") || User.IsInRole("Manager")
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

        var saleIds = sales.Select(x => x.DocumentId).ToHashSet();
        var poIds = purchaseOrders.Select(x => x.DocumentId).ToHashSet();

        var activity = docs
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
            })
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
            return TimeZoneInfo.Utc;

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
