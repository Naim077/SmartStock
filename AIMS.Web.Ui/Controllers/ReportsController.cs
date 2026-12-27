using System.Security.Claims;
using System.Text;
using System.Globalization;
using AIMS.DataAccess;
using AIMS.Web.Ui.Models;
using Microsoft.EntityFrameworkCore;
using AIMS.Facade.Interface;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class ReportsController : Controller
{
    private readonly IProductFacade _productFacade;
    private readonly IProductStockBalanceFacade _stockFacade;
    private readonly ISaleFacade _saleFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly IPurchaseOrderFacade _purchaseFacade;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly ApplicationDbContext _db;

    public ReportsController(
        IProductFacade productFacade,
        IProductStockBalanceFacade stockFacade,
        ISaleFacade saleFacade,
        IDocumentFacade documentFacade,
        IPurchaseOrderFacade purchaseFacade,
        IWarehouseFacade warehouseFacade,
        ApplicationDbContext db)
    {
        _productFacade = productFacade;
        _stockFacade = stockFacade;
        _saleFacade = saleFacade;
        _documentFacade = documentFacade;
        _purchaseFacade = purchaseFacade;
        _warehouseFacade = warehouseFacade;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        var accessibleWarehouseIds = warehouses.Select(x => x.WarehouseId).ToHashSet();

        if (!User.IsInRole("Owner"))
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return Forbid();

            var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
            accessibleWarehouseIds.IntersectWith(assignedIds);
        }

        var products = await _productFacade.GetProductsAsync();
        var balances = (await _stockFacade.GetProductStockBalancesAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var sales = (await _saleFacade.GetSalesAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var purchases = (await _purchaseFacade.GetPurchaseOrdersAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var documents = await _documentFacade.GetDocumentsAsync();

        var saleDocuments = documents
            .Where(d =>
                d.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
                d.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DocumentId);

        var postedSales = sales
            .Where(s =>
                saleDocuments.TryGetValue(s.DocumentId, out var doc) &&
                !new[] { "Draft", "Cancelled", "Void" }.Contains(doc.Status, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var quantityByProduct = balances
            .GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        ViewBag.ProductCount = products.Count(p => p.IsActive);
        ViewBag.StockUnits = balances.Sum(x => x.Quantity);
        ViewBag.InventoryValue = balances.Sum(x => x.InventoryValue);
        ViewBag.SalesCount = postedSales.Count;
        ViewBag.SalesRevenue = postedSales.Sum(s => s.TotalAmount);
        ViewBag.PurchaseOrders = purchases.Count;
        ViewBag.GeneratedUtc = DateTime.UtcNow;
        ViewBag.LowStockCount = products.Count(p =>
        {
            var quantity = quantityByProduct.TryGetValue(p.ProductId, out var total) ? total : 0m;
            return p.IsActive && quantity <= p.ManualReorderPoint;
        });

        return View();
    }
}
