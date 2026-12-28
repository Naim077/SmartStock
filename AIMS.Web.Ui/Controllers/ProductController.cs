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
    public async Task<IActionResult> Index(
        string? search,
        long? categoryId,
        string? status,
        int page = 1,
        int pageSize = 12)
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

        var canViewFinancials = User.IsInRole("Owner") || User.IsInRole("Manager");
        var canViewSellingPrice = !User.IsInRole("Storekeeper");
        foreach (var row in rows)
        {
            if (!canViewFinancials)
            {
                row.Product.DefaultPurchaseUnitCost = 0m;
                row.InventoryValue = 0m;
            }

            if (!canViewSellingPrice)
                row.Product.SellingUnitPrice = 0m;
        }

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

        var orderedRows = rows.OrderBy(x => x.Product.Name).ToList();
        var allowedPageSizes = new[] { 8, 12, 16, 24 };
        var effectivePageSize = allowedPageSizes.Contains(pageSize) ? pageSize : 12;
        var totalFiltered = orderedRows.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalFiltered / (double)effectivePageSize));
        var currentPage = Math.Clamp(page, 1, totalPages);
        var pagedRows = orderedRows
            .Skip((currentPage - 1) * effectivePageSize)
            .Take(effectivePageSize)
            .ToList();

        return View(new ProductIndexViewModel
        {
            Rows = pagedRows,
            Categories = categories.OrderBy(x => x.Name).ToList(),
            Search = search ?? string.Empty,
            CategoryId = categoryId,
            Status = filter,
            Page = currentPage,
            PageSize = effectivePageSize,
            TotalFilteredProducts = totalFiltered,
            TotalPages = totalPages,
            TotalProducts = products.Count,
            ActiveProducts = products.Count(x => x.IsActive),
            LowStockProducts = products.Count(x =>
                x.IsActive &&
                balances.TryGetValue(x.ProductId, out var balance) &&
                balance.Qty > 0 &&
                balance.Qty <= x.ManualReorderPoint),
            InventoryValue = canViewFinancials ? balances.Values.Sum(x => x.Value) : 0m,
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
    [HttpGet]
    public async Task<IActionResult> GenerateCodes(string? name, long? categoryId)
    {
        var allProducts = await _products.GetProductsAsync();
        string? categoryName = null;
        if (categoryId.HasValue)
        {
            categoryName = (await _categories.GetCategoryByIdAsync(categoryId.Value))?.Name;
        }

        var sku = GenerateUniqueSku(allProducts, categoryName, name);
        var barcode = GenerateUniqueEan13(allProducts);

        return Json(new { sku, barcode });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProductFormViewModel model)
    {
        ModelState.Remove(nameof(model.ProductId));
        ModelState.Remove(nameof(model.Sku));

        var allProducts = await _products.GetProductsAsync();
        if (string.IsNullOrWhiteSpace(model.Sku))
        {
            var categoryName = (await _categories.GetCategoryByIdAsync(model.CategoryId))?.Name;
            model.Sku = GenerateUniqueSku(allProducts, categoryName, model.Name);
        }

        if (string.IsNullOrWhiteSpace(model.Barcode))
        {
            model.Barcode = GenerateUniqueEan13(allProducts);
        }

        await ValidateProductAsync(model, editId: null);

        if (!ModelState.IsValid)
        {
            await LoadOptionsAsync();
            return View(model);
        }

        var now = DateTime.UtcNow;
        var finalSku = model.Sku.Trim();
        var finalBarcode = Clean(model.Barcode);
        await _products.AddProductAsync(new Product
        {
            Name = model.Name.Trim(),
            Sku = finalSku,
            NormalizedSku = Normalize(finalSku),
            Barcode = finalBarcode,
            NormalizedBarcode = NormalizeOptional(finalBarcode),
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
            ImageAssetReference = Clean(model.ImageAssetReference),
            ExpiryTracked = model.ExpiryTracked,
            IsActive = true,
            ActivatedUtc = now
        });

        TempData["SuccessMessage"] = $"Product created (SKU: {finalSku}, Barcode: {finalBarcode}). Stock remains zero until a receipt or approved adjustment is posted.";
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
            ImageAssetReference = product.ImageAssetReference,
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
        product.ImageAssetReference = Clean(model.ImageAssetReference);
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

        var imageUrl = Clean(model.ImageAssetReference);
        if (imageUrl != null)
        {
            if (imageUrl.StartsWith("//", StringComparison.Ordinal))
            {
                ModelState.AddModelError(
                    nameof(model.ImageAssetReference),
                    "Enter a valid http(s) URL or a relative path starting with '/'.");
            }
            else if (!imageUrl.StartsWith("/", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var parsedUri) ||
                    (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
                {
                    ModelState.AddModelError(
                        nameof(model.ImageAssetReference),
                        "Image URL must use http, https, or a relative path starting with '/'.");
                }
            }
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

    private static string GenerateUniqueSku(List<Product> existingProducts, string? categoryName, string? productName)
    {
        var existingSkus = existingProducts
            .Select(p => Normalize(p.Sku))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var catPrefix = ToAlphaCode(categoryName, 3, "PRD");
        var namePrefix = ToAlphaCode(productName, 3, "ITM");

        // Try readable sequential SKUs first (e.g., MED-PAR-0001).
        for (var seq = existingProducts.Count + 1; seq < existingProducts.Count + 1000; seq++)
        {
            var candidate = $"{catPrefix}-{namePrefix}-{seq:D4}";
            if (candidate.Length <= 40 && !existingSkus.Contains(candidate))
                return candidate;
        }

        // Fallback with random digits if sequential range is saturated.
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var rand = Random.Shared.Next(100000, 999999);
            var candidate = $"{catPrefix}-{rand}";
            if (!existingSkus.Contains(candidate))
                return candidate;
        }

        return $"PRD-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
    }

    private static string GenerateUniqueEan13(List<Product> existingProducts)
    {
        var existingBarcodes = existingProducts
            .Select(p => NormalizeOptional(p.Barcode))
            .Where(b => b != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Uses GS1 internal circulation prefix "200" + 9 digits + EAN-13 check digit.
        for (var attempt = 0; attempt < 500; attempt++)
        {
            var body = $"200{Random.Shared.Next(0, 1_000_000_000):D9}";
            var sum = 0;
            for (var i = 0; i < 12; i++)
            {
                var digit = body[i] - '0';
                sum += i % 2 == 0 ? digit : digit * 3;
            }
            var checkDigit = (10 - (sum % 10)) % 10;
            var candidate = $"{body}{checkDigit}";
            if (!existingBarcodes.Contains(candidate))
                return candidate;
        }

        var fallbackBody = $"200{DateTime.UtcNow.Ticks % 1_000_000_000:D9}";
        var fallbackSum = 0;
        for (var i = 0; i < 12; i++)
        {
            var digit = fallbackBody[i] - '0';
            fallbackSum += i % 2 == 0 ? digit : digit * 3;
        }
        return $"{fallbackBody}{(10 - (fallbackSum % 10)) % 10}";
    }

    private static string ToAlphaCode(string? input, int maxLen, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input))
            return fallback;

        var letters = new string(input.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (letters.Length == 0)
            return fallback;

        return letters.Length >= maxLen ? letters[..maxLen] : letters;
    }

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Normalize(value);

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
