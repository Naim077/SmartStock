using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Storekeeper")]
public class StockController : Controller
{
    private readonly IProductFacade _productFacade;
    private readonly IProductStockBalanceFacade _stockFacade;
    private readonly IStockChangeFacade _changeFacade;
    private readonly IStockChangeLineFacade _changeLineFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly IDocumentLineFacade _documentLineFacade;
    private readonly IProductBatchFacade _batchFacade;
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouseFacade;

    public StockController(
        IProductFacade productFacade,
        IProductStockBalanceFacade stockFacade,
        IStockChangeFacade changeFacade,
        IStockChangeLineFacade changeLineFacade,
        IDocumentFacade documentFacade,
        IDocumentLineFacade documentLineFacade,
        IProductBatchFacade batchFacade,
        IBusinessSettingsFacade settingsFacade,
        ApplicationDbContext db,
        IWarehouseFacade warehouseFacade)
    {
        _productFacade = productFacade;
        _stockFacade = stockFacade;
        _changeFacade = changeFacade;
        _changeLineFacade = changeLineFacade;
        _documentFacade = documentFacade;
        _documentLineFacade = documentLineFacade;
        _batchFacade = batchFacade;
        _settingsFacade = settingsFacade;
        _db = db;
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? stockStatus, long? warehouseId, int page = 1)
    {
        var warehouses = await GetAccessibleWarehousesAsync();
        if (warehouses.Count == 0)
            return Forbid();

        var selectedWarehouseId = warehouseId ?? await GetDefaultWarehouseIdAsync(warehouses);
        if (!warehouses.Any(x => x.WarehouseId == selectedWarehouseId))
            return Forbid();

        var products = await _productFacade.GetProductsAsync();
        var balances = (await _stockFacade.GetProductStockBalancesAsync())
            .Where(x => x.WarehouseId == selectedWarehouseId)
            .ToDictionary(x => x.ProductId);

        ViewBag.Warehouses = warehouses;
        ViewBag.SelectedWarehouseId = selectedWarehouseId;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            products = products
                .Where(p =>
                    p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    p.Sku.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (string.Equals(stockStatus, "Out", StringComparison.OrdinalIgnoreCase))
        {
            products = products
                .Where(p => !balances.ContainsKey(p.ProductId) || balances[p.ProductId].Quantity <= 0)
                .ToList();
        }
        else if (string.Equals(stockStatus, "Available", StringComparison.OrdinalIgnoreCase))
        {
            products = products
                .Where(p => balances.ContainsKey(p.ProductId) && balances[p.ProductId].Quantity > 0)
                .ToList();
        }

        ViewBag.Balances = balances;
        ViewBag.CanViewFinancials = User.IsInRole("Owner") || User.IsInRole("Manager");
        ViewBag.Search = search ?? string.Empty;
        ViewBag.StockStatus = stockStatus ?? "All";
        ViewBag.TotalProducts = products.Count;
        ViewBag.InventoryValue = (bool)ViewBag.CanViewFinancials
            ? products.Where(p => balances.ContainsKey(p.ProductId)).Sum(p => balances[p.ProductId].InventoryValue)
            : 0m;
        ViewBag.OutOfStock = products
            .Count(p => !balances.ContainsKey(p.ProductId) || balances[p.ProductId].Quantity <= 0);

        const int pageSize = 20;
        var orderedProducts = products.OrderBy(p => p.Name).ToList();
        var totalProducts = orderedProducts.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalProducts / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalProducts,
            Controller = "Stock",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["stockStatus"] = stockStatus ?? "All",
                ["warehouseId"] = selectedWarehouseId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }
        };

