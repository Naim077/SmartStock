using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public class DashboardController : Controller
{
    private readonly IProductFacade _products; private readonly IProductStockBalanceFacade _stock; private readonly ISaleFacade _sales;
    private readonly IPurchaseOrderFacade _purchases; private readonly IDocumentFacade _documents; private readonly IPostingFacade _postings; private readonly IWarehouseFacade _warehouses; private readonly IBusinessSettingsFacade _settings;
    public DashboardController(IProductFacade products, IProductStockBalanceFacade stock, ISaleFacade sales, IPurchaseOrderFacade purchases, IDocumentFacade documents, IPostingFacade postings, IWarehouseFacade warehouses, IBusinessSettingsFacade settings)
    {
        _products = products; _stock = stock; _sales = sales; _purchases = purchases; _documents = documents; _postings = postings; _warehouses = warehouses; _settings = settings;
    }
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var settings = (await _settings.GetBusinessSettingsesAsync()).FirstOrDefault(); var zone = Zone(settings?.TimeZoneId);
        var wh = await _warehouses.GetWarehousesAsync(); var ids = wh.Select(x => x.WarehouseId).ToHashSet();
        if (!User.IsInRole("Owner")) { if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)) return Forbid(); ids.IntersectWith(await _warehouses.GetAssignedWarehouseIdsAsync(uid)); }
        var products = (await _products.GetProductsAsync()).Where(x => x.IsActive).ToList();
        var balance = (await _stock.GetProductStockBalancesAsync()).Where(x => ids.Contains(x.WarehouseId)).GroupBy(x => x.ProductId)
         .ToDictionary(x => x.Key, x => new { Qty = x.Sum(b => b.Quantity), Value = x.Sum(b => b.InventoryValue) });
        var stockRows = products.Select(p => { balance.TryGetValue(p.ProductId, out var b); var q = b?.Qty ?? 0; return new DashboardStockRowViewModel { Name = p.Name, Sku = p.Sku, Unit = p.BaseUnit, Quantity = q, ReorderPoint = p.ManualReorderPoint, IsOutOfStock = q <= 0 }; }).ToList();
        var docs = await _documents.GetDocumentsAsync(); var sales = (await _sales.GetSalesAsync()).Where(x => ids.Contains(x.WarehouseId)).ToList();
        var saleDocs = docs.Where(x => x.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) || x.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase)).ToDictionary(x => x.DocumentId);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
        var todayPostedDocumentIds = (await _postings.GetPostingsAsync()).Where(x => ToLocal(x.PostedUtc, zone).Date == today).Select(x => x.DocumentId).ToHashSet();
        var todaySales = sales.Where(x => todayPostedDocumentIds.Contains(x.DocumentId) && saleDocs.TryGetValue(x.DocumentId, out var d) && Posted(d.Status)).ToList();
        var po = (await _purchases.GetPurchaseOrdersAsync()).Where(x => ids.Contains(x.WarehouseId)).ToList();
        var poDocs = docs.Where(x => x.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase)).ToDictionary(x => x.DocumentId);
        var open = po.Where(x => poDocs.TryGetValue(x.DocumentId, out var d) && (d.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase) || d.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase) || d.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase))).ToList();
        var activity = docs.Where(x => sales.Any(s => s.DocumentId == x.DocumentId) || po.Any(p => p.DocumentId == x.DocumentId))
         .OrderByDescending(x => x.CreatedUtc).Take(8).Select(d => new DashboardActivityViewModel { Reference = string.IsNullOrWhiteSpace(d.DocumentNo) ? d.DocumentKind + "-" + d.DocumentId : d.DocumentNo!, Type = d.DocumentKind, Status = d.Status, CreatedLocal = ToLocal(d.CreatedUtc, zone) }).ToList();
        return View(new DashboardViewModel
        {
            BusinessName = string.IsNullOrWhiteSpace(settings?.BusinessName) ? "SmartStock" : settings.BusinessName,
            CurrencyCode = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode,
            BusinessDate = today,
            ActiveProducts = products.Count,
            UnitsOnHand = balance.Values.Sum(x => x.Qty),
            InventoryValue = balance.Values.Sum(x => x.Value),
            LowStockProducts = stockRows.Count(x => !x.IsOutOfStock && x.Quantity <= x.ReorderPoint),
            OutOfStockProducts = stockRows.Count(x => x.IsOutOfStock),
            TodaySales = todaySales.Sum(x => x.TotalAmount),
            TodayInvoices = todaySales.Count,
            OpenPurchaseOrders = open.Count,
            DraftPurchaseOrders = open.Count(x => poDocs[x.DocumentId].Status.Equals("Draft", StringComparison.OrdinalIgnoreCase)),
            StockAlerts = stockRows.Where(x => x.IsOutOfStock || x.Quantity <= x.ReorderPoint).OrderBy(x => x.Quantity).Take(8).ToList(),
            RecentActivity = activity
        });
    }
    private static bool Posted(string s) => !s.Equals("Draft", StringComparison.OrdinalIgnoreCase) && !s.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) && !s.Equals("Void", StringComparison.OrdinalIgnoreCase);
    private static TimeZoneInfo Zone(string? id) { try { return string.IsNullOrWhiteSpace(id) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; } catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; } }
    private static DateTime ToLocal(DateTime d, TimeZoneInfo z) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(d, DateTimeKind.Utc), z);
}