using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class PurchaseController : Controller
{
    private readonly IPurchaseOrderFacade _purchaseOrderFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly IPurchaseOrderLineFacade _purchaseOrderLineFacade;
    private readonly IDocumentLineFacade _documentLineFacade;
    private readonly ISupplierFacade _supplierFacade;
    private readonly IProductFacade _productFacade;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<PurchaseController> _logger;
    private readonly IWarehouseFacade _warehouseFacade;

    public PurchaseController(
        IPurchaseOrderFacade purchaseOrderFacade,
        IDocumentFacade documentFacade,
        IPurchaseOrderLineFacade purchaseOrderLineFacade,
        IDocumentLineFacade documentLineFacade,
        ISupplierFacade supplierFacade,
        IProductFacade productFacade,
        ApplicationDbContext db,
        ILogger<PurchaseController> logger,
        IWarehouseFacade warehouseFacade)
    {
        _purchaseOrderFacade = purchaseOrderFacade;
        _documentFacade = documentFacade;
        _purchaseOrderLineFacade = purchaseOrderLineFacade;
        _documentLineFacade = documentLineFacade;
        _supplierFacade = supplierFacade;
        _productFacade = productFacade;
        _db = db;
        _logger = logger;
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        var purchaseOrders = await _purchaseOrderFacade.GetPurchaseOrdersAsync();
        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var accessibleWarehouseIds = accessibleWarehouses.Select(x => x.WarehouseId).ToHashSet();

        ViewBag.WarehouseNames = accessibleWarehouses.ToDictionary(x => x.WarehouseId, x => x.Name);
        purchaseOrders = purchaseOrders.Where(x => accessibleWarehouseIds.Contains(x.WarehouseId)).ToList();

        var documents = await _documentFacade.GetDocumentsAsync();
        var lines = await _purchaseOrderLineFacade.GetPurchaseOrderLinesAsync();

        var purchaseDocumentIds = purchaseOrders.Select(x => x.DocumentId).ToHashSet();
        var purchaseDocuments = documents
            .Where(x =>
                purchaseDocumentIds.Contains(x.DocumentId) &&
                string.Equals(x.DocumentKind, "PurchaseOrder", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.DocumentId);

        var purchaseLines = lines
            .Where(x => purchaseDocumentIds.Contains(x.DocumentId))
            .GroupBy(x => x.DocumentId)
            .ToDictionary(x => x.Key, x => x.ToList());

        var rows = purchaseOrders
            .Where(po => purchaseDocuments.ContainsKey(po.DocumentId))
            .OrderByDescending(po => purchaseDocuments[po.DocumentId].CreatedUtc)
            .ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rows = rows.Where(po =>
            {
                var document = purchaseDocuments[po.DocumentId];
                return (document.DocumentNo ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                       (po.SupplierNameSnapshot ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            rows = rows
                .Where(po => string.Equals(purchaseDocuments[po.DocumentId].Status, status, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        ViewBag.Documents = purchaseDocuments;
        ViewBag.PurchaseLines = purchaseLines;
        ViewBag.Search = search ?? string.Empty;
        ViewBag.SelectedStatus = status ?? "All";
        ViewBag.TotalOrders = purchaseOrders.Count;
        ViewBag.DraftOrders = purchaseDocuments.Values.Count(x => x.Status == "Draft");
        ViewBag.ApprovedOrders = purchaseDocuments.Values.Count(x => x.Status == "Approved");
        ViewBag.PartiallyReceivedOrders = purchaseDocuments.Values.Count(x =>
            x.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase) ||
            x.Status.Equals("Partially Received", StringComparison.OrdinalIgnoreCase));
        ViewBag.ReceivedOrders = purchaseDocuments.Values.Count(x => x.Status == "Received");

        const int pageSize = 15;
        var totalRows = rows.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "Purchase",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = status ?? "All"
            }
        };

        return View(rows.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadPurchaseFormData();
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        long supplierId,
        long warehouseId,
        DateTime? expectedDate,
        long[]? productIds,
        decimal[]? quantities,
        decimal[]? unitCosts,
        string? notes)
    {
        await LoadPurchaseFormData();

        if (supplierId <= 0)
            ModelState.AddModelError(nameof(supplierId), "Please select a supplier.");

        if (expectedDate.HasValue && expectedDate.Value.Date < BangladeshTime.Today)
            ModelState.AddModelError(nameof(expectedDate), "Expected delivery date cannot be in the past.");

        if (productIds == null || quantities == null || unitCosts == null ||
            productIds.Length == 0 || productIds.Length != quantities.Length ||
            productIds.Length != unitCosts.Length)
        {
            ModelState.AddModelError(string.Empty, "Add at least one valid product line.");
        }
        else
        {
            for (var i = 0; i < productIds.Length; i++)
            {
                if (productIds[i] <= 0 ||
                    quantities[i] <= 0 || quantities[i] > 999999999m ||
                    unitCosts[i] < 0 || unitCosts[i] > 999999999m)
                {
                    ModelState.AddModelError(string.Empty, $"Please check purchase item row {i + 1}.");
                }
            }

            if (productIds.Where(id => id > 0).GroupBy(id => id).Any(g => g.Count() > 1))
                ModelState.AddModelError(string.Empty, "A product can only appear once in a purchase order.");
        }

        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var selectedWarehouse = accessibleWarehouses.FirstOrDefault(x => x.WarehouseId == warehouseId);
        if (selectedWarehouse == null)
            ModelState.AddModelError(nameof(warehouseId), "Select a warehouse assigned to your account.");

        var supplier = await _supplierFacade.GetSupplierByIdAsync(supplierId);
        if (supplier == null || !supplier.IsActive)
            ModelState.AddModelError(nameof(supplierId), "The selected supplier is not active or does not exist.");

        var products = await _productFacade.GetProductsAsync();
        var selectedProducts = productIds == null
            ? new Dictionary<long, Product>()
            : products
                .Where(p => productIds.Contains(p.ProductId) && p.IsActive)
                .ToDictionary(p => p.ProductId);

        if (productIds != null && productIds.Any(id => id > 0 && !selectedProducts.ContainsKey(id)))
            ModelState.AddModelError(string.Empty, "One or more selected products are unavailable.");

        if (productIds != null && quantities != null && productIds.Length == quantities.Length)
        {
            for (var i = 0; i < productIds.Length; i++)
            {
                if (selectedProducts.TryGetValue(productIds[i], out var prod) &&
                    !ValidationRules.HasValidScale(quantities[i], prod.QuantityScale))
                {
                    ModelState.AddModelError(
                        string.Empty,
                        prod.QuantityScale == 0
                            ? $"Quantity for {prod.Name} must be a whole number ({prod.BaseUnit})."
                            : $"Quantity for {prod.Name} allows at most {prod.QuantityScale} decimal place(s).");
                }
            }
        }

        if (!ModelState.IsValid ||
            supplier == null ||
            selectedWarehouse == null ||
            productIds == null ||
            quantities == null ||
            unitCosts == null)
        {
            return View();
        }

        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdValue, out var userId))
        {
            ModelState.AddModelError(string.Empty, "Your user identity could not be verified. Please sign in again.");
            return View();
        }

        var configuredCurrency = await _db.BusinessSettingses
            .AsNoTracking()
            .Select(x => x.CurrencyCode)
            .FirstOrDefaultAsync();
        var currency = string.IsNullOrWhiteSpace(configuredCurrency) ? "BDT" : configuredCurrency;

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            // Create the shared document header first so SQL Server generates DocumentId.
            var document = new Document
            {
                DocumentKind = "PurchaseOrder",
                DocumentNo = null, // Keep null until your document-numbering workflow assigns a PO number.
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = currency,
                CreatedByUserId = userId,
                CreatedUtc = DateTime.UtcNow
            };

            await _documentFacade.AddDocumentAsync(document);

            var purchaseOrder = new PurchaseOrder
            {
                DocumentId = document.DocumentId,
                SupplierId = supplier.SupplierId,
                WarehouseId = selectedWarehouse.WarehouseId,
                ExpectedDate = expectedDate?.Date,
                SupplierNameSnapshot = supplier.Name,
                SupplierAddressSnapshot = supplier.Address,
                PaymentTermsDaysSnapshot = supplier.PaymentTermsDays
            };

            await _purchaseOrderFacade.AddPurchaseOrderAsync(purchaseOrder);

            for (var i = 0; i < productIds.Length; i++)
            {
                var product = selectedProducts[productIds[i]];

                // DocumentLine owns the identity LineId. PurchaseOrderLine reuses it
                // because the SQL schema links these two rows by (LineId, DocumentId, ProductId).
                var documentLine = new DocumentLine
                {
                    DocumentId = document.DocumentId,
                    LineNumber = checked((short)(i + 1)),
                    ProductId = product.ProductId
                };

                await _documentLineFacade.AddDocumentLineAsync(documentLine);

                var purchaseOrderLine = new PurchaseOrderLine
                {
                    LineId = documentLine.LineId,
                    DocumentId = document.DocumentId,
                    ProductId = product.ProductId,
                    ProductNameSnapshot = product.Name,
                    UnitSnapshot = product.BaseUnit,
                    OrderedQuantity = quantities[i],
                    UnitCost = unitCosts[i],
                    NetReceivedQuantity = 0,
                    ClosedQuantity = 0
                };

                await _purchaseOrderLineFacade.AddPurchaseOrderLineAsync(purchaseOrderLine);
            }

            await transaction.CommitAsync();
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Failed to save purchase order draft for user {UserId}.", userId);
            ModelState.AddModelError(string.Empty, "The purchase order could not be saved. No inventory was changed. Please try again.");
            return View();
        }

        TempData["SuccessMessage"] = "Purchase order saved as Draft.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var purchaseOrder = await _purchaseOrderFacade.GetPurchaseOrderByIdAsync(id);
        if (document == null || purchaseOrder == null ||
            !document.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase) ||
            !document.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
        {
            return NotFound();
        }

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == purchaseOrder.WarehouseId))
            return Forbid();

        var lines = (await _purchaseOrderLineFacade.GetPurchaseOrderLinesAsync())
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .Select(x => new PurchaseOrderEntryLineViewModel
            {
                ProductId = x.ProductId,
                Quantity = x.OrderedQuantity,
                UnitCost = x.UnitCost
            })
            .ToList();

        await LoadPurchaseFormData();
        return View(new PurchaseOrderEntryViewModel
        {
            DocumentId = id,
            SupplierId = purchaseOrder.SupplierId,
            WarehouseId = purchaseOrder.WarehouseId,
            ExpectedDate = purchaseOrder.ExpectedDate,
            Lines = lines
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, PurchaseOrderEntryViewModel model)
    {
        if (id != model.DocumentId)
            return BadRequest();

        model.Lines ??= new List<PurchaseOrderEntryLineViewModel>();

        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var purchaseOrder = await _purchaseOrderFacade.GetPurchaseOrderByIdAsync(id);
        if (document == null || purchaseOrder == null ||
            !document.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase) ||
            !document.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
        {
            return NotFound();
        }

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == purchaseOrder.WarehouseId))
            return Forbid();

        await LoadPurchaseFormData();

        if (model.Lines.Count == 0)
            ModelState.AddModelError(nameof(model.Lines), "Add at least one product line.");

        if (model.Lines.GroupBy(x => x.ProductId).Any(x => x.Count() > 1))
            ModelState.AddModelError(nameof(model.Lines), "A product can appear only once in a purchase order.");

        var warehouses = await GetAccessibleWarehousesAsync();
        var selectedWarehouse = warehouses.FirstOrDefault(x => x.WarehouseId == model.WarehouseId);
        if (selectedWarehouse == null)
            ModelState.AddModelError(nameof(model.WarehouseId), "Select a warehouse assigned to your account.");

        var supplier = await _supplierFacade.GetSupplierByIdAsync(model.SupplierId);
        if (supplier == null || !supplier.IsActive)
            ModelState.AddModelError(nameof(model.SupplierId), "Select an active supplier.");

        var products = await _productFacade.GetProductsAsync();
        var requestedIds = model.Lines.Select(x => x.ProductId).Distinct().ToHashSet();
        var selectedProducts = products
            .Where(x => requestedIds.Contains(x.ProductId) && x.IsActive)
            .ToDictionary(x => x.ProductId);

        if (requestedIds.Any(x => !selectedProducts.ContainsKey(x)))
            ModelState.AddModelError(nameof(model.Lines), "One or more selected products are inactive or unavailable.");

        foreach (var entry in model.Lines)
        {
            if (entry.Quantity <= 0 || entry.Quantity > ValidationRules.MaxDecimalValue)
                ModelState.AddModelError(nameof(model.Lines), "Order quantities must be greater than zero and within allowed limits.");

            if (entry.UnitCost < 0 || entry.UnitCost > ValidationRules.MaxDecimalValue)
                ModelState.AddModelError(nameof(model.Lines), "Unit costs cannot be negative or exceed allowed limits.");

            if (selectedProducts.TryGetValue(entry.ProductId, out var prod) &&
                !ValidationRules.HasValidScale(entry.Quantity, prod.QuantityScale))
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    prod.QuantityScale == 0
                        ? $"Quantity for {prod.Name} must be a whole number ({prod.BaseUnit})."
                        : $"Quantity for {prod.Name} allows at most {prod.QuantityScale} decimal place(s).");
            }
        }

        if (!ModelState.IsValid || supplier == null || selectedWarehouse == null)
            return View(model);

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            purchaseOrder.SupplierId = supplier.SupplierId;
            purchaseOrder.WarehouseId = selectedWarehouse.WarehouseId;
            purchaseOrder.ExpectedDate = model.ExpectedDate?.Date;
            purchaseOrder.SupplierNameSnapshot = supplier.Name;
            purchaseOrder.SupplierAddressSnapshot = supplier.Address;
            purchaseOrder.PaymentTermsDaysSnapshot = supplier.PaymentTermsDays;

            if (!await _purchaseOrderFacade.UpdatePurchaseOrderAsync(purchaseOrder))
            {
                await transaction.RollbackAsync();
                return NotFound();
            }

            var oldPurchaseLines = (await _purchaseOrderLineFacade.GetPurchaseOrderLinesAsync())
                .Where(x => x.DocumentId == id)
                .ToList();
            foreach (var line in oldPurchaseLines)
                await _purchaseOrderLineFacade.DeletePurchaseOrderLineAsync(line.LineId);

            var oldDocumentLines = (await _documentLineFacade.GetDocumentLinesAsync())
                .Where(x => x.DocumentId == id)
                .ToList();
            foreach (var line in oldDocumentLines)
                await _documentLineFacade.DeleteDocumentLineAsync(line.LineId);

            short lineNumber = 1;
            foreach (var entry in model.Lines)
            {
                var product = selectedProducts[entry.ProductId];
                var documentLine = new DocumentLine
                {
                    DocumentId = id,
                    LineNumber = lineNumber++,
                    ProductId = product.ProductId
                };
                await _documentLineFacade.AddDocumentLineAsync(documentLine);

                await _purchaseOrderLineFacade.AddPurchaseOrderLineAsync(new PurchaseOrderLine
                {
                    LineId = documentLine.LineId,
                    DocumentId = id,
                    ProductId = product.ProductId,
                    ProductNameSnapshot = product.Name,
                    UnitSnapshot = product.BaseUnit,
                    OrderedQuantity = entry.Quantity,
                    UnitCost = entry.UnitCost,
                    NetReceivedQuantity = 0,
                    ClosedQuantity = 0
                });
            }

            await transaction.CommitAsync();
            TempData["SuccessMessage"] = "Draft purchase order updated successfully. Inventory was not changed.";
            return RedirectToAction(nameof(Index));
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Failed to update draft purchase order {DocumentId}.", id);
            ModelState.AddModelError(string.Empty, "The purchase order could not be updated. No inventory was changed.");
            return View(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var purchaseOrder = await _purchaseOrderFacade.GetPurchaseOrderByIdAsync(id);
        if (document == null || purchaseOrder == null ||
            !document.DocumentKind.Equals("PurchaseOrder", StringComparison.OrdinalIgnoreCase) ||
            !document.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Only draft purchase orders can be deleted. Approved or received orders must be handled through the inventory workflow.";
            return RedirectToAction(nameof(Index));
        }

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == purchaseOrder.WarehouseId))
            return Forbid();

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var lines = (await _purchaseOrderLineFacade.GetPurchaseOrderLinesAsync())
                .Where(x => x.DocumentId == id)
                .ToList();
            foreach (var line in lines)
                await _purchaseOrderLineFacade.DeletePurchaseOrderLineAsync(line.LineId);

            var documentLines = (await _documentLineFacade.GetDocumentLinesAsync())
                .Where(x => x.DocumentId == id)
                .ToList();
            foreach (var line in documentLines)
                await _documentLineFacade.DeleteDocumentLineAsync(line.LineId);

            await _purchaseOrderFacade.DeletePurchaseOrderAsync(id);
            await _documentFacade.DeleteDocumentAsync(id);
            await transaction.CommitAsync();
            TempData["SuccessMessage"] = "Draft purchase order deleted successfully.";
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Failed to delete draft purchase order {DocumentId}.", id);
            TempData["ErrorMessage"] = "The draft purchase order could not be deleted.";
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<List<Warehouse>> GetAccessibleWarehousesAsync()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return warehouses;

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new List<Warehouse>();

        var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
        return warehouses.Where(x => assignedIds.Contains(x.WarehouseId)).ToList();
    }

    private async Task<long> GetDefaultWarehouseIdAsync(List<Warehouse> warehouses)
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var primary = (await _warehouseFacade.GetAssignmentsForUserAsync(userId))
                .FirstOrDefault(x => x.IsPrimary && warehouses.Any(w => w.WarehouseId == x.WarehouseId));
            if (primary != null)
                return primary.WarehouseId;
        }

        return warehouses.FirstOrDefault()?.WarehouseId ?? 0;
    }

    private async Task LoadPurchaseFormData()
    {
        var warehouses = await GetAccessibleWarehousesAsync();
        ViewBag.Warehouses = warehouses;
        ViewBag.DefaultWarehouseId = await GetDefaultWarehouseIdAsync(warehouses);
        ViewBag.Suppliers = (await _supplierFacade.GetSuppliersAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
        ViewBag.Products = (await _productFacade.GetProductsAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
    }
}
