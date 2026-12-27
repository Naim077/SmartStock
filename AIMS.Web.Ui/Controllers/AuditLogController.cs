using AIMS.Facade.Interface;
using AIMS.DataAccess.Implementation;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class AuditLogController : Controller
{
    private readonly IAuditLogFacade _auditLogFacade;
    private readonly AuditTrailWriter _auditTrailWriter;

    public AuditLogController(IAuditLogFacade auditLogFacade, AuditTrailWriter auditTrailWriter)
    {
        _auditLogFacade = auditLogFacade;
        _auditTrailWriter = auditTrailWriter;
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

        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor
            : (Guid?)null;
        await _auditTrailWriter.WriteAsync(
            "AuditLog.View", "Succeeded", "AuditLog", "Latest250",
            actorId, "Owner",
            after: new { SearchProvided = !string.IsNullOrWhiteSpace(search), ResultCount = Math.Min(logs.Count, 250) });

        ViewBag.Search = search ?? string.Empty;
        ViewBag.TotalLogs = logs.Count;
        return View(logs.OrderByDescending(x => x.OccurredUtc).Take(250).ToList());
    }
}
