using System.Security.Claims;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public class ProductController : Controller
{
    private readonly IProductFacade _products;
    private readonly ICategoryFacade _categories;
    private readonly ISupplierFacade _suppliers;
    private readonly IProductStockBalanceFacade _stock;
    private readonly IWarehouseFacade _warehouses;
    private readonly IBusinessSettingsFacade _settings;

    public ProductController(
        IProductFacade products,
        ICategoryFacade categories,
        ISupplierFacade suppliers,
        IProductStockBalanceFacade stock,
        IWarehouseFacade warehouses,
        IBusinessSettingsFacade settings)
    {
        _products = products;
        _categories = categories;
        _suppliers = suppliers;
        _stock = stock;
        _warehouses = warehouses;
        _settings = settings;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, long? categoryId, string? status)
    {
        var products = await _products.GetProductsAsync();
        var categories = await _categories.GetCategoriesAsync();
        var categoryNames = categories.ToDictionary(x => x.CategoryId, x => x.Name);
        var allowed = await AllowedWarehousesAsync();

        var balances = (await _stock.GetProductStockBalancesAsync())
            .Where(x => allowed.Contains(x.WarehouseId))
            .GroupBy(x => x.ProductId)
            .ToDictionary(
                x => x.Key,
                x => new
                {
                    Qty = x.Sum(y => y.Quantity),
                    Value = x.Sum(y => y.InventoryValue)
                });

        var rows = products
            .Select(product =>
            {
                balances.TryGetValue(product.ProductId, out var balance);
                var quantity = balance?.Qty ?? 0m;

                return new ProductRowViewModel
                {
                    Product = product,
                    CategoryName = categoryNames.GetValueOrDefault(product.CategoryId, "Unassigned"),
                    OnHandQuantity = quantity,
                    InventoryValue = balance?.Value ?? 0m,
                    StockStatus = quantity <= 0
                        ? "Out of stock"
                        : quantity <= product.ManualReorderPoint
                            ? "Low stock"
                            : "In stock"
                };
            })
            .ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rows = rows
                .Where(x =>
                    x.Product.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    x.Product.Sku.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.Product.Barcode ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (categoryId.HasValue)
            rows = rows.Where(x => x.Product.CategoryId == categoryId).ToList();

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
            Categories = categories.OrderBy(x => x.Name).ToList(),
            Search = search ?? string.Empty,
            CategoryId = categoryId,
            Status = filter,
            TotalProducts = products.Count,
            ActiveProducts = products.Count(x => x.IsActive),
            LowStockProducts = products.Count(x =>
                x.IsActive &&
                balances.TryGetValue(x.ProductId, out var balance) &&
                balance.Qty > 0 &&
                balance.Qty <= x.ManualReorderPoint),
            InventoryValue = balances.Values.Sum(x => x.Value),
            CurrencyCode = string.IsNullOrWhiteSpace(setting?.CurrencyCode) ? "BDT" : setting.CurrencyCode
        });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadOptionsAsync();
        return View(new ProductFormViewModel());
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProductFormViewModel model)
    {
        ModelState.Remove(nameof(model.ProductId));
        await ValidateProductAsync(model, editId: null);

        if (!ModelState.IsValid)
        {
            await LoadOptionsAsync();
            return View(model);
        }

        var now = DateTime.UtcNow;
        await _products.AddProductAsync(new Product
        {
            Name = model.Name.Trim(),
            Sku = model.Sku.Trim(),
            NormalizedSku = Normalize(model.Sku),
            Barcode = Clean(model.Barcode),
            NormalizedBarcode = NormalizeOptional(model.Barcode),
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

        TempData["SuccessMessage"] = "Product created. Stock remains zero until a receipt or approved adjustment is posted.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var product = await _products.GetProductByIdAsync(id);
        if (product == null)
            return NotFound();

        await LoadOptionsAsync();
        return View(new ProductFormViewModel
        {
            ProductId = product.ProductId,
            Name = product.Name,
            Sku = product.Sku,
            Barcode = product.Barcode,
            CategoryId = product.CategoryId,
            PreferredSupplierId = product.PreferredSupplierId,
            BaseUnit = product.BaseUnit,
            QuantityScale = product.QuantityScale,
            QuantityIncrement = product.QuantityIncrement,
            SellingUnitPrice = product.SellingUnitPrice,
            DefaultPurchaseUnitCost = product.DefaultPurchaseUnitCost,
            ManualReorderPoint = product.ManualReorderPoint,
            PackQuantity = product.PackQuantity,
            MinimumOrderQuantity = product.MinimumOrderQuantity,
            ExpiryTracked = product.ExpiryTracked
        });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, ProductFormViewModel model)
    {
        if (id != model.ProductId)
            return BadRequest();

        var product = await _products.GetProductByIdAsync(id);
        if (product == null)
            return NotFound();

        ModelState.Remove(nameof(model.ProductId));
        await ValidateProductAsync(model, editId: id);

        if (!ModelState.IsValid)
        {
            await LoadOptionsAsync();
            return View(model);
        }

        product.Name = model.Name.Trim();
        product.Sku = model.Sku.Trim();
        product.NormalizedSku = Normalize(model.Sku);
        product.Barcode = Clean(model.Barcode);
        product.NormalizedBarcode = NormalizeOptional(model.Barcode);
        product.CategoryId = model.CategoryId;
        product.PreferredSupplierId = model.PreferredSupplierId;
        product.BaseUnit = model.BaseUnit.Trim();
        product.QuantityScale = model.QuantityScale;
        product.QuantityIncrement = model.QuantityScale == 0 ? null : model.QuantityIncrement;
        product.SellingUnitPrice = model.SellingUnitPrice;
        product.DefaultPurchaseUnitCost = model.DefaultPurchaseUnitCost;
        product.ManualReorderPoint = model.ManualReorderPoint;
        product.PackQuantity = model.PackQuantity;
        product.MinimumOrderQuantity = model.MinimumOrderQuantity;
        product.ExpiryTracked = model.ExpiryTracked;

        if (!await _products.UpdateProductAsync(product))
            return NotFound();

        TempData["SuccessMessage"] = "Product details updated. Stock quantities were not changed.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(long id)
    {
        var product = await _products.GetProductByIdAsync(id);
        if (product == null)
            return NotFound();

        product.IsActive = !product.IsActive;
        if (product.IsActive)
        {
            product.ActivatedUtc = DateTime.UtcNow;
            product.ArchivedUtc = null;
        }
        else
        {
            product.ArchivedUtc = DateTime.UtcNow;
        }

        if (!await _products.UpdateProductAsync(product))
            return NotFound();

        TempData["SuccessMessage"] = product.IsActive
            ? "Product reactivated."
            : "Product archived; historical records remain intact.";

        return RedirectToAction(nameof(Index));
    }

    private async Task ValidateProductAsync(ProductFormViewModel model, long? editId)
    {
        if (string.IsNullOrWhiteSpace(model.Name))
            ModelState.AddModelError(nameof(model.Name), "Product name is required.");

        if (string.IsNullOrWhiteSpace(model.Sku))
            ModelState.AddModelError(nameof(model.Sku), "SKU is required.");

        if (string.IsNullOrWhiteSpace(model.BaseUnit))
            ModelState.AddModelError(nameof(model.BaseUnit), "Base unit is required.");

        if (await _categories.GetCategoryByIdAsync(model.CategoryId) == null)
            ModelState.AddModelError(nameof(model.CategoryId), "Select an existing category.");

        if (model.PreferredSupplierId.HasValue &&
            !(await _suppliers.GetSuppliersAsync()).Any(x => x.SupplierId == model.PreferredSupplierId && x.IsActive))
        {
            ModelState.AddModelError(nameof(model.PreferredSupplierId), "Select an active supplier or None.");
        }

        var allProducts = await _products.GetProductsAsync();
        var sku = Normalize(model.Sku);

        if (sku.Length > 0 && allProducts.Any(x => x.ProductId != editId && Normalize(x.Sku) == sku))
            ModelState.AddModelError(nameof(model.Sku), "This SKU is already in use.");

        var barcode = NormalizeOptional(model.Barcode);
        if (barcode != null && allProducts.Any(x => x.ProductId != editId && NormalizeOptional(x.Barcode) == barcode))
            ModelState.AddModelError(nameof(model.Barcode), "This barcode is already in use.");

        if (model.QuantityScale > 0 && (!model.QuantityIncrement.HasValue || model.QuantityIncrement <= 0))
        {
            ModelState.AddModelError(
                nameof(model.QuantityIncrement),
                "Enter a positive increment for fractional quantities.");
        }
    }

    private async Task LoadOptionsAsync()
    {
        ViewBag.Categories = (await _categories.GetCategoriesAsync())
            .OrderBy(x => x.Name)
            .ToList();
        ViewBag.Suppliers = (await _suppliers.GetSuppliersAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
    }

    private async Task<HashSet<long>> AllowedWarehousesAsync()
    {
        var all = await _warehouses.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return all.Select(x => x.WarehouseId).ToHashSet();

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new HashSet<long>();

        return (await _warehouses.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Normalize(value);

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
