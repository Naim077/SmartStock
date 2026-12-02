using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public class ProductController : Controller
{
    private readonly IProductFacade _products; private readonly ICategoryFacade _categories; private readonly ISupplierFacade _suppliers;
    private readonly IProductStockBalanceFacade _stock; private readonly IWarehouseFacade _warehouses; private readonly IBusinessSettingsFacade _settings;
    public ProductController(IProductFacade products, ICategoryFacade categories, ISupplierFacade suppliers, IProductStockBalanceFacade stock, IWarehouseFacade warehouses, IBusinessSettingsFacade settings)
    {
        _products = products; _categories = categories; _suppliers = suppliers; _stock = stock; _warehouses = warehouses; _settings = settings;
    }
    [HttpGet]
    public async Task<IActionResult> Index(string? search, long? categoryId, string? status)
    {
        var products = await _products.GetProductsAsync(); var cats = await _categories.GetCategoriesAsync();
        var names = cats.ToDictionary(x => x.CategoryId, x => x.Name); var allowed = await AllowedWarehouses();
        var balances = (await _stock.GetProductStockBalancesAsync()).Where(x => allowed.Contains(x.WarehouseId)).GroupBy(x => x.ProductId)
         .ToDictionary(x => x.Key, x => new { Qty = x.Sum(y => y.Quantity), Value = x.Sum(y => y.InventoryValue) });
        var rows = products.Select(p =>
        {
            balances.TryGetValue(p.ProductId, out var b); var q = b?.Qty ?? 0m;
            return new ProductRowViewModel
            {
                Product = p,
                CategoryName = names.GetValueOrDefault(p.CategoryId, "Unassigned"),
                OnHandQuantity = q,
                InventoryValue = b?.Value ?? 0m,
                StockStatus = q <= 0 ? "Out of stock" : q <= p.ManualReorderPoint ? "Low stock" : "In stock"
            };
        }).ToList();
        if (!string.IsNullOrWhiteSpace(search)) { var t = search.Trim(); rows = rows.Where(x => x.Product.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || x.Product.Sku.Contains(t, StringComparison.OrdinalIgnoreCase) || (x.Product.Barcode ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)).ToList(); }
        if (categoryId.HasValue) rows = rows.Where(x => x.Product.CategoryId == categoryId).ToList();
        var filter = string.IsNullOrWhiteSpace(status) ? "All" : status.Trim();
        rows = filter.ToLowerInvariant() switch
        {
            "active" => rows.Where(x => x.Product.IsActive).ToList(),
            "archived" => rows.Where(x => !x.Product.IsActive).ToList(),
            "low" or "lowstock" => rows.Where(x => x.Product.IsActive && x.StockStatus == "Low stock").ToList(),
            "out" or "outofstock" => rows.Where(x => x.Product.IsActive && x.StockStatus == "Out of stock").ToList(),
            "instock" => rows.Where(x => x.Product.IsActive && x.StockStatus == "In stock").ToList(),
            _ => rows
        };
        var setting = (await _settings.GetBusinessSettingsesAsync()).FirstOrDefault();
        return View(new ProductIndexViewModel
        {
            Rows = rows.OrderBy(x => x.Product.Name).ToList(),
            Categories = cats.OrderBy(x => x.Name).ToList(),
            Search = search ?? "",
            CategoryId = categoryId,
            Status = filter,
            TotalProducts = products.Count,
            ActiveProducts = products.Count(x => x.IsActive),
            LowStockProducts = products.Count(x => x.IsActive && balances.TryGetValue(x.ProductId, out var b) && b.Qty > 0 && b.Qty <= x.ManualReorderPoint),
            InventoryValue = balances.Values.Sum(x => x.Value),
            CurrencyCode = string.IsNullOrWhiteSpace(setting?.CurrencyCode) ? "BDT" : setting.CurrencyCode
        });
    }
    [Authorize(Roles = "Owner,Manager"), HttpGet] public async Task<IActionResult> Create() { await LoadOptions(); return View(new ProductFormViewModel()); }
    [Authorize(Roles = "Owner,Manager"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProductFormViewModel model)
    {
        ModelState.Remove(nameof(model.ProductId)); await ValidateProduct(model, null);
        if (!ModelState.IsValid) { await LoadOptions(); return View(model); }
        var now = DateTime.UtcNow; await _products.AddProductAsync(new Product
        {
            Name = model.Name.Trim(),
            Sku = model.Sku.Trim(),
            NormalizedSku = Norm(model.Sku),
            Barcode = Clean(model.Barcode),
            NormalizedBarcode = NormOptional(model.Barcode),
            CategoryId = model.CategoryId,
            PreferredSupplierId = model.PreferredSupplierId,
            BaseUnit = model.BaseUnit.Trim(),
            QuantityScale = model.QuantityScale,
            QuantityIncrement = model.QuantityScale == 0 ? null : model.QuantityIncrement,
            SellingUnitPrice = model.SellingUnitPrice,
            DefaultPurchaseUnitCost = model.DefaultPurchaseUnitCost,
            ReorderMode = "Manual",
            ManualReorderPoint = model.ManualReorderPoint,
            PackQuantity = model.PackQuantity,
            MinimumOrderQuantity = model.MinimumOrderQuantity,
            ExpiryTracked = model.ExpiryTracked,
            IsActive = true,
            ActivatedUtc = now
        });
        TempData["SuccessMessage"] = "Product created. Stock remains zero until a receipt or approved adjustment is posted."; return RedirectToAction(nameof(Index));
    }
    [Authorize(Roles = "Owner,Manager"), HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var p = await _products.GetProductByIdAsync(id); if (p == null) return NotFound(); await LoadOptions();
        return View(new ProductFormViewModel
        {
            ProductId = p.ProductId,
            Name = p.Name,
            Sku = p.Sku,
            Barcode = p.Barcode,
            CategoryId = p.CategoryId,
            PreferredSupplierId = p.PreferredSupplierId,
            BaseUnit = p.BaseUnit,
            QuantityScale = p.QuantityScale,
            QuantityIncrement = p.QuantityIncrement,
            SellingUnitPrice = p.SellingUnitPrice,
            DefaultPurchaseUnitCost = p.DefaultPurchaseUnitCost,
            ManualReorderPoint = p.ManualReorderPoint,
            PackQuantity = p.PackQuantity,
            MinimumOrderQuantity = p.MinimumOrderQuantity,
            ExpiryTracked = p.ExpiryTracked
        });
    }
    [Authorize(Roles = "Owner,Manager"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, ProductFormViewModel model)
    {
        if (id != model.ProductId) return BadRequest(); var p = await _products.GetProductByIdAsync(id); if (p == null) return NotFound();
        ModelState.Remove(nameof(model.ProductId)); await ValidateProduct(model, id); if (!ModelState.IsValid) { await LoadOptions(); return View(model); }
        p.Name = model.Name.Trim(); p.Sku = model.Sku.Trim(); p.NormalizedSku = Norm(model.Sku); p.Barcode = Clean(model.Barcode); p.NormalizedBarcode = NormOptional(model.Barcode);
        p.CategoryId = model.CategoryId; p.PreferredSupplierId = model.PreferredSupplierId; p.BaseUnit = model.BaseUnit.Trim(); p.QuantityScale = model.QuantityScale;
        p.QuantityIncrement = model.QuantityScale == 0 ? null : model.QuantityIncrement; p.SellingUnitPrice = model.SellingUnitPrice; p.DefaultPurchaseUnitCost = model.DefaultPurchaseUnitCost;
        p.ManualReorderPoint = model.ManualReorderPoint; p.PackQuantity = model.PackQuantity; p.MinimumOrderQuantity = model.MinimumOrderQuantity; p.ExpiryTracked = model.ExpiryTracked;
        if (!await _products.UpdateProductAsync(p)) return NotFound(); TempData["SuccessMessage"] = "Product details updated. Stock quantities were not changed.";
        return RedirectToAction(nameof(Index));
    }
    [Authorize(Roles = "Owner,Manager"), HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(long id)
    {
        var p = await _products.GetProductByIdAsync(id); if (p == null) return NotFound(); p.IsActive = !p.IsActive;
        if (p.IsActive) { p.ActivatedUtc = DateTime.UtcNow; p.ArchivedUtc = null; } else p.ArchivedUtc = DateTime.UtcNow;
        await _products.UpdateProductAsync(p); TempData["SuccessMessage"] = p.IsActive ? "Product reactivated." : "Product archived; historical records remain intact.";
        return RedirectToAction(nameof(Index));
    }
    private async Task ValidateProduct(ProductFormViewModel m, long? editId)
    {
        if (await _categories.GetCategoryByIdAsync(m.CategoryId) == null) ModelState.AddModelError(nameof(m.CategoryId), "Select an existing category.");
        if (m.PreferredSupplierId.HasValue && !(await _suppliers.GetSuppliersAsync()).Any(x => x.SupplierId == m.PreferredSupplierId && x.IsActive))
            ModelState.AddModelError(nameof(m.PreferredSupplierId), "Select an active supplier or None.");
        var all = await _products.GetProductsAsync(); var sku = Norm(m.Sku);
        if (sku.Length > 0 && all.Any(x => x.ProductId != editId && Norm(x.Sku) == sku)) ModelState.AddModelError(nameof(m.Sku), "This SKU is already in use.");
        var barcode = NormOptional(m.Barcode); if (barcode != null && all.Any(x => x.ProductId != editId && NormOptional(x.Barcode) == barcode)) ModelState.AddModelError(nameof(m.Barcode), "This barcode is already in use.");
        if (m.QuantityScale > 0 && (!m.QuantityIncrement.HasValue || m.QuantityIncrement <= 0)) ModelState.AddModelError(nameof(m.QuantityIncrement), "Enter a positive increment for fractional quantities.");
    }
    private async Task LoadOptions() { ViewBag.Categories = (await _categories.GetCategoriesAsync()).OrderBy(x => x.Name).ToList(); ViewBag.Suppliers = (await _suppliers.GetSuppliersAsync()).Where(x => x.IsActive).OrderBy(x => x.Name).ToList(); }
    private async Task<HashSet<long>> AllowedWarehouses()
    {
        var all = await _warehouses.GetWarehousesAsync(); if (User.IsInRole("Owner")) return all.Select(x => x.WarehouseId).ToHashSet();
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid)) return new HashSet<long>();
        return (await _warehouses.GetAssignedWarehouseIdsAsync(uid)).ToHashSet();
    }
    private static string Norm(string? v) => (v ?? "").Trim().ToUpperInvariant();
    private static string? NormOptional(string? v) => string.IsNullOrWhiteSpace(v) ? null : Norm(v);
    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}