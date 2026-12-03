using AIMS.Facade.Interface;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class AuditLogController : Controller
{
    private readonly IAuditLogFacade _auditLogFacade;

    public AuditLogController(IAuditLogFacade auditLogFacade)
    {
        _auditLogFacade = auditLogFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search)
    {
        var logs = await _auditLogFacade.GetAuditLogsAsync();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            logs = logs
                .Where(x =>
                    (x.Action ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.EntityType ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.EntityReference ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (x.Outcome ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        ViewBag.Search = search ?? string.Empty;
        ViewBag.TotalLogs = logs.Count;
        return View(logs.OrderByDescending(x => x.OccurredUtc).Take(250).ToList());
    }
}
