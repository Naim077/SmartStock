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
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> UnreadCount(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var alerts = await GetVisibleActiveAlertsAsync(cancellationToken);
        if (alerts.Count == 0)
            return Json(new { count = 0 });

        var alertIds = alerts.Select(x => x.AlertId).ToArray();
        var readCount = await _db.NotificationReads.AsNoTracking()
            .CountAsync(x => x.UserId == userId && alertIds.Contains(x.AlertId), cancellationToken);

        return Json(new { count = Math.Max(0, alerts.Count - readCount) });
    }

    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Preview(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var alerts = await GetVisibleActiveAlertsAsync(cancellationToken);
        var alertIds = alerts.Select(x => x.AlertId).ToArray();
        var readIds = alertIds.Length == 0
            ? new HashSet<long>()
            : (await _db.NotificationReads.AsNoTracking()
                .Where(x => x.UserId == userId && alertIds.Contains(x.AlertId))
                .Select(x => x.AlertId)
                .ToListAsync(cancellationToken)).ToHashSet();

        var items = alerts.Take(6).Select(alert => new
        {
            title = alert.AlertKind,
            message = alert.SafeMessage,
            raisedAt = alert.RaisedUtc.ToLocalTime().ToString("dd MMM, HH:mm"),
            isRead = readIds.Contains(alert.AlertId)
        });

        return Json(new
        {
            unreadCount = Math.Max(0, alerts.Count - readIds.Count),
            items
        });
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var alerts = await GetVisibleActiveAlertsAsync(cancellationToken);
        var alertIds = alerts.Select(x => x.AlertId).ToArray();
        var readAlertIds = alertIds.Length == 0
            ? new HashSet<long>()
            : (await _db.NotificationReads.AsNoTracking()
                .Where(x => x.UserId == userId && alertIds.Contains(x.AlertId))
                .Select(x => x.AlertId)
                .ToListAsync(cancellationToken)).ToHashSet();

        ViewBag.ReadAlertIds = readAlertIds;
        ViewBag.OpenCount = alerts.Count;
        ViewBag.UnreadCount = alerts.Count - readAlertIds.Count;
        return View(alerts);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(long id, CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var visibleAlert = (await GetVisibleActiveAlertsAsync(cancellationToken))
            .FirstOrDefault(x => x.AlertId == id);
        if (visibleAlert == null)
            return NotFound();

        var alreadyRead = await _db.NotificationReads.AnyAsync(
            x => x.AlertId == id && x.UserId == userId, cancellationToken);
        if (!alreadyRead)
        {
            _db.NotificationReads.Add(new NotificationRead
            {
                AlertId = id,
                UserId = userId,
                ReadUtc = DateTime.UtcNow
            });
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // A simultaneous request from this same account may have inserted the unique key first.
                var pendingEntry = _db.ChangeTracker.Entries<NotificationRead>()
                    .FirstOrDefault(x => x.Entity.AlertId == id && x.Entity.UserId == userId);
                if (pendingEntry != null)
                    pendingEntry.State = EntityState.Detached;
                if (!await _db.NotificationReads.AsNoTracking().AnyAsync(
                        x => x.AlertId == id && x.UserId == userId, cancellationToken))
                    throw;
            }
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var alerts = await GetVisibleActiveAlertsAsync(cancellationToken);
        if (alerts.Count == 0)
            return RedirectToAction(nameof(Index));

        var alertIds = alerts.Select(x => x.AlertId).ToArray();
        var existingIds = (await _db.NotificationReads.AsNoTracking()
            .Where(x => x.UserId == userId && alertIds.Contains(x.AlertId))
            .Select(x => x.AlertId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var now = DateTime.UtcNow;

        foreach (var alertId in alertIds.Where(x => !existingIds.Contains(x)))
        {
            _db.NotificationReads.Add(new NotificationRead
            {
                AlertId = alertId,
                UserId = userId,
                ReadUtc = now
            });
        }

        if (_db.ChangeTracker.HasChanges())
        {
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // A concurrent Mark all as read can win the same composite keys.
                // Verify that every currently visible alert is now read before treating it as success.
                foreach (var entry in _db.ChangeTracker.Entries<NotificationRead>().Where(x => x.State == EntityState.Added))
                    entry.State = EntityState.Detached;
                var allRead = await _db.NotificationReads.AsNoTracking()
                    .Where(x => x.UserId == userId && alertIds.Contains(x.AlertId))
                    .Select(x => x.AlertId)
                    .ToListAsync(cancellationToken);
                if (allRead.Count != alertIds.Length)
                    throw;
            }
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<List<Alert>> GetVisibleActiveAlertsAsync(CancellationToken cancellationToken)
    {
        var allowedWarehouseIds = await GetAllowedWarehouseIdsAsync(cancellationToken);
        if (allowedWarehouseIds.Count == 0)
            return [];

        var alerts = await _db.Alerts.AsNoTracking()
            .Where(x => x.ResolvedUtc == null)
            .OrderByDescending(x => x.RaisedUtc)
            .ToListAsync(cancellationToken);

        if (User.IsInRole("Owner"))
            return alerts;

        var batchIds = alerts.Where(x => x.ProductBatchId.HasValue)
            .Select(x => x.ProductBatchId!.Value).Distinct().ToArray();
        var visibleBatchIds = batchIds.Length == 0
            ? new HashSet<long>()
            : (await _db.ProductBatches.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId) && allowedWarehouseIds.Contains(x.WarehouseId))
                .Select(x => x.ProductBatchId)
                .ToListAsync(cancellationToken)).ToHashSet();

        return alerts.Where(alert =>
        {
            if (alert.ProductBatchId.HasValue)
                return visibleBatchIds.Contains(alert.ProductBatchId.Value);

            // Low-stock keys are LowStock:{warehouseId}:{productId}.
            // Product-level reconciliation keys are
            // StockReconciliation:Product:{warehouseId}:{productId}.
            // Unknown key formats fail closed so they cannot broaden warehouse access.
            var parts = alert.ConditionKey.Split(':');
            long warehouseId = 0;
            var hasWarehouseScope =
                parts.Length >= 3 &&
                parts[0] == "LowStock" &&
                long.TryParse(parts[1], out warehouseId);

            if (!hasWarehouseScope &&
                parts.Length >= 4 &&
                parts[0] == "StockReconciliation" &&
                parts[1] == "Product")
            {
                hasWarehouseScope = long.TryParse(parts[2], out warehouseId);
            }

            return hasWarehouseScope && allowedWarehouseIds.Contains(warehouseId);
        }).ToList();
    }

    private bool TryGetCurrentUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private async Task<HashSet<long>> GetAllowedWarehouseIdsAsync(CancellationToken cancellationToken)
    {
        if (User.IsInRole("Owner"))
            return (await _warehouses.GetWarehousesAsync())
                .Select(x => x.WarehouseId).ToHashSet();

        if (!TryGetCurrentUserId(out var userId))
            return [];

        return (await _warehouses.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
    }
}
