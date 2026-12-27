using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIMS.Entities;

namespace AIMS.DataAccess.Implementation;

/// <summary>
/// Writes append-only, redacted audit events. The scoped DbContext allows
/// inventory/payment callers to include the audit write in their transaction.
/// </summary>
public sealed class AuditTrailWriter
{
    private readonly ApplicationDbContext _db;
    public AuditTrailWriter(ApplicationDbContext db) => _db = db;

    public async Task WriteAsync(
        string action, string outcome, string entityType, string? entityReference,
        Guid? actorUserId, string actorType, object? before = null, object? after = null,
        Guid? targetUserId = null, long? documentId = null, long? postingId = null,
        Guid? correlationId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(action) || string.IsNullOrWhiteSpace(outcome) ||
            string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(actorType))
            throw new ArgumentException("Audit action, outcome, entity type and actor type are required.");

        _db.AuditLogs.Add(new AuditLog
        {
            ActorUserId = actorUserId,
            ActorType = Limit(actorType, 80),
            OccurredUtc = DateTime.UtcNow,
            CorrelationId = correlationId ?? Guid.NewGuid(),
            Action = Limit(action, 160),
            Outcome = Limit(outcome, 80),
            DocumentId = documentId,
            PostingId = postingId,
            TargetUserId = targetUserId,
            EntityType = Limit(entityType, 160),
            EntityReference = entityReference == null ? null : Limit(entityReference, 256),
            BeforeRedactedJson = SerializeRedacted(before),
            AfterRedactedJson = SerializeRedacted(after)
        });
        await _db.SaveChangesAsync(cancellationToken);
    }

    public static string HashReference(string? value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static string? SerializeRedacted(object? value)
    {
        if (value == null)
            return null;

        var node = JsonSerializer.SerializeToNode(value);
        RedactNode(node);
        return node?.ToJsonString();
    }

    private static void RedactNode(JsonNode? node)
    {
        if (node is JsonObject jsonObject)
        {
            foreach (var propertyName in jsonObject.Select(property => property.Key).ToList())
            {
                if (IsSensitiveProperty(propertyName))
                {
                    jsonObject[propertyName] = JsonValue.Create("[REDACTED]");
                    continue;
                }

                RedactNode(jsonObject[propertyName]);
            }
        }
        else if (node is JsonArray jsonArray)
        {
            foreach (var child in jsonArray)
                RedactNode(child);
        }
    }

    private static bool IsSensitiveProperty(string propertyName)
    {
        var key = new string(propertyName
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());

        return key.Contains("password", StringComparison.Ordinal) ||
               key.Contains("token", StringComparison.Ordinal) ||
               key.Contains("secret", StringComparison.Ordinal) ||
               key.Contains("apikey", StringComparison.Ordinal) ||
               key.Contains("connectionstring", StringComparison.Ordinal) ||
               key.Contains("authorization", StringComparison.Ordinal) ||
               key.Contains("cookie", StringComparison.Ordinal) ||
               key.Contains("email", StringComparison.Ordinal) ||
               key.Contains("phone", StringComparison.Ordinal) ||
               key.Contains("address", StringComparison.Ordinal) ||
               key.Contains("contact", StringComparison.Ordinal) ||
               key.Contains("payername", StringComparison.Ordinal) ||
               key.Contains("customername", StringComparison.Ordinal) ||
               key.Contains("suppliername", StringComparison.Ordinal) ||
               key.Contains("cardnumber", StringComparison.Ordinal) ||
               key.Contains("bankaccount", StringComparison.Ordinal) ||
               key.Contains("accountnumber", StringComparison.Ordinal) ||
               key.Contains("nationalid", StringComparison.Ordinal) ||
               key.Contains("passport", StringComparison.Ordinal) ||
               key == "valid" ||
               key.Contains("validationid", StringComparison.Ordinal) ||
               key.Contains("banktransactionid", StringComparison.Ordinal) ||
               key.Contains("externalreference", StringComparison.Ordinal);
    }

    private static string Limit(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
