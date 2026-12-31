using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class SmartReorderController : Controller
{
    private readonly IReorderSuggestionFacade _suggestionFacade;
    private readonly IProductFacade _productFacade;
    private readonly DemandForecastService _forecastService;
    private readonly ApplicationDbContext _db;

    public SmartReorderController(
        IReorderSuggestionFacade suggestionFacade,
        IProductFacade productFacade,
        DemandForecastService forecastService,
        ApplicationDbContext db)
    {
        _suggestionFacade = suggestionFacade;
        _productFacade = productFacade;
        _forecastService = forecastService;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, string? search, int page = 1)
    {
        var allSuggestions = await _suggestionFacade.GetReorderSuggestionsAsync();
        var products = await _productFacade.GetProductsAsync();
        var productLookup = products.ToDictionary(x => x.ProductId);
        var searchTerm = search?.Trim();
        if (searchTerm?.Length > 100)
            searchTerm = searchTerm[..100];

        var suppliers = await _db.Suppliers.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.Name)
            .ToListAsync();
        var warehouses = await _db.Warehouses.AsNoTracking()
            .Where(w => w.IsActive)
            .OrderBy(w => w.Name)
            .ToListAsync();

        var convertedSuggestionIds = (await _db.SuggestionConversions.AsNoTracking()
            .Where(c => c.ReleasedUtc == null)
            .Select(c => c.SuggestionId)
            .ToListAsync())
            .ToHashSet();

        var selectedStatus = string.IsNullOrWhiteSpace(status) ? "All" : status.Trim();

        List<ReorderSuggestion> suggestions;
        if (!selectedStatus.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            suggestions = allSuggestions
                .Where(x => string.Equals(x.Status, selectedStatus, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.GeneratedUtc)
                .ThenByDescending(x => x.SuggestionId)
                .ToList();
        }
        else
        {
            // Default view: show only the latest active suggestion per product
            // (hide Superseded rows and collapse older duplicate Pending/Healthy runs).
            suggestions = allSuggestions
                .Where(x => !string.Equals(x.Status, "Superseded", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.ProductId)
                .Select(g => g
                    .OrderByDescending(x => x.GeneratedUtc)
                    .ThenByDescending(x => x.SuggestionId)
                    .First())
                .OrderByDescending(x => x.GeneratedUtc)
                .ThenByDescending(x => x.SuggestionId)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            suggestions = suggestions
                .Where(x =>
                    productLookup.TryGetValue(x.ProductId, out var product) &&
                    (product.Name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                     (product.Sku ?? string.Empty).Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                     (product.Barcode ?? string.Empty).Contains(searchTerm, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        ViewBag.Products = productLookup;
        ViewBag.StatusOptions = allSuggestions
            .Select(x => x.Status)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .OrderBy(x => x)
            .ToList();
        ViewBag.Suppliers = suppliers;
        ViewBag.Warehouses = warehouses;
        ViewBag.ConvertedIds = convertedSuggestionIds;
        ViewBag.SelectedStatus = selectedStatus;
        ViewBag.Search = searchTerm ?? string.Empty;
        ViewBag.TotalSuggestions = suggestions.Count;
        ViewBag.ProposedUnits = suggestions
            .Where(x => x.SuggestedQuantity.HasValue)
            .Sum(x => x.SuggestedQuantity!.Value);
        ViewBag.PendingReviewCount = suggestions.Count(x =>
            !string.Equals(x.Status, "Approved", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(x.Status, "Rejected", StringComparison.OrdinalIgnoreCase) &&
            !convertedSuggestionIds.Contains(x.SuggestionId) &&
            (x.SuggestedQuantity ?? 0m) > 0m);
        ViewBag.EstimatedCost = suggestions.Sum(x =>
            x.EstimatedCost ?? ((x.SuggestedQuantity ?? 0m) * (x.ProposedUnitCost ?? 0m)));

        const int pageSize = 15;
        var totalSuggestions = suggestions.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalSuggestions / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        ViewBag.Pagination = new AIMS.Web.Ui.Models.PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalSuggestions,
            Controller = "SmartReorder",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["status"] = selectedStatus,
                ["search"] = searchTerm ?? string.Empty
            }
        };

        return View(suggestions.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Generate(CancellationToken cancellationToken)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
            ? parsed
            : null;

        try
        {
            var summary = await _forecastService.RunForecastAsync(userId, cancellationToken);
            var message = $"Forecast completed for {summary.ProductsProcessed} products " +
                          $"({summary.XgboostForecasts} XGBoost, {summary.FallbackForecasts} Moving Average fallback).";
            if (!string.IsNullOrWhiteSpace(summary.Notice))
                message += " " + summary.Notice;

            TempData[summary.MlServiceAvailable ? "SuccessMessage" : "ErrorMessage"] = message;
        }
        catch (Exception)
        {
            TempData["ErrorMessage"] = "Demand forecast run failed. Check server logs and ensure AIMS.ML is running.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveToPurchase(
        long id,
        long? supplierId,
        long? warehouseId,
        decimal? orderQuantity,
        decimal? unitCost,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var suggestion = await _db.ReorderSuggestions
            .FirstOrDefaultAsync(x => x.SuggestionId == id, cancellationToken);
        if (suggestion == null)
            return NotFound();

        if (string.Equals(suggestion.Status, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "This suggestion has already been approved and converted to a purchase order.";
            return RedirectToAction(nameof(Index));
        }

        if (string.Equals(suggestion.Status, "Rejected", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Rejected suggestions cannot be converted to a purchase order.";
            return RedirectToAction(nameof(Index));
        }

        var product = await _db.Products.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProductId == suggestion.ProductId, cancellationToken);
        if (product == null)
        {
            TempData["ErrorMessage"] = "The product for this suggestion no longer exists.";
            return RedirectToAction(nameof(Index));
        }

        var resolvedSupplierId = supplierId ?? suggestion.SupplierId ?? product.PreferredSupplierId;
        var supplier = resolvedSupplierId.HasValue
            ? await _db.Suppliers.AsNoTracking()
                .FirstOrDefaultAsync(s => s.SupplierId == resolvedSupplierId.Value && s.IsActive, cancellationToken)
            : await _db.Suppliers.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.Name)
                .FirstOrDefaultAsync(cancellationToken);

        if (supplier == null)
        {
            TempData["ErrorMessage"] = "No active supplier found. Create or select a supplier before approving.";
            return RedirectToAction(nameof(Index));
        }

        var warehouse = warehouseId.HasValue
            ? await _db.Warehouses.AsNoTracking()
                .FirstOrDefaultAsync(w => w.WarehouseId == warehouseId.Value && w.IsActive, cancellationToken)
            : await _db.Warehouses.AsNoTracking()
                .Where(w => w.IsActive)
                .OrderBy(w => w.WarehouseId)
                .FirstOrDefaultAsync(cancellationToken);

        if (warehouse == null)
        {
            TempData["ErrorMessage"] = "No active warehouse found. Create or select a warehouse before approving.";
            return RedirectToAction(nameof(Index));
        }

        var qty = orderQuantity ?? suggestion.SuggestedQuantity ?? 0m;
        if (qty <= 0m)
        {
            TempData["ErrorMessage"] = "Order quantity must be greater than zero.";
            return RedirectToAction(nameof(Index));
        }

        var cost = unitCost ?? suggestion.ProposedUnitCost ?? product.DefaultPurchaseUnitCost;
        if (cost < 0m)
        {
            TempData["ErrorMessage"] = "Unit cost cannot be negative.";
            return RedirectToAction(nameof(Index));
        }

        var now = DateTime.UtcNow;
        var configuredCurrency = await _db.BusinessSettingses.AsNoTracking()
            .Select(x => x.CurrencyCode)
            .FirstOrDefaultAsync(cancellationToken);
        var currency = string.IsNullOrWhiteSpace(configuredCurrency) ? "BDT" : configuredCurrency;

        var leadDays = (int)Math.Ceiling(supplier.ConfiguredLeadTimeDays ?? suggestion.LeadTimeDays ?? 7m);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var document = new Document
            {
                DocumentKind = "PurchaseOrder",
                DocumentNo = null,
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = currency,
                CreatedByUserId = userId,
                CreatedUtc = now
            };
            _db.Documents.Add(document);
            await _db.SaveChangesAsync(cancellationToken);

            var purchaseOrder = new PurchaseOrder
            {
                DocumentId = document.DocumentId,
                SupplierId = supplier.SupplierId,
                WarehouseId = warehouse.WarehouseId,
                ExpectedDate = now.Date.AddDays(Math.Max(1, leadDays)),
                SupplierNameSnapshot = supplier.Name,
                SupplierAddressSnapshot = supplier.Address,
                PaymentTermsDaysSnapshot = supplier.PaymentTermsDays
            };
            _db.PurchaseOrders.Add(purchaseOrder);
            await _db.SaveChangesAsync(cancellationToken);

            // DocumentLine owns the identity LineId; PurchaseOrderLine reuses it.
            var documentLine = new DocumentLine
            {
                DocumentId = document.DocumentId,
                LineNumber = 1,
                ProductId = product.ProductId
            };
            _db.DocumentLines.Add(documentLine);
            await _db.SaveChangesAsync(cancellationToken);

            var purchaseOrderLine = new PurchaseOrderLine
            {
                LineId = documentLine.LineId,
                DocumentId = document.DocumentId,
                ProductId = product.ProductId,
                ProductNameSnapshot = product.Name,
                UnitSnapshot = product.BaseUnit,
                OrderedQuantity = Math.Round(qty, 2),
                UnitCost = Math.Round(cost, 2),
                NetReceivedQuantity = 0m,
                ClosedQuantity = 0m
            };
            _db.PurchaseOrderLines.Add(purchaseOrderLine);

            var idempotencyRequest = new IdempotencyRequest
            {
                ActorUserId = userId,
                Operation = "SmartReorder.ApproveToPurchase",
                RequestKey = Guid.NewGuid(),
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{suggestion.SuggestionId}:{supplier.SupplierId}:{warehouse.WarehouseId}:{qty:0.00}:{cost:0.00}")),
                RequestStatus = "Completed",
                CreatedUtc = now,
                CompletedUtc = now,
                ResultJson = JsonSerializer.Serialize(new
                {
                    documentId = document.DocumentId,
                    lineId = documentLine.LineId,
                    suggestionId = suggestion.SuggestionId
                })
            };
            _db.IdempotencyRequests.Add(idempotencyRequest);
            await _db.SaveChangesAsync(cancellationToken);

            var conversion = new SuggestionConversion
            {
                SuggestionId = suggestion.SuggestionId,
                OpportunityKey = suggestion.OpportunityKey,
                PurchaseOrderLineId = documentLine.LineId,
                ReviewedQuantity = Math.Round(qty, 2),
                ReviewedUnitCost = Math.Round(cost, 2),
                UncertainOrdersAcknowledged = true,
                ReviewedByUserId = userId,
                ConvertedUtc = now,
                RequestId = idempotencyRequest.RequestId
            };
            _db.SuggestionConversions.Add(conversion);

            suggestion.Status = "Approved";
            suggestion.OutcomeByUserId = userId;
            suggestion.OutcomeUtc = now;
            suggestion.OutcomeReason = $"Approved and converted to Draft PO #{document.DocumentId} ({qty:N2} {product.BaseUnit} from {supplier.Name}).";

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            TempData["SuccessMessage"] = $"Approved {product.Name} — created Draft Purchase Order #{document.DocumentId} for {qty:N2} {product.BaseUnit} ({supplier.Name}).";
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["ErrorMessage"] = "Could not create purchase order from this suggestion. Please try again.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(long id, string? outcomeReason)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var suggestion = await _suggestionFacade.GetReorderSuggestionByIdAsync(id);
        if (suggestion == null)
            return NotFound();

        if (string.Equals(suggestion.Status, "Approved", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Approved suggestions have already been converted to a purchase order and cannot be rejected here.";
            return RedirectToAction(nameof(Index));
        }

        var reason = string.IsNullOrWhiteSpace(outcomeReason)
            ? "Rejected by Owner."
            : outcomeReason.Trim();

        if (reason.Length > 1000)
        {
            TempData["ErrorMessage"] = "Rejection reason must be 1,000 characters or fewer.";
            return RedirectToAction(nameof(Index));
        }

        suggestion.Status = "Rejected";
        suggestion.OutcomeByUserId = userId;
        suggestion.OutcomeUtc = DateTime.UtcNow;
        suggestion.OutcomeReason = reason;

        var updated = await _suggestionFacade.UpdateReorderSuggestionAsync(suggestion);
        TempData[updated ? "SuccessMessage" : "ErrorMessage"] = updated
            ? "Reorder suggestion rejected."
            : "The suggestion could not be rejected.";

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(long id, string outcomeReason)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        if (string.IsNullOrWhiteSpace(outcomeReason) || outcomeReason.Trim().Length > 1000)
        {
            TempData["ErrorMessage"] = "Enter a review note of up to 1,000 characters.";
            return RedirectToAction(nameof(Index));
        }

        var suggestion = await _suggestionFacade.GetReorderSuggestionByIdAsync(id);
        if (suggestion == null)
            return NotFound();

        // The generated forecast values remain unchanged. This records only the human review outcome.
        suggestion.OutcomeByUserId = userId;
        suggestion.OutcomeUtc = DateTime.UtcNow;
        suggestion.OutcomeReason = outcomeReason.Trim();

        var updated = await _suggestionFacade.UpdateReorderSuggestionAsync(suggestion);
        TempData[updated ? "SuccessMessage" : "ErrorMessage"] = updated
            ? "Review note saved."
            : "The review note could not be saved.";

        return RedirectToAction(nameof(Index));
    }
}
