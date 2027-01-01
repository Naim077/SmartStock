using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.DataAccess.Interface;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff,Storekeeper")]
public sealed class InventoryWorkflowController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly IInventoryPostingService _posting;

    public InventoryWorkflowController(
        ApplicationDbContext db,
        IWarehouseFacade warehouseFacade,
        IInventoryPostingService posting)
    {
        _db = db;
        _warehouseFacade = warehouseFacade;
        _posting = posting;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var allowed = await AllowedWarehouseIdsAsync();

        var openPurchaseOrders = await (
            from po in _db.PurchaseOrders.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on po.DocumentId equals d.DocumentId
            where allowed.Contains(po.WarehouseId) &&
                  (d.Status == "Draft" || d.Status == "Approved" || d.Status == "PartiallyReceived")
            select po.DocumentId).CountAsync();

        var draftReceipts = await (
            from gr in _db.GoodsReceipts.AsNoTracking()
            join po in _db.PurchaseOrders.AsNoTracking() on gr.PurchaseOrderId equals po.DocumentId
            join d in _db.Documents.AsNoTracking() on gr.DocumentId equals d.DocumentId
            where allowed.Contains(po.WarehouseId) && d.Status == "Draft"
            select gr.DocumentId).CountAsync();

        var draftSales = await (
            from s in _db.Sales.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on s.DocumentId equals d.DocumentId
            where allowed.Contains(s.WarehouseId) && d.Status == "Draft"
            select s.DocumentId).CountAsync();

        var draftReturns = await (
            from r in _db.SalesReturns.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on r.DocumentId equals d.DocumentId
            where d.Status == "Draft"
            select r.DocumentId).CountAsync();

        var pendingTransfers = await (
            from sc in _db.StockChanges.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on sc.DocumentId equals d.DocumentId
            where sc.ChangeKind == "Transfer" && d.Status != "Posted" && d.Status != "Cancelled"
            select sc.DocumentId).CountAsync();

        var pendingApprovals = await (
            from sc in _db.StockChanges.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on sc.DocumentId equals d.DocumentId
            where sc.ChangeKind != "Transfer" && (d.Status == "PendingApproval" || d.Status == "Submitted")
            select sc.DocumentId).CountAsync();

        var draftAdjustments = await (
            from sc in _db.StockChanges.AsNoTracking()
            join d in _db.Documents.AsNoTracking() on sc.DocumentId equals d.DocumentId
            where sc.ChangeKind != "Transfer" && d.Status == "Draft"
            select sc.DocumentId).CountAsync();

        ViewBag.OpenPurchaseOrders = openPurchaseOrders;
        ViewBag.DraftReceipts = draftReceipts;
        ViewBag.DraftSales = draftSales;
        ViewBag.DraftReturns = draftReturns;
        ViewBag.PendingTransfers = pendingTransfers;
        ViewBag.PendingApprovals = pendingApprovals;
        ViewBag.DraftAdjustments = draftAdjustments;

        return View();
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> PurchaseOrders(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        var storekeeperView = User.IsInRole("Storekeeper");
        var query =
            from po in _db.PurchaseOrders.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on po.DocumentId equals document.DocumentId
            where allowed.Contains(po.WarehouseId) &&
                  (!storekeeperView || document.Status == "Approved" || document.Status == "PartiallyReceived")
            select po;
        const int pageSize = 15;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var rows = await query.OrderByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(PurchaseOrders)
        };
        var ids = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await _db.Documents
            .Where(x => ids.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);
        ViewBag.WarehouseNames = await _db.Warehouses
            .Where(x => allowed.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Name);

        return View(rows);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApprovePurchaseOrder(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var po = await _db.PurchaseOrders
                .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();
            var doc = await _db.Documents
                .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();

            if (po == null || doc == null || doc.DocumentKind != "PurchaseOrder")
            {
                await tx.RollbackAsync();
                return NotFound();
            }

            if (!await CanAccessWarehouseAsync(po.WarehouseId))
            {
                await tx.RollbackAsync();
                return Forbid();
            }

            // Managers must not approve their own purchase orders. An Owner remains
            // the final override when the business has no independent Manager.
            if (!User.IsInRole("Owner") && doc.CreatedByUserId == actor)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Managers cannot approve their own purchase orders. Ask another Manager or the Owner to review this order.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            if (doc.Status != "Draft" || !await _db.PurchaseOrderLines.AnyAsync(x => x.DocumentId == id))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Only a non-empty draft purchase order can be approved.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var payload = JsonSerializer.Serialize(new
            {
                doc.DocumentId,
                doc.DocumentKind,
                doc.CurrentVersionNo,
                PurchaseOrder = po
            });

            if (!await _db.DocumentVersions.AnyAsync(x => x.DocumentId == id && x.VersionNo == doc.CurrentVersionNo))
            {
                _db.DocumentVersions.Add(new DocumentVersion
                {
                    DocumentId = id,
                    VersionNo = doc.CurrentVersionNo,
                    PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)),
                    SnapshotJson = payload,
                    CapturedByUserId = actor,
                    CapturedUtc = DateTime.UtcNow
                });
            }

            _db.Approvals.Add(new Approval
            {
                DocumentId = id,
                VersionNo = doc.CurrentVersionNo,
                Purpose = "PurchaseOrder",
                Decision = "Approved",
                Reason = "Approved for goods receiving.",
                ReviewedByUserId = actor,
                ReviewedUtc = DateTime.UtcNow
            });

            po.ApprovedUtc = DateTime.UtcNow;
            doc.Status = "Approved";

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = "Purchase order approved.";
            return RedirectToAction(nameof(PurchaseOrders));
        }
        catch
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "The purchase order could not be approved. Please try again.";
            return RedirectToAction(nameof(PurchaseOrders));
        }
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> CancelPurchaseOrder(long id, string? reason) =>
        ClosePurchaseOrderAsync(id, reason, shortClose: false);

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> ShortClosePurchaseOrder(long id, string? reason) =>
        ClosePurchaseOrderAsync(id, reason, shortClose: true);

    private async Task<IActionResult> ClosePurchaseOrderAsync(long id, string? reason, bool shortClose)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 3 || reason.Trim().Length > 500)
        {
            TempData["ErrorMessage"] = "Enter a reason between 3 and 500 characters.";
            return RedirectToAction(nameof(PurchaseOrders));
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var po = await _db.PurchaseOrders
                .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();
            var document = await _db.Documents
                .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();

            if (po == null || document == null || document.DocumentKind != "PurchaseOrder")
            {
                await tx.RollbackAsync();
                return NotFound();
            }

            if (!await CanAccessWarehouseAsync(po.WarehouseId))
            {
                await tx.RollbackAsync();
                return Forbid();
            }

            var allowedStatuses = shortClose
                ? new[] { "Approved", "PartiallyReceived" }
                : new[] { "Draft", "Approved" };
            if (!allowedStatuses.Contains(document.Status, StringComparer.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = shortClose
                    ? "Only approved or partially received purchase orders can be short-closed."
                    : "Only draft or approved purchase orders can be cancelled. Use short-close after any goods have been received.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var lines = await _db.PurchaseOrderLines
                .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrderLine] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .OrderBy(x => x.LineId)
                .ToListAsync();
            if (lines.Count == 0)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "A purchase order without lines cannot be closed.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            if (!shortClose && lines.Any(x => x.NetReceivedQuantity > 0m))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "This purchase order has received goods. Use short-close to close only the remaining quantity.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var hasUnpostedReceipt = await (
                from receipt in _db.GoodsReceipts
                join receiptDocument in _db.Documents on receipt.DocumentId equals receiptDocument.DocumentId
                where receipt.PurchaseOrderId == id &&
                      receiptDocument.Status == "Draft"
                select receipt.DocumentId).AnyAsync();

            if (hasUnpostedReceipt)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "This purchase order has an unposted goods receipt. Post or cancel that receipt before closing the order.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var closedLines = 0;
            foreach (var line in lines)
            {
                var outstanding = line.OrderedQuantity - line.NetReceivedQuantity - line.ClosedQuantity;
                if (outstanding < 0m)
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = "A purchase order line has inconsistent received or closed quantities. No changes were made.";
                    return RedirectToAction(nameof(PurchaseOrders));
                }

                if (outstanding == 0m)
                    continue;

                line.ClosedQuantity = decimal.Round(
                    line.ClosedQuantity + outstanding,
                    2,
                    MidpointRounding.AwayFromZero);
                closedLines++;
            }

            if (closedLines == 0)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "There is no outstanding quantity left to close.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var now = DateTime.UtcNow;
            po.ClosedOrCancelledByUserId = actor;
            po.ClosedOrCancelledUtc = now;
            po.CloseReason = reason.Trim();
            document.Status = shortClose ? "ShortClosed" : "Cancelled";

            _db.Approvals.Add(new Approval
            {
                DocumentId = id,
                VersionNo = document.CurrentVersionNo,
                Purpose = "PurchaseOrder",
                Decision = shortClose ? "ShortClosed" : "Cancelled",
                Reason = reason.Trim(),
                ReviewedByUserId = actor,
                ReviewedUtc = now
            });

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = shortClose
                ? "Purchase order short-closed. All remaining line quantities are now closed; received stock was not changed."
                : "Purchase order cancelled. Its ordered quantities were closed; no stock or supplier ledger entries were changed.";
        }
        catch (Exception)
        {
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            // The controller returns a safe error message after rolling the transaction back.
            TempData["ErrorMessage"] = "The purchase order could not be closed. No inventory quantities were changed.";
        }

        return RedirectToAction(nameof(PurchaseOrders));
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Receive(long id)
    {
        var po = await _db.PurchaseOrders.FindAsync(id);
        var doc = await _db.Documents.FindAsync(id);
        if (po == null || doc == null || !IsReceivable(doc))
            return NotFound();

        if (!await CanAccessWarehouseAsync(po.WarehouseId))
            return Forbid();

        var lines = await _db.PurchaseOrderLines
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .ToListAsync();

        await LoadReceiptDataAsync(po, lines);
        return View(new GoodsReceiptEntryViewModel
        {
            PurchaseOrderId = id,
            Lines = lines.Select(x => new GoodsReceiptLineEntryViewModel
            {
                PurchaseOrderLineId = x.LineId
            }).ToList()
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReceipt(GoodsReceiptEntryViewModel model)
    {
        model.Lines ??= new List<GoodsReceiptLineEntryViewModel>();

        var po = await _db.PurchaseOrders.FindAsync(model.PurchaseOrderId);
        var pdoc = await _db.Documents.FindAsync(model.PurchaseOrderId);
        if (po == null || pdoc == null || !IsReceivable(pdoc))
            return NotFound();

        if (!await CanAccessWarehouseAsync(po.WarehouseId))
            return Forbid();

        var orderLines = await _db.PurchaseOrderLines
            .Where(x => x.DocumentId == po.DocumentId)
            .OrderBy(x => x.LineId)
            .ToListAsync();

        var orderLineMap = orderLines.ToDictionary(x => x.LineId);

        if (model.Lines.Any(x => x.Quantity < 0))
            ModelState.AddModelError(nameof(model.Lines), "Receive quantities cannot be negative.");

        var lines = model.Lines.Where(x => x.Quantity > 0).ToList();
        if (lines.Count == 0)
            ModelState.AddModelError(nameof(model.Lines), "Enter at least one positive quantity.");

        if (lines.Select(x => x.PurchaseOrderLineId).Distinct().Count() != lines.Count)
            ModelState.AddModelError(nameof(model.Lines), "Each PO line may appear once.");

        foreach (var line in lines)
        {
            if (!orderLineMap.TryGetValue(line.PurchaseOrderLineId, out var poLine))
            {
                ModelState.AddModelError(nameof(model.Lines), "A line is not part of this PO.");
                continue;
            }

            var remaining = poLine.OrderedQuantity - poLine.ClosedQuantity - poLine.NetReceivedQuantity;
            if (line.Quantity > remaining)
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    $"Receipt quantity for {poLine.ProductNameSnapshot} ({line.Quantity:N2}) exceeds remaining PO quantity ({remaining:N2}).");
            }

            var product = await _db.Products.FindAsync(poLine.ProductId);
            if (product?.ExpiryTracked == true)
            {
                if (string.IsNullOrWhiteSpace(line.BatchNumber) || !line.ExpiryDate.HasValue)
                {
                    ModelState.AddModelError(
                        nameof(model.Lines),
                        $"Batch number and expiry date are required for {poLine.ProductNameSnapshot}.");
                }
                else if (line.ExpiryDate.Value.Date < BangladeshTime.Today)
                {
                    ModelState.AddModelError(
                        nameof(model.Lines),
                        $"Expiry date for {poLine.ProductNameSnapshot} cannot be in the past.");
                }
            }
        }

        if (!ModelState.IsValid)
        {
            SyncReceiptViewLines(model, orderLines);
            await LoadReceiptDataAsync(po, orderLines);
            return View("Receive", model);
        }

        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var locked = await _db.PurchaseOrderLines
                .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrderLine] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={po.DocumentId}")
                .ToListAsync();
            var lockedMap = locked.ToDictionary(x => x.LineId);

            if (lines.Any(x =>
                !lockedMap.TryGetValue(x.PurchaseOrderLineId, out var poLine) ||
                x.Quantity > poLine.OrderedQuantity - poLine.ClosedQuantity - poLine.NetReceivedQuantity))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Receipt quantity exceeds the remaining PO quantity.";
                return RedirectToAction(nameof(PurchaseOrders));
            }

            var doc = new Document
            {
                DocumentKind = "GoodsReceipt",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = pdoc.CurrencyCode,
                CreatedByUserId = actor,
                CreatedUtc = DateTime.UtcNow
            };
            _db.Documents.Add(doc);
            await _db.SaveChangesAsync();

            _db.GoodsReceipts.Add(new GoodsReceipt
            {
                DocumentId = doc.DocumentId,
                PurchaseOrderId = po.DocumentId,
                SupplierDeliveryReference = string.IsNullOrWhiteSpace(model.SupplierDeliveryReference)
                    ? null
                    : model.SupplierDeliveryReference.Trim()
            });

            short lineNumber = 1;
            foreach (var entry in lines)
            {
                var poLine = lockedMap[entry.PurchaseOrderLineId];
                var product = await _db.Products.FindAsync(poLine.ProductId);
                if (product == null)
                {
                    await tx.RollbackAsync();
                    return BadRequest("Purchase product no longer exists.");
                }

                var batch = new ProductBatch
                {
                    ProductId = product.ProductId,
                    WarehouseId = po.WarehouseId,
                    IsUnbatched = !product.ExpiryTracked,
                    BatchNumber = product.ExpiryTracked ? entry.BatchNumber!.Trim() : null,
                    NormalizedBatchNumber = product.ExpiryTracked ? entry.BatchNumber!.Trim().ToUpperInvariant() : null,
                    ExpiryDate = product.ExpiryTracked ? entry.ExpiryDate!.Value.Date : null
                };
                _db.ProductBatches.Add(batch);

                var docLine = new DocumentLine
                {
                    DocumentId = doc.DocumentId,
                    LineNumber = lineNumber++,
                    ProductId = product.ProductId
                };
                _db.DocumentLines.Add(docLine);
                await _db.SaveChangesAsync();

                _db.GoodsReceiptLines.Add(new GoodsReceiptLine
                {
                    LineId = docLine.LineId,
                    DocumentId = doc.DocumentId,
                    ProductId = product.ProductId,
                    PurchaseOrderId = po.DocumentId,
                    PurchaseOrderLineId = poLine.LineId,
                    ProductBatchId = batch.ProductBatchId,
                    Bucket = "Available",
                    Quantity = entry.Quantity,
                    UnitCost = poLine.UnitCost
                });
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = "Goods receipt draft saved. Stock changes only when posted.";
            return RedirectToAction(nameof(Receipts));
        }
        catch
        {
            await tx.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The goods receipt draft could not be saved. Please try again.");
            SyncReceiptViewLines(model, orderLines);
            await LoadReceiptDataAsync(po, orderLines);
            return View("Receive", model);
        }
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Receipts(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        var query =
            from receipt in _db.GoodsReceipts.AsNoTracking()
            join po in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals po.DocumentId
            where allowed.Contains(po.WarehouseId)
            select receipt;
        const int pageSize = 15;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var rows = await query.OrderByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(Receipts)
        };
        var ids = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await _db.Documents
            .Where(x => ids.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);

        return View(rows);
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> ReverseReceipt(long id)
    {
        var receipt = await _db.GoodsReceipts.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentId == id);
        var originalDocument = receipt == null
            ? null
            : await _db.Documents.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == id);
        var po = receipt == null
            ? null
            : await _db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == receipt.PurchaseOrderId);

        if (receipt == null || originalDocument == null || po == null ||
            originalDocument.DocumentKind != "GoodsReceipt")
            return NotFound();

        if (!await CanAccessWarehouseAsync(po.WarehouseId))
            return Forbid();

        var supplierName = await _db.Suppliers.AsNoTracking()
            .Where(x => x.SupplierId == po.SupplierId)
            .Select(x => x.Name)
            .SingleOrDefaultAsync() ?? po.SupplierNameSnapshot;
        var warehouseName = await _db.Warehouses.AsNoTracking()
            .Where(x => x.WarehouseId == po.WarehouseId)
            .Select(x => x.Name)
            .SingleOrDefaultAsync() ?? $"Warehouse #{po.WarehouseId}";
        var lines = await _db.GoodsReceiptLines.AsNoTracking()
            .Where(x => x.DocumentId == id)
            .ToListAsync();
        var reversal = await _db.GoodsReceiptReversals.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OriginalGoodsReceiptId == id);
        var reversalDocument = reversal == null
            ? null
            : await _db.Documents.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == reversal.DocumentId);
        var draft = await _db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentKind == "GoodsReceiptReversal" &&
                                       x.DocumentNo == $"GRN-REV-{id}" &&
                                       x.Status == "Draft");
        var existingReason = reversal?.Reason;
        if (draft != null)
        {
            var draftVersion = await _db.DocumentVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == draft.DocumentId &&
                                           x.VersionNo == draft.CurrentVersionNo);
            if (draftVersion != null)
            {
                try
                {
                    using var payload = JsonDocument.Parse(draftVersion.SnapshotJson);
                    if (payload.RootElement.TryGetProperty("Reason", out var savedReason))
                        existingReason = savedReason.GetString();
                }
                catch (JsonException)
                {
                    existingReason = null;
                }
            }
        }

        var originalPosting = await _db.Postings.AsNoTracking()
            .Where(x => x.DocumentId == id && x.VersionNo == originalDocument.CurrentVersionNo)
            .Select(x => (long?)x.PostingId)
            .SingleOrDefaultAsync();

        return View(new GoodsReceiptReversalViewModel
        {
            OriginalGoodsReceiptId = id,
            ReceiptNumber = originalDocument.DocumentNo ?? $"GRN-{id}",
            PurchaseOrderId = po.DocumentId,
            SupplierName = supplierName,
            WarehouseName = warehouseName,
            ReceivedUtc = originalPosting.HasValue
                ? await _db.Postings.Where(x => x.PostingId == originalPosting.Value)
                    .Select(x => x.PostedUtc).SingleAsync()
                : originalDocument.CreatedUtc,
            ReceivedQuantity = lines.Sum(x => x.Quantity),
            PayableAmount = lines.Sum(x => x.PayableAmount),
            AlreadyReversed = reversal != null || originalDocument.Status.Equals("Reversed", StringComparison.OrdinalIgnoreCase),
            HasDraftReversal = draft != null,
            ReversalDocumentId = reversal?.DocumentId ?? draft?.DocumentId,
            ReversalStatus = reversalDocument?.Status ?? draft?.Status,
            ExistingReason = existingReason,
            Reason = existingReason ?? string.Empty
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReverseReceipt(GoodsReceiptReversalViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Reason) ||
            model.Reason.Trim().Length < 3 ||
            model.Reason.Trim().Length > 500)
            ModelState.AddModelError(nameof(model.Reason), "Enter a reversal reason from 3 to 500 characters.");

        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Review the reversal reason and try again.";
            return RedirectToAction(nameof(ReverseReceipt), new { id = model.OriginalGoodsReceiptId });
        }

        long reversalDocumentId;
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            try
            {
                var originalDocument = await _db.Documents.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {model.OriginalGoodsReceiptId}")
                    .SingleOrDefaultAsync();
                var receipt = await _db.GoodsReceipts.SingleOrDefaultAsync(
                    x => x.DocumentId == model.OriginalGoodsReceiptId);
                var po = receipt == null ? null : await _db.PurchaseOrders.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {receipt.PurchaseOrderId}")
                    .SingleOrDefaultAsync();

                if (originalDocument == null || receipt == null || po == null ||
                    originalDocument.DocumentKind != "GoodsReceipt")
                {
                    await tx.RollbackAsync();
                    return NotFound();
                }

                if (!await CanAccessWarehouseAsync(po.WarehouseId))
                {
                    await tx.RollbackAsync();
                    return Forbid();
                }

                if (await _db.GoodsReceiptReversals.AnyAsync(
                    x => x.OriginalGoodsReceiptId == model.OriginalGoodsReceiptId))
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = "This goods receipt has already been reversed.";
                    return RedirectToAction(nameof(Receipts));
                }

                if (!originalDocument.Status.Equals("Posted", StringComparison.OrdinalIgnoreCase))
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = "Only a posted goods receipt can be reversed.";
                    return RedirectToAction(nameof(Receipts));
                }

                var reversalNumber = $"GRN-REV-{model.OriginalGoodsReceiptId}";
                var draft = await _db.Documents
                    .SingleOrDefaultAsync(x => x.DocumentKind == "GoodsReceiptReversal" &&
                                               x.DocumentNo == reversalNumber &&
                                               x.Status == "Draft");
                if (draft == null)
                {
                    var now = DateTime.UtcNow;
                    draft = new Document
                    {
                        DocumentKind = "GoodsReceiptReversal",
                        DocumentNo = reversalNumber,
                        Status = "Draft",
                        CurrentVersionNo = 1,
                        CurrencyCode = originalDocument.CurrencyCode,
                        CreatedByUserId = actor,
                        CreatedUtc = now
                    };
                    _db.Documents.Add(draft);
                    await _db.SaveChangesAsync();

                    var payload = JsonSerializer.Serialize(new
                    {
                        draft.DocumentId,
                        draft.DocumentKind,
                        draft.CurrentVersionNo,
                        draft.CurrencyCode,
                        OriginalGoodsReceiptId = model.OriginalGoodsReceiptId,
                        Reason = model.Reason.Trim()
                    });
                    _db.DocumentVersions.Add(new DocumentVersion
                    {
                        DocumentId = draft.DocumentId,
                        VersionNo = draft.CurrentVersionNo,
                        PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)),
                        SnapshotJson = payload,
                        CapturedByUserId = actor,
                        CapturedUtc = now
                    });
                    _db.Approvals.Add(new Approval
                    {
                        DocumentId = draft.DocumentId,
                        VersionNo = draft.CurrentVersionNo,
                        Purpose = "GoodsReceiptReversal",
                        Decision = "Approved",
                        Reason = model.Reason.Trim(),
                        ReviewedByUserId = actor,
                        ReviewedUtc = now
                    });
                    await _db.SaveChangesAsync();
                }
                else
                {
                    var version = await _db.DocumentVersions.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.DocumentId == draft.DocumentId &&
                                                   x.VersionNo == draft.CurrentVersionNo);
                    if (version == null)
                    {
                        await tx.RollbackAsync();
                        TempData["ErrorMessage"] = "The saved reversal draft has no review snapshot and cannot be posted.";
                        return RedirectToAction(nameof(Receipts));
                    }

                    using var payload = JsonDocument.Parse(version.SnapshotJson);
                    if (!payload.RootElement.TryGetProperty("OriginalGoodsReceiptId", out var sourceId) ||
                        !sourceId.TryGetInt64(out var savedSourceId) ||
                        savedSourceId != model.OriginalGoodsReceiptId)
                    {
                        await tx.RollbackAsync();
                        TempData["ErrorMessage"] = "The saved reversal draft does not match this goods receipt.";
                        return RedirectToAction(nameof(Receipts));
                    }
                }

                reversalDocumentId = draft.DocumentId;
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                _db.ChangeTracker.Clear();
                TempData["ErrorMessage"] = "The reversal request could not be prepared. No stock or ledger changes were made.";
                return RedirectToAction(nameof(Receipts));
            }
        }

        var result = await _posting.PostGoodsReceiptReversalAsync(reversalDocumentId, actor);
        SetPostingResult(result, "Goods receipt reversal");
        return RedirectToAction(nameof(Receipts));
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostReceipt(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var receipt = await _db.GoodsReceipts.FindAsync(id);
        var po = receipt == null ? null : await _db.PurchaseOrders.FindAsync(receipt.PurchaseOrderId);
        if (receipt == null || po == null)
            return NotFound();

        if (!await CanAccessWarehouseAsync(po.WarehouseId))
            return Forbid();

        var result = await _posting.PostGoodsReceiptAsync(id, actor);
        SetPostingResult(result, "Goods receipt");
        return RedirectToAction(nameof(Receipts));
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Sales(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        IQueryable<Sale> query = _db.Sales.AsNoTracking()
            .Where(x => allowed.Contains(x.WarehouseId));
        if (User.IsInRole("Sales Staff"))
        {
            var actor = ActorId();
            if (actor == Guid.Empty)
                return Forbid();

            query =
                from sale in query
                join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
                where document.CreatedByUserId == actor
                select sale;
        }

        const int pageSize = 15;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var rows = await query.OrderByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var ids = rows.Select(x => x.DocumentId).ToArray();
        var documents = await _db.Documents
            .Where(x => ids.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(Sales)
        };

        ViewBag.Documents = documents;
        ViewBag.WarehouseNames = await _db.Warehouses
            .Where(x => allowed.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Name);

        return View(rows);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Sales Staff")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FulfillSale(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var sale = await _db.Sales.FindAsync(id);
        var saleDocument = await _db.Documents.FindAsync(id);
        if (sale == null || saleDocument == null)
            return NotFound();

        if (!CanAccessSalesDocument(saleDocument))
            return Forbid();

        if (!await CanAccessWarehouseAsync(sale.WarehouseId))
            return Forbid();

        var result = await _posting.PostSaleAsync(id, actor);
        SetPostingResult(result, "Sale fulfillment");
        return RedirectToAction(nameof(Sales));
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Return(long id)
    {
        var sale = await _db.Sales.FindAsync(id);
        var doc = await _db.Documents.FindAsync(id);
        if (sale == null || doc == null || doc.Status != "Posted")
            return NotFound();

        if (!CanAccessSalesDocument(doc))
            return Forbid();

        if (!await CanAccessWarehouseAsync(sale.WarehouseId))
            return Forbid();

        var options = await GetReturnOptionsAsync(id);
        ViewBag.Allocations = options;

        return View(new ReturnEntryViewModel
        {
            OriginalSaleId = id,
            Lines = options.Select(x => new ReturnLineEntryViewModel
            {
                OriginalAllocationId = x.AllocationId
            }).ToList()
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Sales Staff")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReturn(ReturnEntryViewModel model)
    {
        model.Lines ??= new List<ReturnLineEntryViewModel>();

        var sale = await _db.Sales.FindAsync(model.OriginalSaleId);
        var sdoc = await _db.Documents.FindAsync(model.OriginalSaleId);
        if (sale == null || sdoc == null || sdoc.Status != "Posted")
            return NotFound();

        if (!CanAccessSalesDocument(sdoc))
            return Forbid();

        if (!await CanAccessWarehouseAsync(sale.WarehouseId))
            return Forbid();

        if (string.IsNullOrWhiteSpace(model.Reason))
            ModelState.AddModelError(nameof(model.Reason), "Reason is required.");

        if (model.Lines.Any(x => x.Quantity < 0))
            ModelState.AddModelError(nameof(model.Lines), "Return quantities cannot be negative.");

        var entries = model.Lines.Where(x => x.Quantity > 0).ToList();
        if (entries.Count == 0 || entries.Select(x => x.OriginalAllocationId).Distinct().Count() != entries.Count)
            ModelState.AddModelError(nameof(model.Lines), "Choose at least one unique allocation with a positive quantity.");

        if (entries.Any(x => x.Disposition != "Restock" && x.Disposition != "Damaged"))
            ModelState.AddModelError(nameof(model.Lines), "Choose Restock or Damaged.");

        if (!ModelState.IsValid)
        {
            ViewBag.Allocations = await GetReturnOptionsAsync(model.OriginalSaleId);
            return View("Return", model);
        }

        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            _ = await _db.Sales
                .FromSqlInterpolated($"SELECT * FROM [ss].[Sale] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={sale.DocumentId}")
                .SingleAsync();

            var allocationIds = entries.Select(x => x.OriginalAllocationId).ToArray();
            var allocations = await _db.SaleBatchAllocations
                .Where(x => allocationIds.Contains(x.AllocationId) && x.SaleId == sale.DocumentId)
                .ToDictionaryAsync(x => x.AllocationId);

            var returned = await (
                from line in _db.SalesReturnLines
                join ret in _db.SalesReturns on line.DocumentId equals ret.DocumentId
                join docRow in _db.Documents on ret.DocumentId equals docRow.DocumentId
                where ret.OriginalSaleId == sale.DocumentId &&
                      docRow.Status == "Posted" &&
                      allocationIds.Contains(line.OriginalAllocationId)
                group line by line.OriginalAllocationId into g
                select new { Id = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.Id, x => x.Qty);

            var saleLines = await _db.SaleLines
                .Where(x => x.DocumentId == sale.DocumentId)
                .ToDictionaryAsync(x => x.LineId);

            if (allocations.Count != entries.Count ||
                entries.Any(x =>
                    !allocations.TryGetValue(x.OriginalAllocationId, out var allocation) ||
                    x.Quantity > allocation.Quantity - returned.GetValueOrDefault(x.OriginalAllocationId)))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Return quantities must be within the unreturned quantity of the original sale allocations.";
                return RedirectToAction(nameof(Sales));
            }

            var doc = new Document
            {
                DocumentKind = "SalesReturn",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = sdoc.CurrencyCode,
                CreatedByUserId = actor,
                CreatedUtc = DateTime.UtcNow
            };
            _db.Documents.Add(doc);
            await _db.SaveChangesAsync();

            _db.SalesReturns.Add(new SalesReturn
            {
                DocumentId = doc.DocumentId,
                OriginalSaleId = sale.DocumentId,
                ReturnMode = "Stock",
                Reason = model.Reason.Trim()
            });

            short lineNumber = 1;
            foreach (var entry in entries)
            {
                var allocation = allocations[entry.OriginalAllocationId];
                if (!saleLines.TryGetValue(allocation.SaleLineId, out var saleLine))
                {
                    await tx.RollbackAsync();
                    return BadRequest("Original sale line missing.");
                }

                var docLine = new DocumentLine
                {
                    DocumentId = doc.DocumentId,
                    LineNumber = lineNumber++,
                    ProductId = allocation.ProductId
                };
                _db.DocumentLines.Add(docLine);
                await _db.SaveChangesAsync();

                _db.SalesReturnLines.Add(new SalesReturnLine
                {
                    LineId = docLine.LineId,
                    DocumentId = doc.DocumentId,
                    ProductId = allocation.ProductId,
                    OriginalSaleId = sale.DocumentId,
                    OriginalAllocationId = allocation.AllocationId,
                    Quantity = entry.Quantity,
                    Disposition = entry.Disposition,
                    CreditAmount = saleLine.Quantity > 0 ? Money(saleLine.NetAmount / saleLine.Quantity * entry.Quantity) : 0m,
                    RestockValue = allocation.Quantity > 0 ? Money(allocation.InventoryValue / allocation.Quantity * entry.Quantity) : 0m
                });
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = "Return saved as a draft. It restores stock only after posting.";
            return RedirectToAction(nameof(Returns));
        }
        catch
        {
            await tx.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The sales return draft could not be saved. Please try again.");
            ViewBag.Allocations = await GetReturnOptionsAsync(model.OriginalSaleId);
            return View("Return", model);
        }
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Returns(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        IQueryable<long> saleIdsQuery = _db.Sales.AsNoTracking()
            .Where(x => allowed.Contains(x.WarehouseId))
            .Select(x => x.DocumentId);

        if (User.IsInRole("Sales Staff"))
        {
            var actor = ActorId();
            if (actor == Guid.Empty)
                return Forbid();

            saleIdsQuery =
                from saleId in saleIdsQuery
                join document in _db.Documents.AsNoTracking() on saleId equals document.DocumentId
                where document.CreatedByUserId == actor
                select saleId;
        }

        var query = _db.SalesReturns.AsNoTracking()
            .Where(x => saleIdsQuery.Contains(x.OriginalSaleId));
        const int pageSize = 15;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var rows = await query.OrderByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(Returns)
        };
        var ids = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await _db.Documents
            .Where(x => ids.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);

        return View(rows);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostReturn(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var ret = await _db.SalesReturns.FindAsync(id);
        var sale = ret == null ? null : await _db.Sales.FindAsync(ret.OriginalSaleId);
        if (ret == null || sale == null)
            return NotFound();

        if (!await CanAccessWarehouseAsync(sale.WarehouseId))
            return Forbid();

        var result = await _posting.PostSalesReturnAsync(id, actor);
        if (result.Succeeded)
        {
            var customerRequest = await _db.CustomerReturnRequests
                .SingleOrDefaultAsync(x => x.ReturnDocumentId == id && x.Status == "Approved");
            if (customerRequest != null)
            {
                customerRequest.Status = "Posted";
                customerRequest.UpdatedUtc = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
        }
        SetPostingResult(result, "Sales return");
        return RedirectToAction(nameof(Returns));
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> CreateTransfer()
    {
        await LoadTransferDataAsync();
        return View(new StockTransferEntryViewModel
        {
            SourceWarehouseId = (long)ViewBag.DefaultWarehouseId,
            Lines = Enumerable.Range(0, 8).Select(_ => new StockTransferLineEntryViewModel()).ToList()
        });
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTransfer(StockTransferEntryViewModel model)
    {
        model.Lines ??= new List<StockTransferLineEntryViewModel>();

        var allowed = await AllowedWarehouseIdsAsync();
        if (model.SourceWarehouseId == model.DestinationWarehouseId ||
            !allowed.Contains(model.SourceWarehouseId) ||
            !allowed.Contains(model.DestinationWarehouseId))
        {
            ModelState.AddModelError(nameof(model.DestinationWarehouseId), "Choose two assigned, different warehouses.");
        }

        if (string.IsNullOrWhiteSpace(model.Reason))
            ModelState.AddModelError(nameof(model.Reason), "Reason is required.");

        if (model.Lines.Any(x => x.Quantity < 0))
            ModelState.AddModelError(nameof(model.Lines), "Transfer quantities cannot be negative.");

        var lines = model.Lines.Where(x => x.Quantity > 0).ToList();
        if (lines.Count == 0)
            ModelState.AddModelError(nameof(model.Lines), "Enter at least one positive quantity.");

        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var batches = await _db.ProductBatches
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToDictionaryAsync(x => x.ProductBatchId);

        if (lines.Any(x =>
            !batches.TryGetValue(x.ProductBatchId, out var batch) ||
            batch.WarehouseId != model.SourceWarehouseId ||
            string.IsNullOrWhiteSpace(x.Bucket)))
        {
            ModelState.AddModelError(nameof(model.Lines), "Every source batch must belong to the source warehouse.");
        }

        if (!ModelState.IsValid)
        {
            await LoadTransferDataAsync();
            return View(model);
        }

        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var configuredCurrency = await _db.BusinessSettingses
            .AsNoTracking()
            .Select(x => x.CurrencyCode)
            .FirstOrDefaultAsync();
        var currency = string.IsNullOrWhiteSpace(configuredCurrency) ? "BDT" : configuredCurrency;

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var doc = new Document
            {
                DocumentKind = "StockTransfer",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = currency,
                CreatedByUserId = actor,
                CreatedUtc = DateTime.UtcNow
            };
            _db.Documents.Add(doc);
            await _db.SaveChangesAsync();

            _db.StockChanges.Add(new StockChange
            {
                DocumentId = doc.DocumentId,
                ChangeKind = "Transfer",
                Reason = model.Reason.Trim(),
                WarehouseId = model.SourceWarehouseId,
                DestinationWarehouseId = model.DestinationWarehouseId
            });

            short lineNumber = 1;
            foreach (var entry in lines)
            {
                var batch = batches[entry.ProductBatchId];
                var docLine = new DocumentLine
                {
                    DocumentId = doc.DocumentId,
                    LineNumber = lineNumber++,
                    ProductId = batch.ProductId
                };
                _db.DocumentLines.Add(docLine);
                await _db.SaveChangesAsync();

                var sourceBucket = entry.Bucket.Trim();
                var targetBucket = string.IsNullOrWhiteSpace(entry.DestinationBucket)
                    ? sourceBucket
                    : entry.DestinationBucket.Trim();

                _db.StockChangeLines.Add(new StockChangeLine
                {
                    LineId = docLine.LineId,
                    DocumentId = doc.DocumentId,
                    ProductId = batch.ProductId,
                    ProductBatchId = batch.ProductBatchId,
                    Bucket = sourceBucket,
                    ToBucket = targetBucket,
                    QuantityDelta = entry.Quantity
                });
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = "Transfer draft saved. Stock has not moved.";
            return RedirectToAction(nameof(Transfers));
        }
        catch
        {
            await tx.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The transfer draft could not be saved. Please try again.");
            await LoadTransferDataAsync();
            return View(model);
        }
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Transfers(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        var query = _db.StockChanges.AsNoTracking()
            .Where(x =>
                x.ChangeKind == "Transfer" &&
                x.WarehouseId.HasValue &&
                x.DestinationWarehouseId.HasValue &&
                allowed.Contains(x.WarehouseId.Value) &&
                allowed.Contains(x.DestinationWarehouseId.Value));
        const int pageSize = 15;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var statusCounts = await (
            from transfer in query
            join document in _db.Documents.AsNoTracking() on transfer.DocumentId equals document.DocumentId
            group document by document.Status into statusGroup
            select new { Status = statusGroup.Key, Count = statusGroup.Count() })
            .ToListAsync();
        var draftCount = statusCounts
            .Where(x => string.Equals(x.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            .Sum(x => x.Count);

        var rows = await query.OrderByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.TotalTransfers = totalRows;
        ViewBag.DraftTransferCount = draftCount;
        ViewBag.PostedTransferCount = Math.Max(0, totalRows - draftCount);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(Transfers)
        };
        var ids = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await _db.Documents
            .Where(x => ids.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);
        ViewBag.Warehouses = await _db.Warehouses
            .Where(x => allowed.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Name);

        return View(rows);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager,Storekeeper")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PostTransfer(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var transfer = await _db.StockChanges.FindAsync(id);
        if (transfer?.WarehouseId is not long src || transfer.DestinationWarehouseId is not long dst)
            return NotFound();

        if (!await CanAccessWarehouseAsync(src) || !await CanAccessWarehouseAsync(dst))
            return Forbid();

        var result = await _posting.PostStockTransferAsync(id, actor);
        SetPostingResult(result, "Stock transfer");
        return RedirectToAction(nameof(Transfers));
    }

    [HttpGet]
    [Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Approvals(int page = 1)
    {
        var allowed = await AllowedWarehouseIdsAsync();
        var rows = await _db.StockChanges
            .Where(x => x.ChangeKind != "Transfer")
            .OrderByDescending(x => x.DocumentId)
            .ToListAsync();

        var ids = rows.Select(x => x.DocumentId).ToArray();
        var lines = await _db.StockChangeLines
            .Where(x => ids.Contains(x.DocumentId))
            .ToListAsync();

        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var owners = await _db.ProductBatches
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToDictionaryAsync(x => x.ProductBatchId, x => x.WarehouseId);

        var visible = lines
            .GroupBy(x => x.DocumentId)
            .Where(g => g.All(l => owners.TryGetValue(l.ProductBatchId, out var w) && allowed.Contains(w)))
            .Select(g => g.Key)
            .ToHashSet();

        var visibleRows = rows.Where(x => visible.Contains(x.DocumentId))
            .OrderByDescending(x => x.DocumentId)
            .ToList();
        const int pageSize = 15;
        var totalRows = visibleRows.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        rows = visibleRows.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "InventoryWorkflow",
            Action = nameof(Approvals)
        };
        var docIds = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await _db.Documents
            .Where(x => docIds.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);

        return View(rows);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveAdjustment(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var change = await _db.StockChanges.FindAsync(id);
        var doc = await _db.Documents.FindAsync(id);
        if (change == null || doc == null || doc.DocumentKind != "StockChange" || change.ChangeKind == "Transfer")
            return NotFound();
        if (!User.IsInRole("Owner") && doc.CreatedByUserId == actor)
        {
            TempData["ErrorMessage"] = "Managers cannot approve their own stock adjustments. Ask another Manager or the Owner to review this adjustment.";
            return RedirectToAction(nameof(Approvals));
        }
        if (string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
            !User.IsInRole("Owner"))
            return Forbid();
        if (!doc.Status.Equals("Submitted", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ErrorMessage"] = "Only submitted adjustments can be approved.";
            return RedirectToAction(nameof(Approvals));
        }

        var lines = await _db.StockChangeLines.Where(x => x.DocumentId == id).ToListAsync();
        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var batches = await _db.ProductBatches
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToListAsync();

        var allowed = await AllowedWarehouseIdsAsync();
        if (batches.Count != batchIds.Length || batches.Any(x => !allowed.Contains(x.WarehouseId)))
            return Forbid();

        var result = await _posting.ApproveStockAdjustmentAsync(id, actor);
        SetPostingResult(result, "Stock adjustment");
        return RedirectToAction(nameof(Approvals));
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Manager")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectAdjustment(long id, string reason)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
        {
            TempData["ErrorMessage"] = "A rejection reason from 1 to 1,000 characters is required.";
            return RedirectToAction(nameof(Approvals));
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var document = await _db.Documents
                .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {id}")
                .SingleOrDefaultAsync();
            var change = await _db.StockChanges.SingleOrDefaultAsync(x => x.DocumentId == id);
            if (document != null && !User.IsInRole("Owner") && document.CreatedByUserId == actor)
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "Managers cannot reject their own stock adjustments. Ask another Manager or the Owner to review this adjustment.";
                return RedirectToAction(nameof(Approvals));
            }

            if (document == null || change == null || document.DocumentKind != "StockChange" ||
                (string.Equals(change.ChangeKind, "OpeningStock", StringComparison.OrdinalIgnoreCase) &&
                 !User.IsInRole("Owner")) ||
                !document.Status.Equals("Submitted", StringComparison.OrdinalIgnoreCase))
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "Only a submitted stock adjustment can be rejected.";
                return RedirectToAction(nameof(Approvals));
            }

            var lines = await _db.StockChangeLines.AsNoTracking().Where(x => x.DocumentId == id).ToListAsync();
            var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
            var batches = await _db.ProductBatches.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId)).ToListAsync();
            var allowed = await AllowedWarehouseIdsAsync();
            if (batches.Count != batchIds.Length || batches.Any(x => !allowed.Contains(x.WarehouseId)))
            {
                await transaction.RollbackAsync();
                return Forbid();
            }

            _db.Approvals.Add(new Approval
            {
                DocumentId = id,
                VersionNo = document.CurrentVersionNo,
                Purpose = "StockAdjustment",
                Decision = "Rejected",
                Reason = reason.Trim(),
                ReviewedByUserId = actor,
                ReviewedUtc = DateTime.UtcNow
            });
            document.Status = "Rejected";
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            TempData["SuccessMessage"] = "Stock adjustment rejected. No stock was changed.";
        }
        catch
        {
            await transaction.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "The stock adjustment could not be rejected.";
        }

        return RedirectToAction(nameof(Approvals));
    }

    private async Task LoadReceiptDataAsync(PurchaseOrder po, List<PurchaseOrderLine> lines)
    {
        ViewBag.PurchaseOrder = po;
        ViewBag.Warehouse = await _db.Warehouses.FindAsync(po.WarehouseId);
        ViewBag.OrderLines = lines;

        var productIds = lines.Select(l => l.ProductId).Distinct().ToArray();
        ViewBag.Products = await _db.Products
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);
    }

    private static void SyncReceiptViewLines(
        GoodsReceiptEntryViewModel model,
        List<PurchaseOrderLine> orderLines)
    {
        var postedByLineId = model.Lines
            .GroupBy(x => x.PurchaseOrderLineId)
            .ToDictionary(g => g.Key, g => g.First());

        model.Lines = orderLines.Select(ol =>
            postedByLineId.TryGetValue(ol.LineId, out var existing)
                ? existing
                : new GoodsReceiptLineEntryViewModel { PurchaseOrderLineId = ol.LineId })
            .ToList();
    }

    private async Task<List<ReturnAllocationOptionViewModel>> GetReturnOptionsAsync(long saleId)
    {
        var allocations = await _db.SaleBatchAllocations
            .Where(x => x.SaleId == saleId)
            .ToListAsync();

        var allocationIds = allocations.Select(x => x.AllocationId).ToArray();
        var returned = await (
            from line in _db.SalesReturnLines
            join ret in _db.SalesReturns on line.DocumentId equals ret.DocumentId
            join doc in _db.Documents on ret.DocumentId equals doc.DocumentId
            where ret.OriginalSaleId == saleId &&
                  doc.Status == "Posted" &&
                  allocationIds.Contains(line.OriginalAllocationId)
            group line by line.OriginalAllocationId into g
            select new { Id = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.Id, x => x.Qty);

        var productIds = allocations.Select(x => x.ProductId).Distinct().ToArray();
        var names = await _db.Products
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId, x => x.Name);

        return allocations
            .Select(x => new ReturnAllocationOptionViewModel
            {
                AllocationId = x.AllocationId,
                ProductName = names.GetValueOrDefault(x.ProductId, "Product"),
                ProductBatchId = x.ProductBatchId,
                SoldQuantity = x.Quantity,
                ReturnedQuantity = returned.GetValueOrDefault(x.AllocationId)
            })
            .Where(x => x.RemainingQuantity > 0)
            .ToList();
    }

    private async Task LoadTransferDataAsync()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        if (!User.IsInRole("Owner"))
        {
            var actor = ActorId();
            var assignedIds = actor == Guid.Empty
                ? new HashSet<long>()
                : (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();

            warehouses = warehouses.Where(x => assignedIds.Contains(x.WarehouseId)).ToList();
        }

        ViewBag.Warehouses = warehouses;
        ViewBag.DefaultWarehouseId = warehouses.FirstOrDefault()?.WarehouseId ?? 0;

        var warehouseIds = warehouses.Select(x => x.WarehouseId).ToArray();
        ViewBag.Batches = await _db.ProductBatches
            .Where(x => warehouseIds.Contains(x.WarehouseId))
            .Join(
                _db.Products,
                b => b.ProductId,
                p => p.ProductId,
                (b, p) => new
                {
                    b.ProductBatchId,
                    b.WarehouseId,
                    b.BatchNumber,
                    Product = p.Name
                })
            .ToListAsync();
    }

    private async Task<HashSet<long>> AllowedWarehouseIdsAsync()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return warehouses.Select(x => x.WarehouseId).ToHashSet();

        var actor = ActorId();
        if (actor == Guid.Empty)
            return new HashSet<long>();

        var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
        return warehouses
            .Where(x => assignedIds.Contains(x.WarehouseId))
            .Select(x => x.WarehouseId)
            .ToHashSet();
    }

    private async Task<bool> CanAccessWarehouseAsync(long warehouseId) =>
        (await AllowedWarehouseIdsAsync()).Contains(warehouseId);

    private bool CanAccessSalesDocument(Document document)
    {
        if (!User.IsInRole("Sales Staff"))
            return true;

        var actor = ActorId();
        return actor != Guid.Empty && document.CreatedByUserId == actor;
    }

    private Guid ActorId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static bool IsReceivable(Document doc) =>
        doc.DocumentKind == "PurchaseOrder" &&
        (doc.Status == "Approved" || doc.Status == "PartiallyReceived");

    private void SetPostingResult(InventoryPostingResult result, string label)
    {
        if (result.Succeeded)
        {
            TempData["SuccessMessage"] = result.AlreadyPosted
                ? $"{label} was already posted; no duplicate movement was made."
                : $"{label} posted. Warehouse balances and ledger were updated atomically.";
        }
        else
        {
            TempData["ErrorMessage"] = result.ErrorMessage ?? $"{label} could not be posted.";
        }
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