        return View(orderedProducts.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Adjustments(string? search, int page = 1)
    {
        var changes = await _changeFacade.GetStockChangesAsync();
        var documents = (await _documentFacade.GetDocumentsAsync())
            .Where(x => x.DocumentKind.Equals("StockChange", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.DocumentId);

        changes = changes.Where(x => documents.ContainsKey(x.DocumentId)).ToList();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            changes = changes
                .Where(x =>
                    x.Reason.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    x.ChangeKind.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.EvidenceReference ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var accessibleBatches = await GetAccessibleBatchesAsync();
        var accessibleBatchIds = accessibleBatches.Select(x => x.ProductBatchId).ToHashSet();
        var lines = await _changeLineFacade.GetStockChangeLinesAsync();
        var changeIds = changes.Select(x => x.DocumentId).ToHashSet();
        var visibleLines = lines.Where(x => changeIds.Contains(x.DocumentId)).ToList();

        var permittedDocumentIds = visibleLines
            .GroupBy(x => x.DocumentId)
            .Where(group => group.All(line => accessibleBatchIds.Contains(line.ProductBatchId)))
            .Select(group => group.Key)
            .ToHashSet();

        changes = changes.Where(x => permittedDocumentIds.Contains(x.DocumentId)).ToList();

        var warehouseNames = (await GetAccessibleWarehousesAsync())
            .ToDictionary(x => x.WarehouseId, x => x.Name);
        var batchWarehouseIds = accessibleBatches.ToDictionary(x => x.ProductBatchId, x => x.WarehouseId);
        var batchesById = accessibleBatches.ToDictionary(x => x.ProductBatchId);

        ViewBag.WarehouseByDocument = visibleLines
            .Where(x => batchWarehouseIds.ContainsKey(x.ProductBatchId))
            .GroupBy(x => x.DocumentId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var warehouseIds = group.Select(x => batchWarehouseIds[x.ProductBatchId]).Distinct().ToList();
                    return warehouseIds.Count == 1 && warehouseNames.TryGetValue(warehouseIds[0], out var name)
                        ? name
                        : "Multiple warehouses";
                });

        var filteredIds = changes.Select(c => c.DocumentId).ToHashSet();
        ViewBag.Documents = documents;
        var filteredLines = visibleLines.Where(x => filteredIds.Contains(x.DocumentId)).ToList();
        ViewBag.LineCounts = filteredLines
            .GroupBy(x => x.DocumentId)
            .ToDictionary(x => x.Key, x => x.Count());
        var productNames = (await _productFacade.GetProductsAsync())
            .ToDictionary(x => x.ProductId, x => x.Name);
        ViewBag.LineSummaries = filteredLines
            .GroupBy(x => x.DocumentId)
            .ToDictionary(group => group.Key, group =>
            {
                var items = group.Take(8).Select(line =>
                {
                    var productName = productNames.GetValueOrDefault(line.ProductId, "Product " + line.ProductId);
                    if (!batchesById.TryGetValue(line.ProductBatchId, out var batch))
                        return $"{productName} · Batch #{line.ProductBatchId} · {line.QuantityDelta:+0.00;-0.00;0.00} [{line.Bucket}]";

                    var batchLabel = batch.IsUnbatched
                        ? "Unbatched"
                        : batch.BatchNumber ?? $"Batch #{batch.ProductBatchId}";
                    var expiry = batch.ExpiryDate.HasValue
                        ? $" · Exp {batch.ExpiryDate.Value:dd MMM yyyy}"
                        : string.Empty;
                    return $"{productName} · {batchLabel}{expiry} · {line.QuantityDelta:+0.00;-0.00;0.00} [{line.Bucket}]";
                }).ToList();
                if (group.Count() > 8)
                    items.Add($"+{group.Count() - 8} more line(s)");
                return string.Join("; ", items);
            });
        ViewBag.Search = search ?? string.Empty;

        const int adjustmentPageSize = 15;
        var orderedChanges = changes.OrderByDescending(x => documents[x.DocumentId].CreatedUtc).ToList();
        var totalAdjustments = orderedChanges.Count;
        var totalAdjustmentPages = Math.Max(1, (int)Math.Ceiling(totalAdjustments / (double)adjustmentPageSize));
        page = Math.Clamp(page, 1, totalAdjustmentPages);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = adjustmentPageSize,
            TotalItems = totalAdjustments,
            Controller = "Stock",
            Action = nameof(Adjustments),
            RouteValues = new Dictionary<string, string> { ["search"] = search ?? string.Empty }
        };

        return View(orderedChanges.Skip((page - 1) * adjustmentPageSize).Take(adjustmentPageSize).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> CreateCount()
    {
        await LoadAdjustmentFormData();
        var warehouses = await GetAccessibleWarehousesAsync();
        if (warehouses.Count == 0)
            return Forbid();

        ViewBag.IsCountSession = true;
        return View("CreateAdjustment", new StockAdjustmentViewModel
        {
            WarehouseId = await GetDefaultWarehouseIdAsync(warehouses),
            ChangeKind = "CountAdjustment",
            Reason = "Physical stock count",
            Lines = new List<StockAdjustmentLineViewModel> { new() }
        });
    }

    [HttpGet]
    public async Task<IActionResult> CreateAdjustment()
    {
        await LoadAdjustmentFormData();
        var warehouses = await GetAccessibleWarehousesAsync();
        if (warehouses.Count == 0)
            return Forbid();

        ViewBag.IsCountSession = false;
        return View(new StockAdjustmentViewModel
        {
            WarehouseId = await GetDefaultWarehouseIdAsync(warehouses),
            ChangeKind = "Correction",
            Lines = new List<StockAdjustmentLineViewModel> { new() }
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAdjustment(StockAdjustmentViewModel model)
    {
        model.Lines ??= new List<StockAdjustmentLineViewModel>();
        if (string.Equals(model.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
            !User.IsInRole("Owner"))
            return Forbid();

        var products = await _productFacade.GetProductsAsync();
        var activeProducts = products.Where(x => x.IsActive).ToDictionary(x => x.ProductId);
        var batches = await GetAccessibleBatchesAsync();
        await ApplyPhysicalCountDeltasAsync(model, batches);
        await ValidateAdjustmentAsync(model, activeProducts, batches);

        if (!ModelState.IsValid)
        {
            await LoadAdjustmentFormData();
            ViewBag.IsCountSession = string.Equals(model.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase);
            return View(model);
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        var currency = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode;

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var document = new Document
            {
                DocumentKind = "StockChange",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = currency,
                CreatedByUserId = userId,
                CreatedUtc = DateTime.UtcNow
            };
            await _documentFacade.AddDocumentAsync(document);

            var change = new StockChange
            {
                DocumentId = document.DocumentId,
                ChangeKind = model.ChangeKind.Trim(),
                Reason = model.Reason.Trim(),
                EvidenceReference = string.IsNullOrWhiteSpace(model.EvidenceReference)
                    ? null
                    : model.EvidenceReference.Trim(),
                WarehouseId = model.WarehouseId
            };
            await _changeFacade.AddStockChangeAsync(change);

            await ReplaceAdjustmentLines(document.DocumentId, model);
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Stock adjustment saved as Draft. On-hand balances have not changed.";
            return RedirectToAction(nameof(Adjustments));
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The adjustment draft could not be saved.");
            await LoadAdjustmentFormData();
            ViewBag.IsCountSession = string.Equals(model.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase);
            return View(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> EditAdjustment(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var change = await _changeFacade.GetStockChangeByIdAsync(id);
        if (document == null || change == null || !IsAdjustmentDraft(document))
            return NotFound();
        if (!CanManageAdjustmentDraft(document))
            return Forbid();
        if (string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
            !User.IsInRole("Owner"))
            return Forbid();

        var lines = (await _changeLineFacade.GetStockChangeLinesAsync())
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .ToList();

        var accessibleBatchIds = (await GetAccessibleBatchesAsync()).Select(x => x.ProductBatchId).ToHashSet();
        if (lines.Any(x => !accessibleBatchIds.Contains(x.ProductBatchId)))
            return Forbid();

        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var selectedWarehouseId = change.WarehouseId ??
            (await GetAccessibleBatchesAsync())
                .FirstOrDefault(x => x.ProductBatchId == lines.FirstOrDefault()?.ProductBatchId)?.WarehouseId ?? 0;
        if (!accessibleWarehouses.Any(x => x.WarehouseId == selectedWarehouseId))
            return Forbid();

        await LoadAdjustmentFormData();
        ViewBag.IsCountSession = string.Equals(change.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase);
        return View(new StockAdjustmentViewModel
        {
            DocumentId = id,
            WarehouseId = selectedWarehouseId,
            ChangeKind = change.ChangeKind,
            Reason = change.Reason,
            EvidenceReference = change.EvidenceReference,
            Lines = lines.Select(x => new StockAdjustmentLineViewModel
            {
                ProductId = x.ProductId,
                ProductBatchId = x.ProductBatchId,
                Bucket = x.Bucket,
                QuantityDelta = x.QuantityDelta,
                CountedQuantity = x.CountedQuantity ?? ((x.ExpectedQuantity ?? 0m) + x.QuantityDelta),
                ApprovedUnitCost = x.ApprovedUnitCost
            }).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditAdjustment(long id, StockAdjustmentViewModel model)
    {
        if (id != model.DocumentId)
            return BadRequest();

        model.Lines ??= new List<StockAdjustmentLineViewModel>();

        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var change = await _changeFacade.GetStockChangeByIdAsync(id);
        if (document == null || change == null || !IsAdjustmentDraft(document))
            return NotFound();
        if (!CanManageAdjustmentDraft(document))
            return Forbid();
        if ((string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(model.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase)) &&
            !User.IsInRole("Owner"))
            return Forbid();

        var existingLines = (await _changeLineFacade.GetStockChangeLinesAsync())
            .Where(x => x.DocumentId == id)
            .ToList();
        var accessibleBatchIds = (await GetAccessibleBatchesAsync()).Select(x => x.ProductBatchId).ToHashSet();
        if (existingLines.Any(x => !accessibleBatchIds.Contains(x.ProductBatchId)))
            return Forbid();

        var products = await _productFacade.GetProductsAsync();
        var activeProducts = products.Where(x => x.IsActive).ToDictionary(x => x.ProductId);
        var batches = await GetAccessibleBatchesAsync();
        await ApplyPhysicalCountDeltasAsync(model, batches);
        await ValidateAdjustmentAsync(model, activeProducts, batches);

        if (!ModelState.IsValid)
        {
            await LoadAdjustmentFormData();
            ViewBag.IsCountSession = string.Equals(change.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase);
            return View(model);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            change.ChangeKind = model.ChangeKind.Trim();
            change.Reason = model.Reason.Trim();
            change.EvidenceReference = string.IsNullOrWhiteSpace(model.EvidenceReference)
                ? null
                : model.EvidenceReference.Trim();
            change.WarehouseId = model.WarehouseId;
            await _changeFacade.UpdateStockChangeAsync(change);

            await DeleteAdjustmentLines(id);
            await ReplaceAdjustmentLines(id, model);
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Draft adjustment updated successfully.";
            return RedirectToAction(nameof(Adjustments));
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The adjustment draft could not be updated.");
            await LoadAdjustmentFormData();
            ViewBag.IsCountSession = string.Equals(change.ChangeKind, "CountAdjustment", StringComparison.OrdinalIgnoreCase);
            return View(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitAdjustment(long id)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();
        var document = await _db.Documents
            .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {id}")
            .SingleOrDefaultAsync();
        var change = await _db.StockChanges
            .FromSqlInterpolated($"SELECT * FROM [ss].[StockChange] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {id}")
            .SingleOrDefaultAsync();
        if (document == null || change == null || !IsAdjustmentDraft(document))
        {
            await transaction.RollbackAsync();
            return NotFound();
        }
        if (!CanManageAdjustmentDraft(document))
        {
            await transaction.RollbackAsync();
            return Forbid();
        }

        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor : Guid.Empty;
        if (actorId == Guid.Empty ||
            (string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
             !User.IsInRole("Owner")))
            return Forbid();

        var lines = await _db.StockChangeLines.AsNoTracking()
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .ToListAsync();
        if (lines.Count == 0)
        {
            TempData["ErrorMessage"] = "Add at least one adjustment line before submitting.";
            return RedirectToAction(nameof(Adjustments));
        }

        if (lines.Any(x => !x.ExpectedQuantity.HasValue ||
                           !x.CountedQuantity.HasValue ||
                           !x.CapturedProductMovementVersion.HasValue ||
                           !x.CapturedBucketMovementVersion.HasValue))
        {
            TempData["ErrorMessage"] = "This draft has no inventory snapshot. Reopen and save it again before submitting.";
            return RedirectToAction(nameof(Adjustments));
        }

        var batches = await _db.ProductBatches.AsNoTracking()
            .Where(x => lines.Select(line => line.ProductBatchId).Contains(x.ProductBatchId))
            .ToListAsync();
        var allowedWarehouseIds = (await GetAccessibleWarehousesAsync()).Select(x => x.WarehouseId).ToHashSet();
        if (batches.Count != lines.Select(x => x.ProductBatchId).Distinct().Count() ||
            !change.WarehouseId.HasValue ||
            batches.Any(x => !allowedWarehouseIds.Contains(x.WarehouseId) ||
                             x.WarehouseId != change.WarehouseId.Value))
            return Forbid();

        try
        {
            var versionExists = await _db.DocumentVersions.AnyAsync(x =>
                x.DocumentId == id && x.VersionNo == document.CurrentVersionNo);
            if (versionExists)
            {
                TempData["ErrorMessage"] = "This adjustment version already has a snapshot and cannot be resubmitted.";
                await transaction.RollbackAsync();
                return RedirectToAction(nameof(Adjustments));
            }

            var payload = JsonSerializer.Serialize(new
            {
                document.DocumentId,
                document.DocumentKind,
                document.CurrentVersionNo,
                document.CurrencyCode,
                change.ChangeKind,
                change.Reason,
                change.EvidenceReference,
                change.WarehouseId,
                Lines = lines
            });
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = id,
                VersionNo = document.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)),
                SnapshotJson = payload,
                CapturedByUserId = actorId,
                CapturedUtc = DateTime.UtcNow
            });

            document.Status = "Submitted";
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Adjustment submitted for Owner/Manager approval. Stock has not changed.";
        }
        catch
        {
            await transaction.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "The adjustment could not be submitted. No stock changes were committed.";
        }

        return RedirectToAction(nameof(Adjustments));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteAdjustment(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var change = await _changeFacade.GetStockChangeByIdAsync(id);
        if (document == null || change == null || !IsAdjustmentDraft(document))
        {
            TempData["ErrorMessage"] = "Only unposted adjustment drafts can be deleted.";
            return RedirectToAction(nameof(Adjustments));
        }
        if (!CanManageAdjustmentDraft(document))
            return Forbid();

        if (string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
            !User.IsInRole("Owner"))
            return Forbid();

        var accessibleBatchIds = (await GetAccessibleBatchesAsync()).Select(x => x.ProductBatchId).ToHashSet();
        var existingLines = (await _changeLineFacade.GetStockChangeLinesAsync())
            .Where(x => x.DocumentId == id)
            .ToList();
        if (existingLines.Any(x => !accessibleBatchIds.Contains(x.ProductBatchId)))
            return Forbid();

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            await DeleteAdjustmentLines(id);
            await _changeFacade.DeleteStockChangeAsync(id);
            await _documentFacade.DeleteDocumentAsync(id);
            await transaction.CommitAsync();
            TempData["SuccessMessage"] = "Draft adjustment deleted.";
        }
        catch
        {
            await transaction.RollbackAsync();
            TempData["ErrorMessage"] = "The adjustment draft could not be deleted.";
        }

        return RedirectToAction(nameof(Adjustments));
    }

    private bool CanManageAdjustmentDraft(Document document)
    {
        // Storekeepers may prepare and submit only their own drafts. Managers and
        // Owners may manage drafts within their permitted warehouse scope.
        if (!User.IsInRole("Storekeeper"))
            return true;

        return Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) &&
               document.CreatedByUserId == actorId;
    }

    private static bool IsAdjustmentDraft(Document document) =>
        document.DocumentKind.Equals("StockChange", StringComparison.OrdinalIgnoreCase) &&
        document.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase);

    private async Task ValidateAdjustmentAsync(
        StockAdjustmentViewModel model,
        IReadOnlyDictionary<long, Product> products,
        List<ProductBatch> batches)
    {
        if (string.IsNullOrWhiteSpace(model.ChangeKind))
            ModelState.AddModelError(nameof(model.ChangeKind), "Change type is required.");
        else if (string.Equals(model.ChangeKind.Trim(), "Transfer", StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.ChangeKind), "Use warehouse transfers for moving stock between warehouses.");
        else if (!new[] { "CountAdjustment", "Damage", "Loss", "Expiry", "Found", "Correction", "OpeningStock" }
            .Contains(model.ChangeKind.Trim(), StringComparer.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.ChangeKind), "Select a supported stock adjustment type.");

        if (string.IsNullOrWhiteSpace(model.Reason))
            ModelState.AddModelError(nameof(model.Reason), "Reason is required.");

        if (model.Lines.Count == 0)
        {
            ModelState.AddModelError(nameof(model.Lines), "Add at least one adjustment line.");
            return;
        }

        var isPhysicalCount = string.Equals(
            model.ChangeKind?.Trim(), "CountAdjustment", StringComparison.OrdinalIgnoreCase);

        var isOpeningStock = string.Equals(
            model.ChangeKind?.Trim(), "OpeningStock", StringComparison.OrdinalIgnoreCase);
        var isDamage = string.Equals(
            model.ChangeKind?.Trim(), "Damage", StringComparison.OrdinalIgnoreCase);
        var isExpiry = string.Equals(
            model.ChangeKind?.Trim(), "Expiry", StringComparison.OrdinalIgnoreCase);

        if (StockAdjustmentRules.ValidateChangeKind(model.ChangeKind, model.Lines) is { } changeKindError)
            ModelState.AddModelError(nameof(model.Lines), changeKindError);

        if (isOpeningStock && !User.IsInRole("Owner"))
            ModelState.AddModelError(nameof(model.ChangeKind), "Only the Owner can prepare opening stock.");
        if (isOpeningStock && isPhysicalCount)
            ModelState.AddModelError(nameof(model.ChangeKind), "Opening stock is a baseline quantity, not a physical-count variance.");

        var accessibleWarehouseIds = (await GetAccessibleWarehousesAsync())
            .Select(x => x.WarehouseId)
            .ToHashSet();
        if (model.WarehouseId <= 0 || !accessibleWarehouseIds.Contains(model.WarehouseId))
            ModelState.AddModelError(nameof(model.WarehouseId), "Select a warehouse assigned to your account.");

        var lineWarehouseIds = model.Lines
            .Select(line => batches.FirstOrDefault(batch => batch.ProductBatchId == line.ProductBatchId))
            .Where(batch => batch != null)
            .Select(batch => batch!.WarehouseId)
            .Distinct()
            .ToList();

        if (lineWarehouseIds.Count > 1 ||
            (lineWarehouseIds.Count == 1 && lineWarehouseIds[0] != model.WarehouseId))
            ModelState.AddModelError(nameof(model.Lines), "Every selected batch must belong to the selected warehouse.");

        if (isExpiry)
        {
            var businessDate = DateTime.UtcNow.Date;
            foreach (var line in model.Lines)
            {
                var selectedBatch = batches.FirstOrDefault(x =>
                    x.ProductBatchId == line.ProductBatchId && x.ProductId == line.ProductId);
                if (selectedBatch != null &&
                    (!selectedBatch.ExpiryDate.HasValue || selectedBatch.ExpiryDate.Value.Date >= businessDate))
                {
                    ModelState.AddModelError(
                        nameof(model.Lines),
                        "Expiry adjustments can only remove stock from a batch with an expiry date before today.");
                    break;
                }
            }
        }

        var duplicateKeys = model.Lines
            .Where(x => x.ProductBatchId > 0 && !string.IsNullOrWhiteSpace(x.Bucket))
            .GroupBy(x => (x.ProductBatchId, Bucket: x.Bucket.Trim().ToUpperInvariant()))
            .Any(g => g.Count() > 1);
        if (duplicateKeys)
            ModelState.AddModelError(nameof(model.Lines), "Each batch and stock bucket can only appear once per adjustment.");

        var batchIds = model.Lines
            .Where(x => x.ProductBatchId > 0)
            .Select(x => x.ProductBatchId)
            .Distinct()
            .ToArray();

        var balanceRows = batchIds.Length == 0
            ? new List<StockBalance>()
            : await _db.StockBalances.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId))
                .ToListAsync();

        var existingBalances = balanceRows
            .GroupBy(x => (x.ProductBatchId, Bucket: x.Bucket.Trim().ToUpperInvariant()))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        if (isOpeningStock && lineWarehouseIds.Count == 1)
        {
            var openingWarehouseId = lineWarehouseIds[0];
            foreach (var productId in model.Lines.Select(x => x.ProductId).Where(x => x > 0).Distinct())
            {
                var productBalance = await _db.ProductStockBalances.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.WarehouseId == openingWarehouseId && x.ProductId == productId);
                var hasNonZeroBucketOrVersion = await (
                    from balance in _db.StockBalances.AsNoTracking()
                    join batch in _db.ProductBatches.AsNoTracking()
                        on balance.ProductBatchId equals batch.ProductBatchId
                    where batch.WarehouseId == openingWarehouseId && batch.ProductId == productId &&
                          (balance.Quantity != 0m || balance.MovementVersion != 0)
                    select balance.ProductBatchId
                ).AnyAsync();
                var hasMovementHistory = await (
                    from movement in _db.StockMovements.AsNoTracking()
                    join batch in _db.ProductBatches.AsNoTracking()
                        on movement.ProductBatchId equals batch.ProductBatchId
                    where batch.WarehouseId == openingWarehouseId && movement.ProductId == productId
                    select movement.StockMovementId
                ).AnyAsync();

                if ((productBalance != null &&
                     (productBalance.Quantity != 0m || productBalance.InventoryValue != 0m ||
                      productBalance.MovementVersion != 0)) ||
                    hasNonZeroBucketOrVersion || hasMovementHistory)
                {
                    ModelState.AddModelError(nameof(model.Lines),
                        $"Opening stock for product {productId} is allowed only when the warehouse/product has no prior stock or movement history.");
                }
            }
        }

        var lineProductIds = model.Lines
            .Select(x => x.ProductId)
            .Where(x => x > 0)
            .Distinct()
            .ToArray();
        var productBalancesById = await _db.ProductStockBalances.AsNoTracking()
            .Where(x => x.WarehouseId == model.WarehouseId && lineProductIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);

        foreach (var line in model.Lines)
        {
            var productFound = products.TryGetValue(line.ProductId, out var product);
            if (!productFound)
                ModelState.AddModelError(nameof(model.Lines), $"Product {line.ProductId} is unavailable.");

            var batch = batches.FirstOrDefault(x => x.ProductBatchId == line.ProductBatchId);
            if (batch == null || batch.ProductId != line.ProductId ||
                batch.WarehouseId != model.WarehouseId)
                ModelState.AddModelError(nameof(model.Lines), "Each selected batch must belong to its selected product and warehouse.");

            if (string.IsNullOrWhiteSpace(line.Bucket))
            {
                ModelState.AddModelError(nameof(model.Lines), "Select a stock bucket for every adjustment line.");
                continue;
            }

            var normalizedBucket = line.Bucket.Trim();
            if (!new[] { "Available", "Damaged" }.Contains(normalizedBucket, StringComparer.OrdinalIgnoreCase))
            {
                ModelState.AddModelError(nameof(model.Lines), "Choose either the Available or Damaged stock bucket.");
                continue;
            }
            line.Bucket = normalizedBucket.Equals("Available", StringComparison.OrdinalIgnoreCase)
                ? "Available"
                : "Damaged";

            var bucketKey = (line.ProductBatchId, line.Bucket.Trim().ToUpperInvariant());
            var currentQuantity = existingBalances.GetValueOrDefault(bucketKey, 0m);
            decimal effectiveDelta;

            if (isOpeningStock)
            {
                if (!string.Equals(line.Bucket.Trim(), "Available", StringComparison.OrdinalIgnoreCase))
                    ModelState.AddModelError(nameof(model.Lines), "Opening stock must enter the Available bucket.");
                if (line.QuantityDelta <= 0m)
                    ModelState.AddModelError(nameof(model.Lines), "Opening stock quantity must be greater than zero.");
                if (currentQuantity != 0m)
                    ModelState.AddModelError(nameof(model.Lines), "Opening stock can only be applied to an empty batch bucket.");
            }

            if (isPhysicalCount)
            {
                if (!line.CountedQuantity.HasValue)
                {
                    ModelState.AddModelError(nameof(model.Lines), "Enter the physically counted quantity for every count line.");
                    continue;
                }

                if (line.CountedQuantity.Value < 0m ||
                    line.CountedQuantity.Value > ValidationRules.MaxDecimalValue)
                {
                    ModelState.AddModelError(nameof(model.Lines), "Physical count must be between 0 and the supported maximum quantity.");
                    continue;
                }

                if (productFound && !ValidationRules.HasValidScale(line.CountedQuantity.Value, product!.QuantityScale))
                {
                    ModelState.AddModelError(
                        nameof(model.Lines),
                        product!.QuantityScale == 0
                            ? $"Physical count for {product.Name} must be a whole number ({product.BaseUnit})."
                            : $"Physical count for {product.Name} allows at most {product.QuantityScale} decimal place(s).");
                }

                effectiveDelta = line.CountedQuantity.Value - currentQuantity;
                line.QuantityDelta = effectiveDelta;
                if (effectiveDelta == 0m)
                    ModelState.AddModelError(nameof(model.Lines), "The physical count matches current stock. Remove unchanged lines from this adjustment.");
            }
            else
            {
                effectiveDelta = line.QuantityDelta;
                if (effectiveDelta == 0m)
                    ModelState.AddModelError(nameof(model.Lines), "Each adjustment quantity must be non-zero.");
            }

            if (line.ApprovedUnitCost.HasValue)
            {
                if (line.ApprovedUnitCost.Value <= 0m ||
                    line.ApprovedUnitCost.Value > ValidationRules.MaxDecimalValue ||
                    !ValidationRules.HasValidScale(line.ApprovedUnitCost.Value, 2))
                    ModelState.AddModelError(nameof(model.Lines), "An entered unit cost must be positive and have no more than two decimal places.");

                if (effectiveDelta <= 0m)
                    ModelState.AddModelError(nameof(model.Lines), "A unit cost override is only valid for an adjustment that increases stock.");
            }

            // Damage is a balanced Available -> Damaged reclassification. Its
            // positive destination line does not introduce new aggregate stock,
            // so a new unit cost must not be required for that line.
            if (effectiveDelta > 0m && productFound && !isDamage)
            {
                var productBalance = productBalancesById.GetValueOrDefault(line.ProductId);
                var hasWeightedAverageCost = productBalance is not null &&
                                             productBalance.Quantity > 0m &&
                                             productBalance.InventoryValue > 0m;
                if (!hasWeightedAverageCost &&
                    product!.DefaultPurchaseUnitCost <= 0m &&
                    !line.ApprovedUnitCost.HasValue)
                {
                    ModelState.AddModelError(
                        nameof(model.Lines),
                        $"Enter a positive unit cost for {product.Name}; this warehouse has no positive weighted-average or default purchase cost.");
                }
            }

            if (Math.Abs(effectiveDelta) > ValidationRules.MaxDecimalValue)
                ModelState.AddModelError(nameof(model.Lines), $"Adjustment quantity cannot exceed ±{ValidationRules.MaxDecimalValue:N0}.");

            if (productFound && !ValidationRules.HasValidScale(effectiveDelta, product!.QuantityScale))
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    product!.QuantityScale == 0
                        ? $"Adjustment quantity for {product.Name} must be a whole number ({product.BaseUnit})."
                        : $"Adjustment quantity for {product.Name} allows at most {product.QuantityScale} decimal place(s).");
            }

            if (currentQuantity + effectiveDelta < 0m)
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    $"Adjustment for {product?.Name ?? $"product {line.ProductId}"} [{line.Bucket.Trim()}] would make stock negative. Current balance: {currentQuantity:N2}, requested delta: {effectiveDelta:N2}.");
            }
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetAdjustmentBatches(long productId, long warehouseId)
    {
        if (productId <= 0 || warehouseId <= 0)
            return BadRequest(new { message = "Select a product and warehouse." });

        var allowedWarehouseIds = (await GetAccessibleWarehousesAsync())
            .Select(x => x.WarehouseId)
            .ToHashSet();
        if (!allowedWarehouseIds.Contains(warehouseId))
            return Forbid();

        var product = await _db.Products.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProductId == productId && x.IsActive);
        if (product == null)
            return NotFound();

        var batches = await _db.ProductBatches.AsNoTracking()
            .Where(x => x.ProductId == productId && x.WarehouseId == warehouseId)
            .ToListAsync();

        var batchIds = batches.Select(x => x.ProductBatchId).ToArray();
        var balances = batchIds.Length == 0
            ? new List<StockBalance>()
            : await _db.StockBalances.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId))
                .ToListAsync();

        var availableByBatch = balances
            .Where(x => x.Bucket.Equals("Available", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.ProductBatchId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.Quantity));
        var candidates = batches.Select(batch => new BatchAllocationCandidate(
            batch,
            availableByBatch.GetValueOrDefault(batch.ProductBatchId))).ToList();

        var today = DateTime.UtcNow.Date;
        var orderedRecommendedBatches = BatchAllocationPlanner.OrderBatches(
                candidates.Where(candidate =>
                        candidate.AvailableQuantity > 0m &&
                        (!product.ExpiryTracked || candidate.Batch.ExpiryDate.HasValue) &&
                        (!candidate.Batch.ExpiryDate.HasValue ||
                         candidate.Batch.ExpiryDate.Value.Date >= today))
                    .Select(candidate => candidate.Batch),
                product.ExpiryTracked)
            .ToList();
        var recommendedBatchIds = orderedRecommendedBatches
            .Select(batch => batch.ProductBatchId)
            .ToHashSet();
        var recommendedBatchId = orderedRecommendedBatches.FirstOrDefault()?.ProductBatchId;

        // Keep every batch available for adjustment/count operations, but place
        // the current FEFO/FIFO issue recommendations at the top of the selector.
        var orderedBatches = orderedRecommendedBatches
            .Concat(batches.Where(batch => !recommendedBatchIds.Contains(batch.ProductBatchId))
                .OrderBy(batch => batch.ExpiryDate.HasValue ? 0 : 1)
                .ThenBy(batch => batch.ExpiryDate ?? DateTime.MaxValue)
                .ThenBy(batch => batch.FirstReceivedUtc ?? DateTime.MaxValue)
                .ThenBy(batch => batch.ProductBatchId))
            .ToList();

        var options = orderedBatches.Select(batch =>
        {
            var rows = balances.Where(x => x.ProductBatchId == batch.ProductBatchId).ToList();
            var available = rows
                .Where(x => x.Bucket.Equals("Available", StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity);
            var damaged = rows
                .Where(x => x.Bucket.Equals("Damaged", StringComparison.OrdinalIgnoreCase))
                .Sum(x => x.Quantity);
            var identity = batch.IsUnbatched
                ? "Unbatched stock"
                : $"Batch {batch.BatchNumber ?? "Unnumbered"}";
            var expiry = batch.ExpiryDate.HasValue
                ? $" · Expires {batch.ExpiryDate.Value:dd MMM yyyy}"
                : string.Empty;
            var isExpired = batch.ExpiryDate.HasValue && batch.ExpiryDate.Value.Date < today;
            var missingRequiredExpiry = product.ExpiryTracked && !batch.ExpiryDate.HasValue;
            var isRecommended = batch.ProductBatchId == recommendedBatchId;
            var status = isRecommended
                ? "★ Recommended for issue · "
                : isExpired
                    ? "Expired · "
                    : missingRequiredExpiry
                        ? "Expiry date missing · "
                        : string.Empty;

            return new
            {
                batch.ProductBatchId,
                batch.ProductId,
                batch.WarehouseId,
                label = $"{status}{identity}{expiry} · Available {available:N2} · Damaged {damaged:N2}",
                isRecommendedForIssue = isRecommended,
                isExpired,
                missingRequiredExpiry,
                availableQuantity = available,
                damagedQuantity = damaged,
                totalQuantity = rows.Sum(x => x.Quantity),
                expiryDate = batch.ExpiryDate?.ToString("yyyy-MM-dd")
            };
        }).ToList();

        return Json(options);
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

    private async Task<List<ProductBatch>> GetAccessibleBatchesAsync()
    {
        var warehouseIds = (await GetAccessibleWarehousesAsync()).Select(x => x.WarehouseId).ToHashSet();
        return (await _batchFacade.GetProductBatchesAsync())
            .Where(x => warehouseIds.Contains(x.WarehouseId))
            .ToList();
    }

    private async Task LoadAdjustmentFormData()
    {
        ViewBag.Products = (await _productFacade.GetProductsAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
        ViewBag.Batches = await GetAccessibleBatchesAsync();
        ViewBag.Warehouses = await GetAccessibleWarehousesAsync();
    }

    private async Task ApplyPhysicalCountDeltasAsync(
        StockAdjustmentViewModel model,
        IReadOnlyCollection<ProductBatch> accessibleBatches)
    {
        if (!string.Equals(model.ChangeKind?.Trim(), "CountAdjustment", StringComparison.OrdinalIgnoreCase))
            return;

        var varianceLines = new List<StockAdjustmentLineViewModel>();
        var hasInvalidSelection = false;

        foreach (var line in model.Lines)
        {
            var batch = accessibleBatches.SingleOrDefault(x =>
                x.ProductBatchId == line.ProductBatchId && x.ProductId == line.ProductId);
            if (batch == null || string.IsNullOrWhiteSpace(line.Bucket))
            {
                hasInvalidSelection = true;
                continue;
            }

            var expectedQuantity = await _db.StockBalances.AsNoTracking()
                .Where(x => x.ProductBatchId == batch.ProductBatchId &&
                            x.Bucket == line.Bucket.Trim())
                .Select(x => (decimal?)x.Quantity)
                .SingleOrDefaultAsync() ?? 0m;

            // A missing physical count is a validation error, not a zero count.
            if (!line.CountedQuantity.HasValue)
            {
                ModelState.AddModelError(nameof(model.Lines), "Enter the physical count for every selected batch and bucket.");
                hasInvalidSelection = true;
                continue;
            }

            // Never trust a browser-computed delta. Calculate it from the current
            // server-side ledger quantity and the physical count entered by staff.
            line.QuantityDelta = AIMS.Web.Ui.Validation.StockAdjustmentRules.CalculatePhysicalCountVariance(
                expectedQuantity,
                line.CountedQuantity.Value);
            if (line.QuantityDelta != 0m)
                varianceLines.Add(line);
        }

        // Keep invalid rows in the model so the regular validation path can report
        // their product/batch/bucket errors instead of silently dropping them.
        if (hasInvalidSelection)
            return;

        model.Lines = varianceLines;
        if (model.Lines.Count == 0)
            ModelState.AddModelError(nameof(model.Lines), "The physical count has no variances to post.");
    }

    private async Task ReplaceAdjustmentLines(long documentId, StockAdjustmentViewModel model)
    {
        short lineNo = 1;
        foreach (var line in model.Lines)
        {
            var documentLine = new DocumentLine
            {
                DocumentId = documentId,
                LineNumber = lineNo++,
                ProductId = line.ProductId
            };
            await _documentLineFacade.AddDocumentLineAsync(documentLine);

            var batch = await _db.ProductBatches.AsNoTracking()
                .SingleAsync(x => x.ProductBatchId == line.ProductBatchId);
            var bucketBalance = await _db.StockBalances.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ProductBatchId == line.ProductBatchId &&
                                           x.Bucket == line.Bucket.Trim());
            var productBalance = await _db.ProductStockBalances.AsNoTracking()
                .SingleOrDefaultAsync(x => x.WarehouseId == batch.WarehouseId &&
                                           x.ProductId == line.ProductId);
            var expectedQuantity = bucketBalance?.Quantity ?? 0m;
            decimal? approvedUnitCost = line.QuantityDelta > 0m ? line.ApprovedUnitCost : null;

            // Freeze the default cost into the draft when there is no usable WAC.
            // This prevents a later product-cost edit from changing the submitted valuation.
            if (line.QuantityDelta > 0m &&
                !approvedUnitCost.HasValue &&
                (productBalance is null || productBalance.Quantity <= 0m || productBalance.InventoryValue <= 0m))
            {
                var defaultPurchaseUnitCost = await _db.Products.AsNoTracking()
                    .Where(x => x.ProductId == line.ProductId)
                    .Select(x => x.DefaultPurchaseUnitCost)
                    .SingleAsync();
                if (defaultPurchaseUnitCost > 0m)
                    approvedUnitCost = defaultPurchaseUnitCost;
            }

            var changeLine = new StockChangeLine
            {
                LineId = documentLine.LineId,
                DocumentId = documentId,
                ProductId = line.ProductId,
                ProductBatchId = line.ProductBatchId,
                Bucket = line.Bucket.Trim(),
                QuantityDelta = line.QuantityDelta,
                ApprovedUnitCost = approvedUnitCost,
                ExpectedQuantity = expectedQuantity,
                CountedQuantity = model.ChangeKind.Equals("CountAdjustment", StringComparison.OrdinalIgnoreCase)
                    ? line.CountedQuantity
                    : expectedQuantity + line.QuantityDelta,
                CapturedProductMovementVersion = productBalance?.MovementVersion ?? 0,
                CapturedBucketMovementVersion = bucketBalance?.MovementVersion ?? 0
            };
            await _changeLineFacade.AddStockChangeLineAsync(changeLine);
        }
    }

    private async Task DeleteAdjustmentLines(long documentId)
    {
        var lines = (await _changeLineFacade.GetStockChangeLinesAsync())
            .Where(x => x.DocumentId == documentId)
            .ToList();
        foreach (var line in lines)
            await _changeLineFacade.DeleteStockChangeLineAsync(line.LineId);

        var documentLines = (await _documentLineFacade.GetDocumentLinesAsync())
            .Where(x => x.DocumentId == documentId)
            .ToList();
        foreach (var line in documentLines)
            await _documentLineFacade.DeleteDocumentLineAsync(line.LineId);
    }
}
