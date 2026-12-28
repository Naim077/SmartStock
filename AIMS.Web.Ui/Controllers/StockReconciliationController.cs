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
    public async Task<IActionResult> Index()
    {
        var alerts = await _db.Alerts.AsNoTracking()
            .Where(x => x.AlertKind == "StockReconciliation" && x.ResolvedUtc == null)
            .OrderByDescending(x => x.LastObservedUtc)
            .ToListAsync();

        ViewBag.RecentJobs = await _db.JobRuns.AsNoTracking()
            .Where(x => x.JobType == "StockReconciliation")
            .OrderByDescending(x => x.QueuedUtc)
            .Take(20)
            .ToListAsync();

        ViewBag.OpenAlertCount = alerts.Count;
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
