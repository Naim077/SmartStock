using System.Data;
using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public sealed class CustomerReturnRequestsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouses;

    public CustomerReturnRequestsController(ApplicationDbContext db, IWarehouseFacade warehouses)
    {
        _db = db;
        _warehouses = warehouses;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, int page = 1)
    {
        status = string.IsNullOrWhiteSpace(status) ? "Submitted" : status;
        var isOwner = User.IsInRole("Owner");
        var allowedWarehouseIds = isOwner
            ? new HashSet<long>()
            : await GetAccessibleWarehouseIdsAsync();
        const int pageSize = 10;
        var requestQuery =
            from request in _db.CustomerReturnRequests.AsNoTracking()
            join customer in _db.Customers.AsNoTracking() on request.CustomerId equals customer.CustomerId
            join sale in _db.Sales.AsNoTracking() on request.OriginalSaleId equals sale.DocumentId
            join invoice in _db.Documents.AsNoTracking() on sale.DocumentId equals invoice.DocumentId
            where (isOwner || allowedWarehouseIds.Contains(sale.WarehouseId)) &&
                  (string.IsNullOrWhiteSpace(status) || status == "All" || request.Status == status)
            select new
            {
                Request = request,
                CustomerName = customer.Name,
                InvoiceNumber = invoice.DocumentNo
            };

        var totalRequests = await requestQuery.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRequests / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var requests = await requestQuery
            .OrderByDescending(x => x.Request.CreatedUtc)
            .ThenByDescending(x => x.Request.CustomerReturnRequestId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRequests,
            Controller = "CustomerReturnRequests",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string> { ["status"] = status ?? "Submitted" }
        };

        var ids = requests.Select(x => x.Request.CustomerReturnRequestId).ToArray();
        var lines = await _db.CustomerReturnRequestLines.AsNoTracking()
            .Where(x => ids.Contains(x.CustomerReturnRequestId))
            .OrderBy(x => x.CustomerReturnRequestLineId)
            .ToListAsync();

        ViewBag.SelectedStatus = status ?? "Submitted";
        return View(requests.Select(row => new CustomerReturnRequestReviewViewModel
        {
            RequestId = row.Request.CustomerReturnRequestId,
            SaleId = row.Request.OriginalSaleId,
            InvoiceNumber = string.IsNullOrWhiteSpace(row.InvoiceNumber)
                ? "INV-" + row.Request.OriginalSaleId : row.InvoiceNumber,
            CustomerName = row.CustomerName,
            Reason = row.Request.Reason,
            Status = row.Request.Status,
            RejectionReason = row.Request.RejectionReason,
            ReturnDocumentId = row.Request.ReturnDocumentId,
            CreatedUtc = row.Request.CreatedUtc,
            Lines = lines.Where(x => x.CustomerReturnRequestId == row.Request.CustomerReturnRequestId)
                .Select(x => new CustomerReturnRequestReviewLineViewModel
                {
                    ProductName = x.ProductNameSnapshot,
                    Unit = x.UnitSnapshot,
                    Quantity = x.Quantity
                }).ToList()
        }).ToList());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(long id)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var request = await _db.CustomerReturnRequests.FromSqlInterpolated(
                $"SELECT * FROM [ss].[CustomerReturnRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerReturnRequestId] = {id}")
                .SingleOrDefaultAsync();
            if (request == null)
            {
                await tx.RollbackAsync();
                return NotFound();
            }
            if (request.Status != "Submitted")
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Only a Submitted return request can be approved.";
                return RedirectToAction(nameof(Index));
            }

            var sale = await _db.Sales.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {request.OriginalSaleId}")
                .SingleOrDefaultAsync();
            var saleDocument = sale == null ? null : await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {request.OriginalSaleId}")
                .SingleOrDefaultAsync();

            if (sale == null || saleDocument == null || saleDocument.Status != "Posted")
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "The original invoice is no longer posted.";
                return RedirectToAction(nameof(Index));
            }

            if (!await CanAccessWarehouseAsync(sale.WarehouseId))
            {
                await tx.RollbackAsync();
                return Forbid();
            }

            var requestLines = await _db.CustomerReturnRequestLines
                .Where(x => x.CustomerReturnRequestId == id)
                .OrderBy(x => x.CustomerReturnRequestLineId)
                .ToListAsync();
            if (requestLines.Count == 0 || requestLines.Count > 100)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "The request does not contain a valid number of return lines.";
                return RedirectToAction(nameof(Index));
            }

            var saleLines = await _db.SaleLines
                .Where(x => x.DocumentId == sale.DocumentId)
                .ToDictionaryAsync(x => x.LineId);
            var allocations = await _db.SaleBatchAllocations
                .Where(x => x.SaleId == sale.DocumentId)
                .OrderBy(x => x.AllocationId)
                .ToListAsync();
            var allocationIds = allocations.Select(x => x.AllocationId).ToArray();

            var returnedByAllocation = await (
                from returnLine in _db.SalesReturnLines
                join salesReturn in _db.SalesReturns on returnLine.DocumentId equals salesReturn.DocumentId
                join existingReturnDocument in _db.Documents on salesReturn.DocumentId equals existingReturnDocument.DocumentId
                where salesReturn.OriginalSaleId == sale.DocumentId &&
                      allocationIds.Contains(returnLine.OriginalAllocationId) &&
                      (existingReturnDocument.Status == "Draft" || existingReturnDocument.Status == "Posted")
                group returnLine by returnLine.OriginalAllocationId into g
                select new { AllocationId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.AllocationId, x => x.Quantity);

            var otherSubmitted = await (
                from line in _db.CustomerReturnRequestLines
                join other in _db.CustomerReturnRequests on line.CustomerReturnRequestId equals other.CustomerReturnRequestId
                where other.OriginalSaleId == sale.DocumentId &&
                      other.Status == "Submitted" &&
                      other.CustomerReturnRequestId != id
                group line by line.OriginalSaleLineId into g
                select new { SaleLineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.SaleLineId, x => x.Quantity);

            var requestedBySaleLine = requestLines.GroupBy(x => x.OriginalSaleLineId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            foreach (var requested in requestedBySaleLine)
            {
                if (!saleLines.TryGetValue(requested.Key, out var originalLine))
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = "An original invoice line no longer exists.";
                    return RedirectToAction(nameof(Index));
                }

                var allocated = allocations.Where(x => x.SaleLineId == requested.Key).Sum(x => x.Quantity);
                var alreadyReturned = allocations.Where(x => x.SaleLineId == requested.Key)
                    .Sum(x => returnedByAllocation.GetValueOrDefault(x.AllocationId));
                var available = Math.Max(0m, allocated - alreadyReturned - otherSubmitted.GetValueOrDefault(requested.Key));
                if (requested.Value <= 0 || requested.Value > available)
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = $"The available return quantity for {originalLine.ProductNameSnapshot} changed. Refresh and review this request.";
                    return RedirectToAction(nameof(Index));
                }
            }

            var now = DateTime.UtcNow;
            var returnDocument = new Document
            {
                DocumentKind = "SalesReturn",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = saleDocument.CurrencyCode,
                CreatedByUserId = actor,
                CreatedUtc = now
            };
            _db.Documents.Add(returnDocument);
            await _db.SaveChangesAsync();
            _db.SalesReturns.Add(new SalesReturn
            {
                DocumentId = returnDocument.DocumentId,
                OriginalSaleId = sale.DocumentId,
                ReturnMode = "Stock",
                Reason = $"Customer return request #{request.CustomerReturnRequestId}: {request.Reason}"
            });

            short lineNo = 1;
            foreach (var requested in requestedBySaleLine)
            {
                var originalLine = saleLines[requested.Key];
                var remaining = requested.Value;
                foreach (var allocation in allocations.Where(x => x.SaleLineId == requested.Key))
                {
                    var available = Math.Max(0m,
                        allocation.Quantity - returnedByAllocation.GetValueOrDefault(allocation.AllocationId));
                    var take = Math.Min(remaining, available);
                    if (take <= 0)
                        continue;

                    var documentLine = new DocumentLine
                    {
                        DocumentId = returnDocument.DocumentId,
                        LineNumber = lineNo++,
                        ProductId = allocation.ProductId
                    };
                    _db.DocumentLines.Add(documentLine);
                    await _db.SaveChangesAsync();

                    _db.SalesReturnLines.Add(new SalesReturnLine
                    {
                        LineId = documentLine.LineId,
                        DocumentId = returnDocument.DocumentId,
                        ProductId = allocation.ProductId,
                        OriginalSaleId = sale.DocumentId,
                        OriginalAllocationId = allocation.AllocationId,
                        Quantity = take,
                        Disposition = "Restock",
                        CreditAmount = originalLine.Quantity > 0
                            ? Money(originalLine.NetAmount / originalLine.Quantity * take) : 0m,
                        RestockValue = allocation.Quantity > 0
                            ? Money(allocation.InventoryValue / allocation.Quantity * take) : 0m
                    });

                    remaining -= take;
                    if (remaining <= 0)
                        break;
                }

                if (remaining > 0)
                {
                    await tx.RollbackAsync();
                    TempData["ErrorMessage"] = "The remaining quantity could not be matched to original stock allocations.";
                    return RedirectToAction(nameof(Index));
                }
            }

            request.Status = "Approved";
            request.ReturnDocumentId = returnDocument.DocumentId;
            request.ReviewedByUserId = actor;
            request.ReviewedUtc = now;
            request.UpdatedUtc = now;
            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] =
                $"Return request approved. Draft return #{returnDocument.DocumentId} was created; stock and due change only when an Owner/Manager posts it.";
            return RedirectToAction(nameof(Index));
        }
        catch
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "The return request could not be approved. No stock or ledger changes were committed.";
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(long id, string reason)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
        {
            TempData["ErrorMessage"] = "Enter a rejection reason from 1 to 1,000 characters.";
            return RedirectToAction(nameof(Index));
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var request = await _db.CustomerReturnRequests.FromSqlInterpolated(
            $"SELECT * FROM [ss].[CustomerReturnRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerReturnRequestId] = {id}")
            .SingleOrDefaultAsync();
        if (request == null)
        {
            await tx.RollbackAsync();
            return NotFound();
        }

        var originalSale = await _db.Sales.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentId == request.OriginalSaleId);
        if (originalSale == null || !await CanAccessWarehouseAsync(originalSale.WarehouseId))
        {
            await tx.RollbackAsync();
            return Forbid();
        }

        if (request.Status != "Submitted")
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "Only a Submitted return request can be rejected.";
            return RedirectToAction(nameof(Index));
        }

        request.Status = "Rejected";
        request.RejectionReason = reason.Trim();
        request.ReviewedByUserId = actor;
        request.ReviewedUtc = DateTime.UtcNow;
        request.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        TempData["SuccessMessage"] = "Return request rejected. The customer can see the reason.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<HashSet<long>> GetAccessibleWarehouseIdsAsync()
    {
        var warehouses = await _warehouses.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return warehouses.Select(x => x.WarehouseId).ToHashSet();

        var actor = ActorId();
        if (actor == Guid.Empty)
            return new HashSet<long>();

        var assigned = (await _warehouses.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
        return warehouses.Where(x => assigned.Contains(x.WarehouseId))
            .Select(x => x.WarehouseId)
            .ToHashSet();
    }

    private async Task<bool> CanAccessWarehouseAsync(long warehouseId)
    {
        if (User.IsInRole("Owner"))
            return (await _warehouses.GetWarehousesAsync()).Any(x => x.WarehouseId == warehouseId);
        var actor = ActorId();
        if (actor == Guid.Empty)
            return false;
        var assigned = await _warehouses.GetAssignedWarehouseIdsAsync(actor);
        return assigned.Contains(warehouseId);
    }

    private Guid ActorId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
