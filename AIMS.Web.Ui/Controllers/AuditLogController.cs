using AIMS.Facade.Interface;
using AIMS.DataAccess.Implementation;
using System.Security.Claims;
using System.Text;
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
    [HttpGet]
    public async Task<IActionResult> ExportCsv()
    {
        var logs = await _auditLogFacade.GetAuditLogsAsync();
        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor
            : (Guid?)null;

        await _auditTrailWriter.WriteAsync(
            "AuditLog.ExportCsv", "Succeeded", "AuditLog", "Csv",
            actorId, "Owner",
            after: new { ExportedRecordCount = logs.Count });

        var csv = new StringBuilder();
        csv.AppendLine("AuditLogId,OccurredUtc,ActorUserId,ActorType,Action,Outcome,EntityType,EntityReference,CorrelationId,DocumentId,PostingId,ProductId,TargetUserId,BeforeRedactedJson,AfterRedactedJson");
        foreach (var row in logs.OrderByDescending(x => x.OccurredUtc))
        {
            csv.Append(Csv(row.AuditLogId.ToString(System.Globalization.CultureInfo.InvariantCulture))).Append(',')
               .Append(Csv(row.OccurredUtc.ToUniversalTime().ToString("O"))).Append(',')
               .Append(Csv(row.ActorUserId?.ToString())).Append(',')
               .Append(Csv(row.ActorType)).Append(',')
               .Append(Csv(row.Action)).Append(',')
               .Append(Csv(row.Outcome)).Append(',')
               .Append(Csv(row.EntityType)).Append(',')
               .Append(Csv(row.EntityReference)).Append(',')
               .Append(Csv(row.CorrelationId.ToString())).Append(',')
               .Append(Csv(row.DocumentId?.ToString(System.Globalization.CultureInfo.InvariantCulture))).Append(',')
               .Append(Csv(row.PostingId?.ToString(System.Globalization.CultureInfo.InvariantCulture))).Append(',')
               .Append(Csv(row.ProductId?.ToString(System.Globalization.CultureInfo.InvariantCulture))).Append(',')
               .Append(Csv(row.TargetUserId?.ToString())).Append(',')
               .Append(Csv(row.BeforeRedactedJson)).Append(',')
               .Append(Csv(row.AfterRedactedJson)).AppendLine();
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"SmartStock-Audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
    }

    private static string Csv(string? value)
    {
        var safe = value ?? string.Empty;
        // Neutralize spreadsheet formulas if the CSV is opened in Excel.
        if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@' or '\\t' or '\\r')
            safe = "'" + safe;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

}
