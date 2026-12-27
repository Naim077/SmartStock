using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

    private static string? SerializeRedacted(object? value) =>
        value == null ? null : JsonSerializer.Serialize(value);

    private static string Limit(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
