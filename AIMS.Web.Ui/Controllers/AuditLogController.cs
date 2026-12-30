using System.Security.Claims;
using System.Text;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class AuditLogController : Controller
{
    private readonly IAuditLogFacade _auditLogFacade;
    private readonly AuditTrailWriter _auditTrailWriter;
    private readonly ApplicationDbContext _db;

    public AuditLogController(
        IAuditLogFacade auditLogFacade,
        AuditTrailWriter auditTrailWriter,
        ApplicationDbContext db)
    {
        _auditLogFacade = auditLogFacade;
        _auditTrailWriter = auditTrailWriter;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, int page = 1)
    {
        const int pageSize = 20;
        var logs = await _auditLogFacade.GetAuditLogsAsync();
        var displayRows = await BuildDisplayRowsAsync(logs);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            displayRows = displayRows
                .Where(x =>
                    Contains(x.ActorDisplayName, term) ||
                    Contains(x.ActionDisplayName, term) ||
                    Contains(x.EntityDisplayName, term) ||
                    Contains(x.ReferenceDisplayName, term) ||
                    Contains(x.Outcome, term))
                .ToList();
        }

        var ordered = displayRows
            .OrderByDescending(x => x.OccurredUtc)
            .ThenByDescending(x => x.AuditLogId)
            .ToList();
        var totalLogs = ordered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalLogs / (double)pageSize));
        var currentPage = Math.Clamp(page, 1, totalPages);
        var paged = ordered.Skip((currentPage - 1) * pageSize).Take(pageSize).ToList();

        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor
            : (Guid?)null;
        await _auditTrailWriter.WriteAsync(
            "AuditLog.View", "Succeeded", "AuditLog", $"Page{currentPage}",
            actorId, "Owner",
            after: new { SearchProvided = !string.IsNullOrWhiteSpace(search), Page = currentPage, ResultCount = paged.Count });

        ViewBag.Search = search ?? string.Empty;
        ViewBag.TotalLogs = totalLogs;
        ViewBag.SucceededCount = ordered.Count(x => string.Equals(x.Outcome, "Succeeded", StringComparison.OrdinalIgnoreCase));
        ViewBag.IssueCount = ordered.Count(x => !string.Equals(x.Outcome, "Succeeded", StringComparison.OrdinalIgnoreCase));
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = currentPage,
            PageSize = pageSize,
            TotalItems = totalLogs,
            Controller = "AuditLog",
            Action = "Index",
            RouteValues = string.IsNullOrWhiteSpace(search)
                ? new Dictionary<string, string>()
                : new Dictionary<string, string> { ["search"] = search.Trim() }
        };

        return View(paged);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv()
    {
        var logs = await _auditLogFacade.GetAuditLogsAsync();
        var rows = await BuildDisplayRowsAsync(logs);

        var actorId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor
            : (Guid?)null;
        await _auditTrailWriter.WriteAsync(
            "AuditLog.ExportCsv", "Succeeded", "AuditLog", "Csv",
            actorId, "Owner",
            after: new { ExportedRecordCount = rows.Count });

        var csv = new StringBuilder();
        csv.AppendLine("Time,Actor,Action,Entity,Reference,Outcome");
        foreach (var row in rows.OrderByDescending(x => x.OccurredUtc).ThenByDescending(x => x.AuditLogId))
        {
            csv.Append(Csv(row.OccurredUtc.ToUniversalTime().ToString("O"))).Append(',')
               .Append(Csv(row.ActorDisplayName)).Append(',')
               .Append(Csv(row.ActionDisplayName)).Append(',')
               .Append(Csv(row.EntityDisplayName)).Append(',')
               .Append(Csv(row.ReferenceDisplayName)).Append(',')
               .Append(Csv(row.Outcome)).AppendLine();
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"SmartStock-Audit-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
    }

    private async Task<List<AuditLogRowViewModel>> BuildDisplayRowsAsync(IReadOnlyCollection<AuditLog> logs)
    {
        if (logs.Count == 0)
            return new List<AuditLogRowViewModel>();

        var parsedReferences = logs.ToDictionary(
            x => x.AuditLogId,
            x => AuditLogDisplayFormatter.ParseReference(x.EntityReference));

        var userIds = logs
            .Where(x => x.ActorUserId.HasValue || x.TargetUserId.HasValue)
            .SelectMany(x => new[] { x.ActorUserId, x.TargetUserId })
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .ToHashSet();
        var warehouseIds = new HashSet<long>();
        var productIds = logs.Where(x => x.ProductId.HasValue).Select(x => x.ProductId!.Value).ToHashSet();
        var customerIds = new HashSet<long>();
        var supplierIds = new HashSet<long>();
        var documentIds = logs.Where(x => x.DocumentId.HasValue).Select(x => x.DocumentId!.Value).ToHashSet();
        var postingIds = logs.Where(x => x.PostingId.HasValue).Select(x => x.PostingId!.Value).ToHashSet();
        var roleIds = new HashSet<Guid>();

        foreach (var log in logs)
        {
            var keys = parsedReferences[log.AuditLogId];
            AddGuid(keys, userIds, "UserId");
            AddGuid(keys, userIds, "TargetUserId");
            AddGuid(keys, roleIds, "RoleId");
            AddLong(keys, warehouseIds, "WarehouseId");
            AddLong(keys, productIds, "ProductId");
            AddLong(keys, customerIds, "CustomerId");
            AddLong(keys, supplierIds, "SupplierId");
            AddLong(keys, documentIds, "DocumentId");
            AddLong(keys, postingIds, "PostingId");

            if (IsUserAccountEntity(log.EntityType))
                AddGuid(keys, userIds, "Id");
        }

        var userNames = await _db.UserProfiles.AsNoTracking()
            .Where(x => userIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.DisplayName);

        var roleNames = await _db.Roles.AsNoTracking()
            .Where(x => roleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name ?? "Security role");

        var warehouseNames = await _db.Warehouses.AsNoTracking()
            .Where(x => warehouseIds.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Name);

        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);

        var customerNames = await _db.Customers.AsNoTracking()
            .Where(x => customerIds.Contains(x.CustomerId))
            .ToDictionaryAsync(x => x.CustomerId, x => x.Name);

        var supplierNames = await _db.Suppliers.AsNoTracking()
            .Where(x => supplierIds.Contains(x.SupplierId))
            .ToDictionaryAsync(x => x.SupplierId, x => x.Name);

        var postings = await _db.Postings.AsNoTracking()
            .Where(x => postingIds.Contains(x.PostingId))
            .ToDictionaryAsync(x => x.PostingId, x => x.DocumentId);
        foreach (var documentId in postings.Values)
            documentIds.Add(documentId);

        var documents = await _db.Documents.AsNoTracking()
            .Where(x => documentIds.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);

        var rows = new List<AuditLogRowViewModel>(logs.Count);
        foreach (var log in logs)
        {
            var keys = parsedReferences[log.AuditLogId];
            var actorName = log.ActorUserId.HasValue &&
                            userNames.TryGetValue(log.ActorUserId.Value, out var profileName)
                ? profileName
                : null;
            var actorDisplay = !string.IsNullOrWhiteSpace(actorName)
                ? $"{actorName} ({log.ActorType})"
                : string.IsNullOrWhiteSpace(log.ActorType) ? "System" : log.ActorType;

            rows.Add(new AuditLogRowViewModel
            {
                AuditLogId = log.AuditLogId,
                OccurredUtc = log.OccurredUtc,
                ActorDisplayName = actorDisplay,
                ActionDisplayName = AuditLogDisplayFormatter.ActionLabel(log.Action, log.EntityType),
                EntityDisplayName = AuditLogDisplayFormatter.EntityLabel(log.EntityType),
                ReferenceDisplayName = ResolveReferenceDisplay(
                    log, keys, userNames, roleNames, warehouseNames, products,
                    customerNames, supplierNames, documents, postings),
                Outcome = log.Outcome
            });
        }

        return rows;
    }

    private static string ResolveReferenceDisplay(
        AuditLog log,
        IReadOnlyDictionary<string, string> keys,
        IReadOnlyDictionary<Guid, string> userNames,
        IReadOnlyDictionary<Guid, string> roleNames,
        IReadOnlyDictionary<long, string> warehouseNames,
        IReadOnlyDictionary<long, Product> products,
        IReadOnlyDictionary<long, string> customerNames,
        IReadOnlyDictionary<long, string> supplierNames,
        IReadOnlyDictionary<long, Document> documents,
        IReadOnlyDictionary<long, long> postings)
    {
        var entity = AuditLogDisplayFormatter.EntityLabel(log.EntityType);
        var userId = ReadGuid(keys, "UserId") ??
                     (IsUserAccountEntity(log.EntityType) ? ReadGuid(keys, "Id") : null) ??
                     log.TargetUserId;
        var warehouseId = ReadLong(keys, "WarehouseId");
        var productId = ReadLong(keys, "ProductId") ?? log.ProductId;
        var customerId = ReadLong(keys, "CustomerId");
        var supplierId = ReadLong(keys, "SupplierId");
        var documentId = ReadLong(keys, "DocumentId") ?? log.DocumentId;
        var postingId = ReadLong(keys, "PostingId") ?? log.PostingId;
        var roleId = ReadGuid(keys, "RoleId");

        string? userName = userId.HasValue && userNames.TryGetValue(userId.Value, out var foundUser)
            ? foundUser
            : null;
        string? warehouseName = warehouseId.HasValue && warehouseNames.TryGetValue(warehouseId.Value, out var foundWarehouse)
            ? foundWarehouse
            : null;

        if (entity.Equals("User Account", StringComparison.OrdinalIgnoreCase) ||
            entity.Equals("User Profile", StringComparison.OrdinalIgnoreCase))
            return userName ?? "User profile unavailable";

        if (entity.Equals("User Role Assignment", StringComparison.OrdinalIgnoreCase))
        {
            var roleName = roleId.HasValue && roleNames.TryGetValue(roleId.Value, out var foundRole)
                ? foundRole
                : "Security role";
            return userName == null ? roleName : $"{userName} — {roleName}";
        }

        if (entity.Equals("Warehouse Access", StringComparison.OrdinalIgnoreCase))
        {
            var name = userName ?? "User profile unavailable";
            return warehouseName == null ? name : $"{name} → {warehouseName}";
        }

        if (entity.Equals("Warehouse", StringComparison.OrdinalIgnoreCase))
            return warehouseName ?? "Warehouse details unavailable";

        if (entity.Equals("Product", StringComparison.OrdinalIgnoreCase) &&
            productId.HasValue && products.TryGetValue(productId.Value, out var product))
            return $"{product.Name} ({product.Sku})";

        if (entity.Equals("Customer", StringComparison.OrdinalIgnoreCase) &&
            customerId.HasValue && customerNames.TryGetValue(customerId.Value, out var customer))
            return customer;

        if (entity.Equals("Supplier", StringComparison.OrdinalIgnoreCase) &&
            supplierId.HasValue && supplierNames.TryGetValue(supplierId.Value, out var supplier))
            return supplier;

        if (postingId.HasValue && postings.TryGetValue(postingId.Value, out var linkedDocumentId))
            documentId ??= linkedDocumentId;

        if (documentId.HasValue && documents.TryGetValue(documentId.Value, out var document))
            return !string.IsNullOrWhiteSpace(document.DocumentNo)
                ? document.DocumentNo
                : $"{AuditLogDisplayFormatter.EntityLabel(document.DocumentKind)} document";

        if (!string.IsNullOrWhiteSpace(log.EntityReference) &&
            !log.EntityReference.Contains('=') &&
            !Guid.TryParse(log.EntityReference, out _) &&
            !long.TryParse(log.EntityReference, out _))
        {
            if (log.EntityReference.Equals("Csv", StringComparison.OrdinalIgnoreCase))
                return "CSV export";
            if (log.EntityReference.StartsWith("Page", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(log.EntityReference[4..], out var page))
                return $"Page {page}";
            return log.EntityReference;
        }

        // Never expose a raw database key or GUID when a friendly name is unavailable.
        return "Record details unavailable";
    }

    private static bool IsUserAccountEntity(string? entityType) =>
        entityType?.StartsWith("IdentityUser", StringComparison.OrdinalIgnoreCase) == true ||
        entityType?.Equals("User Account", StringComparison.OrdinalIgnoreCase) == true;

    private static void AddGuid(
        IReadOnlyDictionary<string, string> keys,
        ISet<Guid> values,
        string key)
    {
        if (keys.TryGetValue(key, out var value) && Guid.TryParse(value, out var parsed))
            values.Add(parsed);
    }

    private static void AddLong(
        IReadOnlyDictionary<string, string> keys,
        ISet<long> values,
        string key)
    {
        if (keys.TryGetValue(key, out var value) && long.TryParse(value, out var parsed))
            values.Add(parsed);
    }

    private static Guid? ReadGuid(IReadOnlyDictionary<string, string> keys, string key) =>
        keys.TryGetValue(key, out var value) && Guid.TryParse(value, out var parsed)
            ? parsed
            : null;

    private static long? ReadLong(IReadOnlyDictionary<string, string> keys, string key) =>
        keys.TryGetValue(key, out var value) && long.TryParse(value, out var parsed)
            ? parsed
            : null;

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;

    private static string Csv(string? value)
    {
        var safe = value ?? string.Empty;
        // Neutralize spreadsheet formulas if the CSV is opened in Excel.
        if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            safe = "'" + safe;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
