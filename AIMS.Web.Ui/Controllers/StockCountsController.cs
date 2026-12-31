using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Storekeeper")]
public sealed class StockCountsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouseFacade;

    public StockCountsController(ApplicationDbContext db, IWarehouseFacade warehouseFacade)
    {
        _db = db;
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, long? warehouseId, int page = 1)
    {
        var allowed = await AccessibleWarehouseIdsAsync();
        if (allowed.Count == 0)
            return Forbid();
        if (warehouseId.HasValue && !allowed.Contains(warehouseId.Value))
            return Forbid();

        var query =
            from change in _db.StockChanges.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on change.DocumentId equals document.DocumentId
            where change.ChangeKind == "CountAdjustment" &&
                  change.WarehouseId.HasValue && allowed.Contains(change.WarehouseId.Value)
            select new { Change = change, Document = document };

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => x.Document.Status == status.Trim());
        if (warehouseId.HasValue)
            query = query.Where(x => x.Change.WarehouseId == warehouseId.Value);

        const int pageSize = 15;
        var totalSessions = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalSessions / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var records = await query.OrderByDescending(x => x.Document.CreatedUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
        var documentIds = records.Select(x => x.Change.DocumentId).ToArray();
        var lineCounts = await _db.StockChangeLines.AsNoTracking()
            .Where(x => documentIds.Contains(x.DocumentId))
            .GroupBy(x => x.DocumentId)
            .Select(g => new { DocumentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DocumentId, x => x.Count);
        var warehouses = await _warehouseFacade.GetWarehousesAsync(includeInactive: true);
        var warehouseNames = warehouses.Where(x => allowed.Contains(x.WarehouseId))
            .ToDictionary(x => x.WarehouseId, x => x.Name);

        var rows = new List<StockCountSessionRowViewModel>();
        foreach (var record in records)
        {
            var id = record.Change.DocumentId;
            var isStale = !record.Document.Status.Equals("Posted", StringComparison.OrdinalIgnoreCase) &&
                          !record.Document.Status.Equals("Reversed", StringComparison.OrdinalIgnoreCase) &&
                          await IsSnapshotStaleAsync(id);
            rows.Add(new StockCountSessionRowViewModel
            {
                DocumentId = id,
                DocumentNo = record.Document.DocumentNo ?? $"CNT-{id}",
                WarehouseId = record.Change.WarehouseId!.Value,
                WarehouseName = warehouseNames.GetValueOrDefault(record.Change.WarehouseId.Value, "Warehouse"),
                Reason = record.Change.Reason,
                LineCount = lineCounts.GetValueOrDefault(id),
                Status = record.Document.Status,
                CreatedUtc = record.Document.CreatedUtc,
                IsStale = isStale
            });
        }

        ViewBag.Warehouses = warehouses.Where(x => allowed.Contains(x.WarehouseId)).OrderBy(x => x.Name).ToList();
        ViewBag.SelectedStatus = status ?? string.Empty;
        ViewBag.SelectedWarehouseId = warehouseId;
        ViewBag.TotalSessions = totalSessions;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalSessions,
            Controller = "StockCounts",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["status"] = status ?? string.Empty,
                ["warehouseId"] = warehouseId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
            }
        };
        return View(rows);
    }

    [HttpGet]
    public IActionResult Create() => RedirectToAction("CreateCount", "Stock");

    [HttpGet]
    public async Task<IActionResult> Details(long id)
    {
        var record = await (
            from change in _db.StockChanges.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on change.DocumentId equals document.DocumentId
            where change.DocumentId == id && change.ChangeKind == "CountAdjustment"
            select new { Change = change, Document = document })
            .SingleOrDefaultAsync();
        if (record == null)
            return NotFound();

        var allowed = await AccessibleWarehouseIdsAsync();
        if (!record.Change.WarehouseId.HasValue || !allowed.Contains(record.Change.WarehouseId.Value))
            return Forbid();

        var lines = await (
            from line in _db.StockChangeLines.AsNoTracking()
            join product in _db.Products.AsNoTracking() on line.ProductId equals product.ProductId
            join batch in _db.ProductBatches.AsNoTracking() on line.ProductBatchId equals batch.ProductBatchId
            where line.DocumentId == id
            orderby line.LineId
            select new
            {
                Line = line,
                ProductName = product.Name,
                BatchNumber = batch.BatchNumber ?? (batch.IsUnbatched ? "Unbatched" : "—"),
                batch.WarehouseId
            }).ToListAsync();

        if (lines.Any(x => !allowed.Contains(x.WarehouseId)))
            return Forbid();

        var batchIds = lines.Select(x => x.Line.ProductBatchId).Distinct().ToArray();
        var balances = await _db.StockBalances.AsNoTracking()
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToListAsync();
        var productIds = lines.Select(x => x.Line.ProductId).Distinct().ToArray();
        var warehouseId = record.Change.WarehouseId.Value;
        var productBalances = await _db.ProductStockBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && productIds.Contains(x.ProductId))
            .ToListAsync();

        var lineModels = lines.Select(x =>
        {
            var bucket = balances.SingleOrDefault(b =>
                b.ProductBatchId == x.Line.ProductBatchId && b.Bucket == x.Line.Bucket);
            var productBalance = productBalances.SingleOrDefault(b => b.ProductId == x.Line.ProductId);
            return new StockCountSessionLineViewModel
            {
                ProductId = x.Line.ProductId,
                ProductName = x.ProductName,
                ProductBatchId = x.Line.ProductBatchId,
                BatchNumber = x.BatchNumber,
                Bucket = x.Line.Bucket,
                ExpectedQuantity = x.Line.ExpectedQuantity ?? 0m,
                CountedQuantity = x.Line.CountedQuantity ?? ((x.Line.ExpectedQuantity ?? 0m) + x.Line.QuantityDelta),
                CapturedProductMovementVersion = x.Line.CapturedProductMovementVersion ?? 0,
                CurrentProductMovementVersion = productBalance?.MovementVersion ?? 0,
                CapturedBucketMovementVersion = x.Line.CapturedBucketMovementVersion ?? 0,
                CurrentBucketMovementVersion = bucket?.MovementVersion ?? 0,
                CurrentQuantity = bucket?.Quantity ?? 0m
            };
        }).ToList();

        var isPosted = record.Document.Status.Equals("Posted", StringComparison.OrdinalIgnoreCase) ||
                       record.Document.Status.Equals("Reversed", StringComparison.OrdinalIgnoreCase);
        return View(new StockCountSessionDetailsViewModel
        {
            DocumentId = id,
            DocumentNo = record.Document.DocumentNo ?? $"CNT-{id}",
            WarehouseName = (await _warehouseFacade.GetWarehouseByIdAsync(warehouseId))?.Name ?? "Warehouse",
            Reason = record.Change.Reason,
            EvidenceReference = record.Change.EvidenceReference,
            Status = record.Document.Status,
            VersionNo = record.Document.CurrentVersionNo,
            CreatedUtc = record.Document.CreatedUtc,
            IsStale = !isPosted && lineModels.Any(x => x.IsStale),
            Lines = lineModels
        });
    }

    private async Task<bool> IsSnapshotStaleAsync(long documentId)
    {
        var lines = await _db.StockChangeLines.AsNoTracking()
            .Where(x => x.DocumentId == documentId)
            .ToListAsync();
        if (lines.Count == 0)
            return false;

        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var balances = await _db.StockBalances.AsNoTracking()
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToListAsync();
        var batchRows = await _db.ProductBatches.AsNoTracking()
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToListAsync();
        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var warehouseIds = batchRows.Select(x => x.WarehouseId).Distinct().ToArray();
        var productBalances = await _db.ProductStockBalances.AsNoTracking()
            .Where(x => warehouseIds.Contains(x.WarehouseId) && productIds.Contains(x.ProductId))
            .ToListAsync();

        foreach (var line in lines)
        {
            var batch = batchRows.SingleOrDefault(x => x.ProductBatchId == line.ProductBatchId);
            if (batch == null)
                return true;
            var bucket = balances.SingleOrDefault(x =>
                x.ProductBatchId == line.ProductBatchId && x.Bucket == line.Bucket);
            var productBalance = productBalances.SingleOrDefault(x =>
                x.WarehouseId == batch.WarehouseId && x.ProductId == line.ProductId);

            if ((line.CapturedProductMovementVersion ?? 0) != (productBalance?.MovementVersion ?? 0) ||
                (line.CapturedBucketMovementVersion ?? 0) != (bucket?.MovementVersion ?? 0) ||
                (line.ExpectedQuantity ?? 0m) != (bucket?.Quantity ?? 0m))
                return true;
        }
        return false;
    }

    private async Task<HashSet<long>> AccessibleWarehouseIdsAsync()
    {
        if (User.IsInRole("Owner"))
            return (await _warehouseFacade.GetWarehousesAsync(includeInactive: true))
                .Select(x => x.WarehouseId).ToHashSet();
        var actor = Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id : Guid.Empty;
        if (actor == Guid.Empty)
            return new HashSet<long>();
        return (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
    }
}
