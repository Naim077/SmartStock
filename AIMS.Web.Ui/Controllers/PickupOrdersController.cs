using System.Data;
using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Storekeeper")]
public sealed class PickupOrdersController : Controller
{
    private readonly ApplicationDbContext _db;

    public PickupOrdersController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> Index(string? status = "Active", int page = 1)
    {
        status = status is "Active" or "AwaitingPreparation" or "ReadyForPickup" or "Collected" or "All"
            ? status
            : "Active";

        IQueryable<PickupFulfilment> pickupQuery = _db.PickupFulfilments.AsNoTracking();
        if (!User.IsInRole("Owner"))
        {
            var actor = CurrentUserId();
            if (actor == Guid.Empty)
                return Forbid();

            var assignedWarehouseIds = await _db.WarehouseUserAssignments.AsNoTracking()
                .Where(x => x.UserId == actor)
                .Select(x => x.WarehouseId)
                .ToListAsync();
            pickupQuery = pickupQuery.Where(x => assignedWarehouseIds.Contains(x.WarehouseId));
        }

        if (status == "Active")
            pickupQuery = pickupQuery.Where(x => x.Status != PickupFulfilmentStatuses.Collected);
        else if (status != "All")
            pickupQuery = pickupQuery.Where(x => x.Status == status);

        const int pageSize = 15;
        var totalItems = await pickupQuery.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var orders = await (
            from pickup in pickupQuery
            join sale in _db.Sales.AsNoTracking() on pickup.SaleId equals sale.DocumentId
            join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
            join customer in _db.Customers.AsNoTracking() on sale.CustomerId equals customer.CustomerId
            where document.DocumentKind == "Sale" && document.Status == "Posted"
            orderby pickup.CreatedUtc descending, pickup.PickupFulfilmentId descending
            select new PickupOrderRowViewModel
            {
                PickupFulfilmentId = pickup.PickupFulfilmentId,
                SaleId = sale.DocumentId,
                InvoiceNumber = document.DocumentNo ?? $"INV-{sale.DocumentId}",
                CustomerName = customer.Name,
                CustomerPhone = customer.Phone ?? string.Empty,
                BranchName = pickup.PickupLocationNameSnapshot,
                BranchAddress = pickup.PickupLocationAddressSnapshot,
                TotalAmount = sale.TotalAmount,
                CurrencyCode = document.CurrencyCode,
                Status = pickup.Status,
                CreatedUtc = pickup.CreatedUtc,
                ReadyUtc = pickup.ReadyUtc,
                CollectedUtc = pickup.CollectedUtc
            })
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var saleIds = orders.Select(x => x.SaleId).ToArray();
        if (saleIds.Length > 0)
        {
            var lines = await _db.SaleLines.AsNoTracking()
                .Where(x => saleIds.Contains(x.DocumentId))
                .OrderBy(x => x.LineId)
                .Select(x => new
                {
                    x.DocumentId,
                    x.ProductNameSnapshot,
                    x.Quantity,
                    x.UnitSnapshot
                })
                .ToListAsync();

            foreach (var order in orders)
            {
                order.Items = string.Join(", ", lines
                    .Where(x => x.DocumentId == order.SaleId)
                    .Select(x => $"{x.ProductNameSnapshot} × {x.Quantity:N2} {x.UnitSnapshot}"));
            }
        }

        ViewBag.SelectedStatus = status;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems,
            Controller = "PickupOrders",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string> { ["status"] = status }
        };

        return View(orders);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkReady(long id) =>
        TransitionAsync(id, PickupFulfilmentStatuses.AwaitingPreparation, PickupFulfilmentStatuses.ReadyForPickup);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> MarkCollected(long id) =>
        TransitionAsync(id, PickupFulfilmentStatuses.ReadyForPickup, PickupFulfilmentStatuses.Collected);

    private async Task<IActionResult> TransitionAsync(long id, string expectedStatus, string nextStatus)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var pickup = await _db.PickupFulfilments.FromSqlInterpolated(
                $"SELECT * FROM [ss].[PickupFulfilment] WITH (UPDLOCK, HOLDLOCK) WHERE [PickupFulfilmentId] = {id}")
                .SingleOrDefaultAsync();
            if (pickup == null)
            {
                await tx.RollbackAsync();
                return NotFound();
            }

            if (!User.IsInRole("Owner"))
            {
                var hasWarehouseAccess = await _db.WarehouseUserAssignments.AsNoTracking()
                    .AnyAsync(x => x.UserId == actor && x.WarehouseId == pickup.WarehouseId);
                if (!hasWarehouseAccess)
                {
                    await tx.RollbackAsync();
                    return Forbid();
                }
            }

            if (!PickupFulfilmentStatuses.CanTransition(pickup.Status, nextStatus) ||
                pickup.Status != expectedStatus)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "This pickup order has already moved to another status. Refresh the queue before continuing.";
                return RedirectToAction(nameof(Index));
            }

            var now = DateTime.UtcNow;
            if (nextStatus == PickupFulfilmentStatuses.ReadyForPickup)
            {
                pickup.Status = PickupFulfilmentStatuses.ReadyForPickup;
                pickup.ReadyUtc = now;
                pickup.ReadyByUserId = actor;
            }
            else
            {
                pickup.Status = PickupFulfilmentStatuses.Collected;
                pickup.CollectedUtc = now;
                pickup.CollectedByUserId = actor;
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] = nextStatus == PickupFulfilmentStatuses.ReadyForPickup
                ? "Pickup order marked ready. The customer can now collect it from this branch."
                : "Pickup completed. The collection has been recorded.";
            return RedirectToAction(nameof(Index), new { status = "Active" });
        }
        catch
        {
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "The pickup status could not be updated. No handover change was saved.";
            return RedirectToAction(nameof(Index));
        }
    }

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
}
