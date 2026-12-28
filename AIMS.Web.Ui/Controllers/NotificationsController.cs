using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Storekeeper")]
public sealed class NotificationsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouses;

    public NotificationsController(ApplicationDbContext db, IWarehouseFacade warehouses)
    {
        _db = db;
        _warehouses = warehouses;
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var allowedWarehouseIds = await GetAllowedWarehouseIdsAsync(cancellationToken);
        if (allowedWarehouseIds.Count == 0)
            return Forbid();

        var alerts = await _db.Alerts.AsNoTracking()
            .Where(x => x.ResolvedUtc == null)
            .OrderByDescending(x => x.RaisedUtc)
            .ToListAsync(cancellationToken);

        var batchWarehouseById = await _db.ProductBatches.AsNoTracking()
            .Where(x => x.ProductBatchId > 0 && allowedWarehouseIds.Contains(x.WarehouseId))
            .Select(x => new { x.ProductBatchId, x.WarehouseId })
            .ToDictionaryAsync(x => x.ProductBatchId, x => x.WarehouseId, cancellationToken);

        var visible = alerts.Where(alert =>
        {
            if (User.IsInRole("Owner"))
                return true;

            if (alert.ProductBatchId.HasValue)
                return batchWarehouseById.ContainsKey(alert.ProductBatchId.Value);

            var parts = alert.ConditionKey.Split(':');
            return parts.Length >= 3 &&
                   long.TryParse(parts[1], out var warehouseId) &&
                   allowedWarehouseIds.Contains(warehouseId);
        }).ToList();

        ViewBag.OpenCount = visible.Count;
        ViewBag.UnacknowledgedCount = visible.Count(x => !x.AcknowledgedUtc.HasValue);
        return View(visible);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Acknowledge(long id, CancellationToken cancellationToken)
    {
        var allowedWarehouseIds = await GetAllowedWarehouseIdsAsync(cancellationToken);
        if (allowedWarehouseIds.Count == 0)
            return Forbid();

        var alert = await _db.Alerts.SingleOrDefaultAsync(
            x => x.AlertId == id && x.ResolvedUtc == null, cancellationToken);
        if (alert == null)
            return NotFound();

        var isVisible = User.IsInRole("Owner");
        if (!isVisible && alert.ProductBatchId.HasValue)
        {
            isVisible = await _db.ProductBatches.AsNoTracking().AnyAsync(
                x => x.ProductBatchId == alert.ProductBatchId.Value &&
                     allowedWarehouseIds.Contains(x.WarehouseId), cancellationToken);
        }
        else if (!isVisible)
        {
            var parts = alert.ConditionKey.Split(':');
            isVisible = parts.Length >= 3 &&
                        long.TryParse(parts[1], out var warehouseId) &&
                        allowedWarehouseIds.Contains(warehouseId);
        }

        if (!isVisible)
            return Forbid();

        if (!alert.AcknowledgedUtc.HasValue)
        {
            alert.AcknowledgedByUserId = Guid.TryParse(
                User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : null;
            alert.AcknowledgedUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcknowledgeAll(CancellationToken cancellationToken)
    {
        var allowedWarehouseIds = await GetAllowedWarehouseIdsAsync(cancellationToken);
        if (allowedWarehouseIds.Count == 0)
            return Forbid();

        var activeAlerts = await _db.Alerts
            .Where(x => x.ResolvedUtc == null && x.AcknowledgedUtc == null)
            .ToListAsync(cancellationToken);
        var batchIds = activeAlerts.Where(x => x.ProductBatchId.HasValue)
            .Select(x => x.ProductBatchId!.Value).Distinct().ToArray();
        var visibleBatchIds = User.IsInRole("Owner")
            ? batchIds.ToHashSet()
            : (await _db.ProductBatches.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId) && allowedWarehouseIds.Contains(x.WarehouseId))
                .Select(x => x.ProductBatchId).ToListAsync(cancellationToken)).ToHashSet();

        var userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUserId)
            ? parsedUserId : (Guid?)null;
        var now = DateTime.UtcNow;
        foreach (var alert in activeAlerts)
        {
            var visible = User.IsInRole("Owner") ||
                (alert.ProductBatchId.HasValue && visibleBatchIds.Contains(alert.ProductBatchId.Value));
            if (!visible && !alert.ProductBatchId.HasValue)
            {
                var parts = alert.ConditionKey.Split(':');
                visible = parts.Length >= 3 &&
                    long.TryParse(parts[1], out var warehouseId) &&
                    allowedWarehouseIds.Contains(warehouseId);
            }

            if (!visible)
                continue;

            alert.AcknowledgedByUserId = userId;
            alert.AcknowledgedUtc = now;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return RedirectToAction(nameof(Index));
    }

    private async Task<HashSet<long>> GetAllowedWarehouseIdsAsync(CancellationToken cancellationToken)
    {
        if (User.IsInRole("Owner"))
            return (await _warehouses.GetWarehousesAsync())
                .Select(x => x.WarehouseId).ToHashSet();

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return [];

        return (await _warehouses.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
    }
}
