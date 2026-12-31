using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public sealed class StockReconciliationController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly StockReconciliationService _reconciliationService;

    public StockReconciliationController(
        ApplicationDbContext db,
        StockReconciliationService reconciliationService)
    {
        _db = db;
        _reconciliationService = reconciliationService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(int page = 1)
    {
        var alertQuery = _db.Alerts.AsNoTracking()
            .Where(x => x.AlertKind == "StockReconciliation" && x.ResolvedUtc == null);
        var totalOpenAlerts = await alertQuery.CountAsync();
        const int pageSize = 15;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalOpenAlerts / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var alerts = await alertQuery
            .OrderByDescending(x => x.LastObservedUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.RecentJobs = await _db.JobRuns.AsNoTracking()
            .Where(x => x.JobType == "StockReconciliation")
            .OrderByDescending(x => x.QueuedUtc)
            .Take(20)
            .ToListAsync();

        ViewBag.OpenAlertCount = totalOpenAlerts;
        ViewBag.Pagination = new AIMS.Web.Ui.Models.PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalOpenAlerts,
            Controller = "StockReconciliation",
            Action = nameof(Index)
        };
        return View(alerts);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunNow()
    {
        var result = await _reconciliationService.RunDailyAsync(
            force: true,
            cancellationToken: HttpContext.RequestAborted);

        TempData[result.BucketDiscrepancies + result.ProductDiscrepancies == 0
            ? "SuccessMessage"
            : "ErrorMessage"] = result.AlreadyCompletedToday
                ? "Today's stock reconciliation had already completed."
                : $"Reconciliation completed. Bucket discrepancies: {result.BucketDiscrepancies}; product discrepancies: {result.ProductDiscrepancies}; new alerts: {result.AlertsOpened}; resolved alerts: {result.AlertsResolved}.";

        return RedirectToAction(nameof(Index));
    }
}
