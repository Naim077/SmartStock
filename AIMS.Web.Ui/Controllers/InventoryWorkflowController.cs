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
    private readonly ApplicationDbContext db;
    private readonly IWarehouseFacade warehouseFacade;
    private readonly IInventoryPostingService posting;
    public InventoryWorkflowController(ApplicationDbContext db, IWarehouseFacade warehouseFacade, IInventoryPostingService posting)
    { this.db = db; this.warehouseFacade = warehouseFacade; this.posting = posting; }

    [HttpGet] public IActionResult Index() => View();

    [HttpGet]
    public async Task<IActionResult> PurchaseOrders()
    {
        var allowed = await AllowedAsync();
        var rows = await db.PurchaseOrders.Where(x => allowed.Contains(x.WarehouseId)).OrderByDescending(x => x.DocumentId).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray();
        ViewBag.Documents = await db.Documents.Where(x => ids.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId);
        ViewBag.WarehouseNames = await db.Warehouses.Where(x => allowed.Contains(x.WarehouseId)).ToDictionaryAsync(x => x.WarehouseId, x => x.Name);
        return View(rows);
    }

    [HttpPost, Authorize(Roles = "Owner,Manager"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ApprovePurchaseOrder(long id)
    {
        var actor = Actor(); if (actor == Guid.Empty) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var po = await db.PurchaseOrders.FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}").SingleOrDefaultAsync();
        var doc = await db.Documents.FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}").SingleOrDefaultAsync();
        if (po == null || doc == null || doc.DocumentKind != "PurchaseOrder") { await tx.RollbackAsync(); return NotFound(); }
        if (!await CanAccess(po.WarehouseId)) { await tx.RollbackAsync(); return Forbid(); }
        if (doc.Status != "Draft" || !await db.PurchaseOrderLines.AnyAsync(x => x.DocumentId == id))
        { await tx.RollbackAsync(); TempData["ErrorMessage"] = "Only a non-empty draft purchase order can be approved."; return RedirectToAction(nameof(PurchaseOrders)); }
        var payload = JsonSerializer.Serialize(new { doc.DocumentId, doc.DocumentKind, doc.CurrentVersionNo, PurchaseOrder = po });
        if (!await db.DocumentVersions.AnyAsync(x => x.DocumentId == id && x.VersionNo == doc.CurrentVersionNo))
            db.DocumentVersions.Add(new DocumentVersion { DocumentId = id, VersionNo = doc.CurrentVersionNo, PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)), SnapshotJson = payload, CapturedByUserId = actor, CapturedUtc = DateTime.UtcNow });
        db.Approvals.Add(new Approval { DocumentId = id, VersionNo = doc.CurrentVersionNo, Purpose = "PurchaseOrder", Decision = "Approved", Reason = "Approved for goods receiving.", ReviewedByUserId = actor, ReviewedUtc = DateTime.UtcNow });
        po.ApprovedUtc = DateTime.UtcNow; doc.Status = "Approved"; await db.SaveChangesAsync(); await tx.CommitAsync();
        TempData["SuccessMessage"] = "Purchase order approved."; return RedirectToAction(nameof(PurchaseOrders));
    }

    [HttpGet, Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Receive(long id)
    {
        var po = await db.PurchaseOrders.FindAsync(id); var doc = await db.Documents.FindAsync(id);
        if (po == null || doc == null || !Receivable(doc)) return NotFound(); if (!await CanAccess(po.WarehouseId)) return Forbid();
        var lines = await db.PurchaseOrderLines.Where(x => x.DocumentId == id).OrderBy(x => x.LineId).ToListAsync();
        await LoadReceiptData(po, doc, lines);
        return View(new GoodsReceiptEntryViewModel { PurchaseOrderId = id, Lines = lines.Select(x => new GoodsReceiptLineEntryViewModel { PurchaseOrderLineId = x.LineId }).ToList() });
    }

    [HttpPost, Authorize(Roles = "Owner,Manager,Storekeeper"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReceipt(GoodsReceiptEntryViewModel m)
    {
        var po = await db.PurchaseOrders.FindAsync(m.PurchaseOrderId); var pdoc = await db.Documents.FindAsync(m.PurchaseOrderId);
        if (po == null || pdoc == null || !Receivable(pdoc)) return NotFound(); if (!await CanAccess(po.WarehouseId)) return Forbid();
        var orderLines = await db.PurchaseOrderLines.Where(x => x.DocumentId == po.DocumentId).ToListAsync();
        var map = orderLines.ToDictionary(x => x.LineId); var lines = (m.Lines ?? new()).Where(x => x.Quantity > 0).ToList();
        if (lines.Count == 0) ModelState.AddModelError(nameof(m.Lines), "Enter at least one positive quantity.");
        if (lines.Select(x => x.PurchaseOrderLineId).Distinct().Count() != lines.Count) ModelState.AddModelError(nameof(m.Lines), "Each PO line may appear once.");
        foreach (var l in lines)
        {
            if (!map.TryGetValue(l.PurchaseOrderLineId, out var pol)) { ModelState.AddModelError(nameof(m.Lines), "A line is not part of this PO."); continue; }
            var product = await db.Products.FindAsync(pol.ProductId);
            if (product?.ExpiryTracked == true && (string.IsNullOrWhiteSpace(l.BatchNumber) || !l.ExpiryDate.HasValue))
                ModelState.AddModelError(nameof(m.Lines), $"Batch number and expiry date are required for {pol.ProductNameSnapshot}.");
        }
        if (!ModelState.IsValid) { await LoadReceiptData(po, pdoc, orderLines); return View("Receive", m); }
        var actor = Actor(); if (actor == Guid.Empty) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var locked = await db.PurchaseOrderLines.FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrderLine] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={po.DocumentId}").ToListAsync();
        var lockedMap = locked.ToDictionary(x => x.LineId);
        if (lines.Any(x => !lockedMap.TryGetValue(x.PurchaseOrderLineId, out var l) || x.Quantity > l.OrderedQuantity - l.ClosedQuantity - l.NetReceivedQuantity))
        { await tx.RollbackAsync(); TempData["ErrorMessage"] = "Receipt quantity exceeds the remaining PO quantity."; return RedirectToAction(nameof(PurchaseOrders)); }
        var doc = new Document { DocumentKind = "GoodsReceipt", Status = "Draft", CurrentVersionNo = 1, CurrencyCode = pdoc.CurrencyCode, CreatedByUserId = actor, CreatedUtc = DateTime.UtcNow };
        db.Documents.Add(doc); await db.SaveChangesAsync();
        db.GoodsReceipts.Add(new GoodsReceipt { DocumentId = doc.DocumentId, PurchaseOrderId = po.DocumentId, SupplierDeliveryReference = string.IsNullOrWhiteSpace(m.SupplierDeliveryReference) ? null : m.SupplierDeliveryReference.Trim() });
        short n = 1;
        foreach (var x in lines)
        {
            var pol = lockedMap[x.PurchaseOrderLineId]; var product = await db.Products.FindAsync(pol.ProductId);
            if (product == null) { await tx.RollbackAsync(); return BadRequest("Purchase product no longer exists."); }
            var batch = new ProductBatch
            {
                ProductId = product.ProductId,
                WarehouseId = po.WarehouseId,
                IsUnbatched = !product.ExpiryTracked,
                BatchNumber = product.ExpiryTracked ? x.BatchNumber!.Trim() : null,
                NormalizedBatchNumber = product.ExpiryTracked ? x.BatchNumber!.Trim().ToUpperInvariant() : null,
                ExpiryDate = product.ExpiryTracked ? x.ExpiryDate!.Value.Date : null
            };
            db.ProductBatches.Add(batch);
            var dl = new DocumentLine { DocumentId = doc.DocumentId, LineNumber = n++, ProductId = product.ProductId }; db.DocumentLines.Add(dl); await db.SaveChangesAsync();
            db.GoodsReceiptLines.Add(new GoodsReceiptLine
            {
                LineId = dl.LineId,
                DocumentId = doc.DocumentId,
                ProductId = product.ProductId,
                PurchaseOrderId = po.DocumentId,
                PurchaseOrderLineId = pol.LineId,
                ProductBatchId = batch.ProductBatchId,
                Bucket = "Available",
                Quantity = x.Quantity,
                UnitCost = pol.UnitCost
            });
        }
        await db.SaveChangesAsync(); await tx.CommitAsync(); TempData["SuccessMessage"] = "Goods receipt draft saved. Stock changes only when posted."; return RedirectToAction(nameof(Receipts));
    }

    [HttpGet, Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Receipts()
    {
        var allowed = await AllowedAsync();
        var rows = await (from r in db.GoodsReceipts join po in db.PurchaseOrders on r.PurchaseOrderId equals po.DocumentId where allowed.Contains(po.WarehouseId) orderby r.DocumentId descending select r).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray(); ViewBag.Documents = await db.Documents.Where(x => ids.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId); return View(rows);
    }
    [HttpPost, Authorize(Roles = "Owner,Manager,Storekeeper"), ValidateAntiForgeryToken]
    public async Task<IActionResult> PostReceipt(long id)
    {
        var r = await db.GoodsReceipts.FindAsync(id); var po = r == null ? null : await db.PurchaseOrders.FindAsync(r.PurchaseOrderId);
        if (r == null || po == null) return NotFound(); if (!await CanAccess(po.WarehouseId)) return Forbid();
        var result = await posting.PostGoodsReceiptAsync(id, Actor()); SetResult(result, "Goods receipt"); return RedirectToAction(nameof(Receipts));
    }

    [HttpGet, Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Sales()
    {
        var allowed = await AllowedAsync(); var rows = await db.Sales.Where(x => allowed.Contains(x.WarehouseId)).OrderByDescending(x => x.DocumentId).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray(); ViewBag.Documents = await db.Documents.Where(x => ids.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId);
        ViewBag.WarehouseNames = await db.Warehouses.Where(x => allowed.Contains(x.WarehouseId)).ToDictionaryAsync(x => x.WarehouseId, x => x.Name); return View(rows);
    }
    [HttpPost, Authorize(Roles = "Owner,Manager,Sales Staff"), ValidateAntiForgeryToken]
    public async Task<IActionResult> FulfillSale(long id)
    {
        var sale = await db.Sales.FindAsync(id); if (sale == null) return NotFound(); if (!await CanAccess(sale.WarehouseId)) return Forbid();
        var result = await posting.PostSaleAsync(id, Actor()); SetResult(result, "Sale fulfillment"); return RedirectToAction(nameof(Sales));
    }
    [HttpGet, Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Return(long id)
    {
        var sale = await db.Sales.FindAsync(id); var doc = await db.Documents.FindAsync(id);
        if (sale == null || doc == null || doc.Status != "Posted") return NotFound(); if (!await CanAccess(sale.WarehouseId)) return Forbid();
        var options = await ReturnOptions(id); ViewBag.Allocations = options; return View(new ReturnEntryViewModel { OriginalSaleId = id, Lines = options.Select(x => new ReturnLineEntryViewModel { OriginalAllocationId = x.AllocationId }).ToList() });
    }
    [HttpPost, Authorize(Roles = "Owner,Manager,Sales Staff"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReturn(ReturnEntryViewModel m)
    {
        var sale = await db.Sales.FindAsync(m.OriginalSaleId); var sdoc = await db.Documents.FindAsync(m.OriginalSaleId);
        if (sale == null || sdoc == null || sdoc.Status != "Posted") return NotFound(); if (!await CanAccess(sale.WarehouseId)) return Forbid();
        var entries = (m.Lines ?? new()).Where(x => x.Quantity > 0).ToList();
        if (entries.Count == 0 || entries.Select(x => x.OriginalAllocationId).Distinct().Count() != entries.Count) ModelState.AddModelError(nameof(m.Lines), "Choose at least one unique allocation with a positive quantity.");
        if (entries.Any(x => x.Disposition != "Restock" && x.Disposition != "Damaged")) ModelState.AddModelError(nameof(m.Lines), "Choose Restock or Damaged.");
        if (!ModelState.IsValid) { ViewBag.Allocations = await ReturnOptions(m.OriginalSaleId); return View("Return", m); }
        var actor = Actor(); if (actor == Guid.Empty) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        _ = await db.Sales.FromSqlInterpolated($"SELECT * FROM [ss].[Sale] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={sale.DocumentId}").SingleAsync();
        var aids = entries.Select(x => x.OriginalAllocationId).ToArray();
        var allocations = await db.SaleBatchAllocations.Where(x => aids.Contains(x.AllocationId) && x.SaleId == sale.DocumentId).ToDictionaryAsync(x => x.AllocationId);
        var returned = await (from l in db.SalesReturnLines
                              join r in db.SalesReturns on l.DocumentId equals r.DocumentId
                              join d in db.Documents on r.DocumentId equals d.DocumentId
                              where r.OriginalSaleId == sale.DocumentId && d.Status == "Posted" && aids.Contains(l.OriginalAllocationId)
                              group l by l.OriginalAllocationId into g
                              select new { Id = g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Qty);
        var saleLines = await db.SaleLines.Where(x => x.DocumentId == sale.DocumentId).ToDictionaryAsync(x => x.LineId);
        if (allocations.Count != entries.Count || entries.Any(x => !allocations.TryGetValue(x.OriginalAllocationId, out var allocation) || x.Quantity > allocation.Quantity - returned.GetValueOrDefault(x.OriginalAllocationId)))
        { await tx.RollbackAsync(); TempData["ErrorMessage"] = "Return quantities must be within the unreturned quantity of the original sale allocations."; return RedirectToAction(nameof(Sales)); }
        var doc = new Document { DocumentKind = "SalesReturn", Status = "Draft", CurrentVersionNo = 1, CurrencyCode = sdoc.CurrencyCode, CreatedByUserId = actor, CreatedUtc = DateTime.UtcNow };
        db.Documents.Add(doc); await db.SaveChangesAsync(); db.SalesReturns.Add(new SalesReturn { DocumentId = doc.DocumentId, OriginalSaleId = sale.DocumentId, ReturnMode = "Stock", Reason = m.Reason.Trim() });
        short n = 1;
        foreach (var x in entries)
        {
            var a = allocations[x.OriginalAllocationId]; if (!saleLines.TryGetValue(a.SaleLineId, out var sl)) { await tx.RollbackAsync(); return BadRequest("Original sale line missing."); }
            var dl = new DocumentLine { DocumentId = doc.DocumentId, LineNumber = n++, ProductId = a.ProductId }; db.DocumentLines.Add(dl); await db.SaveChangesAsync();
            db.SalesReturnLines.Add(new SalesReturnLine
            {
                LineId = dl.LineId,
                DocumentId = doc.DocumentId,
                ProductId = a.ProductId,
                OriginalSaleId = sale.DocumentId,
                OriginalAllocationId = a.AllocationId,
                Quantity = x.Quantity,
                Disposition = x.Disposition,
                CreditAmount = sl.Quantity > 0 ? Money(sl.NetAmount / sl.Quantity * x.Quantity) : 0,
                RestockValue = Money(a.InventoryValue / a.Quantity * x.Quantity)
            });
        }
        await db.SaveChangesAsync(); await tx.CommitAsync(); TempData["SuccessMessage"] = "Return saved as a draft. It restores stock only after posting."; return RedirectToAction(nameof(Returns));
    }
    [HttpGet, Authorize(Roles = "Owner,Manager,Sales Staff")]
    public async Task<IActionResult> Returns()
    {
        var allowed = await AllowedAsync(); var saleIds = await db.Sales.Where(x => allowed.Contains(x.WarehouseId)).Select(x => x.DocumentId).ToArrayAsync();
        var rows = await db.SalesReturns.Where(x => saleIds.Contains(x.OriginalSaleId)).OrderByDescending(x => x.DocumentId).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray(); ViewBag.Documents = await db.Documents.Where(x => ids.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId); return View(rows);
    }
    [HttpPost, Authorize(Roles = "Owner,Manager,Sales Staff"), ValidateAntiForgeryToken]
    public async Task<IActionResult> PostReturn(long id)
    {
        var r = await db.SalesReturns.FindAsync(id); var sale = r == null ? null : await db.Sales.FindAsync(r.OriginalSaleId); if (r == null || sale == null) return NotFound();
        if (!await CanAccess(sale.WarehouseId)) return Forbid(); var result = await posting.PostSalesReturnAsync(id, Actor()); SetResult(result, "Sales return"); return RedirectToAction(nameof(Returns));
    }

    [HttpGet, Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> CreateTransfer()
    { await LoadTransferData(); return View(new StockTransferEntryViewModel { SourceWarehouseId = (long)ViewBag.DefaultWarehouseId, Lines = Enumerable.Range(0, 8).Select(_ => new StockTransferLineEntryViewModel()).ToList() }); }
    [HttpPost, Authorize(Roles = "Owner,Manager,Storekeeper"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTransfer(StockTransferEntryViewModel m)
    {
        var allowed = await AllowedAsync(); if (m.SourceWarehouseId == m.DestinationWarehouseId || !allowed.Contains(m.SourceWarehouseId) || !allowed.Contains(m.DestinationWarehouseId)) ModelState.AddModelError(nameof(m.DestinationWarehouseId), "Choose two assigned, different warehouses.");
        var lines = (m.Lines ?? new()).Where(x => x.Quantity > 0).ToList(); if (lines.Count == 0) ModelState.AddModelError(nameof(m.Lines), "Enter at least one positive quantity.");
        var ids = lines.Select(x => x.ProductBatchId).Distinct().ToArray(); var batches = await db.ProductBatches.Where(x => ids.Contains(x.ProductBatchId)).ToDictionaryAsync(x => x.ProductBatchId);
        if (lines.Any(x => !batches.TryGetValue(x.ProductBatchId, out var b) || b.WarehouseId != m.SourceWarehouseId || string.IsNullOrWhiteSpace(x.Bucket))) ModelState.AddModelError(nameof(m.Lines), "Every source batch must belong to the source warehouse.");
        if (!ModelState.IsValid) { await LoadTransferData(); return View(m); }
        var actor = Actor(); if (actor == Guid.Empty) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var doc = new Document { DocumentKind = "StockTransfer", Status = "Draft", CurrentVersionNo = 1, CurrencyCode = "BDT", CreatedByUserId = actor, CreatedUtc = DateTime.UtcNow }; db.Documents.Add(doc); await db.SaveChangesAsync();
        db.StockChanges.Add(new StockChange { DocumentId = doc.DocumentId, ChangeKind = "Transfer", Reason = m.Reason.Trim(), WarehouseId = m.SourceWarehouseId, DestinationWarehouseId = m.DestinationWarehouseId });
        short n = 1; foreach (var x in lines)
        {
            var b = batches[x.ProductBatchId]; var dl = new DocumentLine { DocumentId = doc.DocumentId, LineNumber = n++, ProductId = b.ProductId }; db.DocumentLines.Add(dl); await db.SaveChangesAsync();
            db.StockChangeLines.Add(new StockChangeLine { LineId = dl.LineId, DocumentId = doc.DocumentId, ProductId = b.ProductId, ProductBatchId = b.ProductBatchId, Bucket = x.Bucket.Trim(), ToBucket = string.IsNullOrWhiteSpace(x.DestinationBucket) ? x.Bucket.Trim() : x.DestinationBucket.Trim(), QuantityDelta = x.Quantity });
        }
        await db.SaveChangesAsync(); await tx.CommitAsync(); TempData["SuccessMessage"] = "Transfer draft saved. Stock has not moved."; return RedirectToAction(nameof(Transfers));
    }
    [HttpGet, Authorize(Roles = "Owner,Manager,Storekeeper")]
    public async Task<IActionResult> Transfers()
    {
        var allowed = await AllowedAsync(); var rows = await db.StockChanges.Where(x => x.ChangeKind == "Transfer" && x.WarehouseId.HasValue && x.DestinationWarehouseId.HasValue && allowed.Contains(x.WarehouseId.Value) && allowed.Contains(x.DestinationWarehouseId.Value)).OrderByDescending(x => x.DocumentId).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray(); ViewBag.Documents = await db.Documents.Where(x => ids.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId);
        ViewBag.Warehouses = await db.Warehouses.Where(x => allowed.Contains(x.WarehouseId)).ToDictionaryAsync(x => x.WarehouseId, x => x.Name); return View(rows);
    }
    [HttpPost, Authorize(Roles = "Owner,Manager,Storekeeper"), ValidateAntiForgeryToken]
    public async Task<IActionResult> PostTransfer(long id)
    {
        var t = await db.StockChanges.FindAsync(id); if (t?.WarehouseId is not long src || t.DestinationWarehouseId is not long dst) return NotFound();
        if (!await CanAccess(src) || !await CanAccess(dst)) return Forbid(); var result = await posting.PostStockTransferAsync(id, Actor()); SetResult(result, "Stock transfer"); return RedirectToAction(nameof(Transfers));
    }

    [HttpGet, Authorize(Roles = "Owner,Manager")]
    public async Task<IActionResult> Approvals()
    {
        var allowed = await AllowedAsync(); var rows = await db.StockChanges.Where(x => x.ChangeKind != "Transfer").OrderByDescending(x => x.DocumentId).ToListAsync();
        var ids = rows.Select(x => x.DocumentId).ToArray(); var lines = await db.StockChangeLines.Where(x => ids.Contains(x.DocumentId)).ToListAsync();
        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray(); var owners = await db.ProductBatches.Where(x => batchIds.Contains(x.ProductBatchId)).ToDictionaryAsync(x => x.ProductBatchId, x => x.WarehouseId);
        var visible = lines.GroupBy(x => x.DocumentId).Where(g => g.All(l => owners.TryGetValue(l.ProductBatchId, out var w) && allowed.Contains(w))).Select(g => g.Key).ToHashSet();
        rows = rows.Where(x => visible.Contains(x.DocumentId)).ToList(); var docIds = rows.Select(x => x.DocumentId).ToArray(); ViewBag.Documents = await db.Documents.Where(x => docIds.Contains(x.DocumentId)).ToDictionaryAsync(x => x.DocumentId); return View(rows);
    }
    [HttpPost, Authorize(Roles = "Owner,Manager"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveAdjustment(long id)
    {
        var ch = await db.StockChanges.FindAsync(id); var doc = await db.Documents.FindAsync(id); if (ch == null || doc == null || doc.DocumentKind != "StockChange" || ch.ChangeKind == "Transfer") return NotFound();
        var lines = await db.StockChangeLines.Where(x => x.DocumentId == id).ToListAsync(); var ids = lines.Select(x => x.ProductBatchId).Distinct().ToArray(); var batches = await db.ProductBatches.Where(x => ids.Contains(x.ProductBatchId)).ToListAsync();
        var allowed = await AllowedAsync(); if (batches.Count != ids.Length || batches.Any(x => !allowed.Contains(x.WarehouseId))) return Forbid();
        var result = await posting.ApproveStockAdjustmentAsync(id, Actor()); SetResult(result, "Stock adjustment"); return RedirectToAction(nameof(Approvals));
    }

    private async Task LoadReceiptData(PurchaseOrder po, Document doc, List<PurchaseOrderLine> lines)
    { ViewBag.PurchaseOrder = po; ViewBag.Warehouse = await db.Warehouses.FindAsync(po.WarehouseId); ViewBag.OrderLines = lines; ViewBag.Products = await db.Products.Where(x => lines.Select(l => l.ProductId).Contains(x.ProductId)).ToDictionaryAsync(x => x.ProductId); }
    private async Task<List<ReturnAllocationOptionViewModel>> ReturnOptions(long saleId)
    {
        var a = await db.SaleBatchAllocations.Where(x => x.SaleId == saleId).ToListAsync(); var ids = a.Select(x => x.AllocationId).ToArray();
        var returned = await (from l in db.SalesReturnLines
                              join r in db.SalesReturns on l.DocumentId equals r.DocumentId
                              join d in db.Documents on r.DocumentId equals d.DocumentId
                              where r.OriginalSaleId == saleId && d.Status == "Posted" && ids.Contains(l.OriginalAllocationId)
                              group l by l.OriginalAllocationId into g
                              select new { Id = g.Key, Qty = g.Sum(x => x.Quantity) }).ToDictionaryAsync(x => x.Id, x => x.Qty);
        var productIds = a.Select(x => x.ProductId).Distinct().ToArray(); var names = await db.Products.Where(x => productIds.Contains(x.ProductId)).ToDictionaryAsync(x => x.ProductId, x => x.Name);
        return a.Select(x => new ReturnAllocationOptionViewModel { AllocationId = x.AllocationId, ProductName = names.GetValueOrDefault(x.ProductId, "Product"), ProductBatchId = x.ProductBatchId, SoldQuantity = x.Quantity, ReturnedQuantity = returned.GetValueOrDefault(x.AllocationId) }).Where(x => x.RemainingQuantity > 0).ToList();
    }
    private async Task LoadTransferData()
    {
        var ws = await warehouseFacade.GetWarehousesAsync(); if (!User.IsInRole("Owner")) { var actor = Actor(); var ids = (await warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet(); ws = ws.Where(x => ids.Contains(x.WarehouseId)).ToList(); }
        ViewBag.Warehouses = ws; ViewBag.DefaultWarehouseId = ws.FirstOrDefault()?.WarehouseId ?? 0; var wids = ws.Select(x => x.WarehouseId).ToArray();
        ViewBag.Batches = await db.ProductBatches.Where(x => wids.Contains(x.WarehouseId)).Join(db.Products, b => b.ProductId, p => p.ProductId, (b, p) => new { b.ProductBatchId, b.WarehouseId, b.BatchNumber, Product = p.Name }).ToListAsync();
    }
    private async Task<HashSet<long>> AllowedAsync()
    { var ws = await warehouseFacade.GetWarehousesAsync(); if (User.IsInRole("Owner")) return ws.Select(x => x.WarehouseId).ToHashSet(); var actor = Actor(); var ids = (await warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet(); return ws.Where(x => ids.Contains(x.WarehouseId)).Select(x => x.WarehouseId).ToHashSet(); }
    private async Task<bool> CanAccess(long warehouseId) => (await AllowedAsync()).Contains(warehouseId);
    private Guid Actor() => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
    private static bool Receivable(Document d) => d.DocumentKind == "PurchaseOrder" && (d.Status == "Approved" || d.Status == "PartiallyReceived");
    private void SetResult(InventoryPostingResult r, string label) { if (r.Succeeded) TempData["SuccessMessage"] = r.AlreadyPosted ? $"{label} was already posted; no duplicate movement was made." : $"{label} posted. Warehouse balances and ledger were updated atomically."; else TempData["ErrorMessage"] = r.ErrorMessage ?? $"{label} could not be posted."; }
    private static decimal Money(decimal x) => decimal.Round(x, 2, MidpointRounding.AwayFromZero);
}
