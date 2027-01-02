using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace AIMS.DataAccess;

public class ApplicationDbContext : IdentityDbContext<IdentityUser<Guid>, IdentityRole<Guid>, Guid>
{
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options,
        IHttpContextAccessor? httpContextAccessor = null) : base(options)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public DbSet<AccountAllocation> AccountAllocations { get; set; } = null!;
    public DbSet<AccountEntry> AccountEntries { get; set; } = null!;
    public DbSet<AiChatLog> AiChatLogs { get; set; } = null!;
    public DbSet<AiToolCallLog> AiToolCallLogs { get; set; } = null!;
    public DbSet<Alert> Alerts { get; set; } = null!;
    public DbSet<Approval> Approvals { get; set; } = null!;
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public DbSet<BusinessSettings> BusinessSettingses { get; set; } = null!;
    public DbSet<Category> Categories { get; set; } = null!;
    public DbSet<Customer> Customers { get; set; } = null!;
    public DbSet<CustomerOrderRequest> CustomerOrderRequests { get; set; } = null!;
    public DbSet<CustomerOrderRequestLine> CustomerOrderRequestLines { get; set; } = null!;
    public DbSet<CustomerReturnRequest> CustomerReturnRequests { get; set; } = null!;
    public DbSet<CustomerReturnRequestLine> CustomerReturnRequestLines { get; set; } = null!;
    public DbSet<Document> Documents { get; set; } = null!;
    public DbSet<DocumentLine> DocumentLines { get; set; } = null!;
    public DbSet<DocumentVersion> DocumentVersions { get; set; } = null!;
    public DbSet<ForecastMetric> ForecastMetrics { get; set; } = null!;
    public DbSet<ForecastObservation> ForecastObservations { get; set; } = null!;
    public DbSet<ForecastPoint> ForecastPoints { get; set; } = null!;
    public DbSet<ForecastRun> ForecastRuns { get; set; } = null!;
    public DbSet<GoodsReceipt> GoodsReceipts { get; set; } = null!;
    public DbSet<GoodsReceiptLine> GoodsReceiptLines { get; set; } = null!;
    public DbSet<GoodsReceiptReversal> GoodsReceiptReversals { get; set; } = null!;
    public DbSet<IdempotencyRequest> IdempotencyRequests { get; set; } = null!;
    public DbSet<ImportBatch> ImportBatches { get; set; } = null!;
    public DbSet<JobRun> JobRuns { get; set; } = null!;
    public DbSet<NotificationDelivery> NotificationDeliveries { get; set; } = null!;
    public DbSet<NotificationRead> NotificationReads { get; set; } = null!;
    public DbSet<OpeningAccountBalance> OpeningAccountBalances { get; set; } = null!;
    public DbSet<Payment> Payments { get; set; } = null!;
    public DbSet<RefundObligation> RefundObligations { get; set; } = null!;
    public DbSet<PaymentReversal> PaymentReversals { get; set; } = null!;
    public DbSet<PaymentSettlementEvent> PaymentSettlementEvents { get; set; } = null!;
    public DbSet<PickupFulfilment> PickupFulfilments { get; set; } = null!;
    public DbSet<Permission> Permissions { get; set; } = null!;
    public DbSet<PermissionGroup> PermissionGroups { get; set; } = null!;
    public DbSet<PermissionGroupMap> PermissionGroupMaps { get; set; } = null!;
    public DbSet<Posting> Postings { get; set; } = null!;
    public DbSet<Product> Products { get; set; } = null!;
    public DbSet<ProductBatch> ProductBatches { get; set; } = null!;
    public DbSet<ProductStockBalance> ProductStockBalances { get; set; } = null!;
    public DbSet<PurchaseOrder> PurchaseOrders { get; set; } = null!;
    public DbSet<PurchaseOrderLine> PurchaseOrderLines { get; set; } = null!;
    public DbSet<ReorderSuggestion> ReorderSuggestions { get; set; } = null!;
    public DbSet<Sale> Sales { get; set; } = null!;
    public DbSet<SaleBatchAllocation> SaleBatchAllocations { get; set; } = null!;
    public DbSet<SaleLine> SaleLines { get; set; } = null!;
    public DbSet<SalesReturn> SalesReturns { get; set; } = null!;
    public DbSet<SalesReturnLine> SalesReturnLines { get; set; } = null!;
    public DbSet<StockBalance> StockBalances { get; set; } = null!;
    public DbSet<StockChange> StockChanges { get; set; } = null!;
    public DbSet<StockChangeLine> StockChangeLines { get; set; } = null!;
    public DbSet<StockMovement> StockMovements { get; set; } = null!;
    public DbSet<SuggestionConversion> SuggestionConversions { get; set; } = null!;
    public DbSet<Supplier> Suppliers { get; set; } = null!;
    public DbSet<UserPermission> UserPermissions { get; set; } = null!;
    public DbSet<UserProfile> UserProfiles { get; set; } = null!;
    public DbSet<Warehouse> Warehouses { get; set; } = null!;
    public DbSet<WarehouseUserAssignment> WarehouseUserAssignments { get; set; } = null!;

    private void EnsureAuditLogsAppendOnly()
    {
        if (ChangeTracker.Entries<AuditLog>().Any(entry =>
            entry.State == EntityState.Modified || entry.State == EntityState.Deleted))
            throw new InvalidOperationException("Audit log records are append-only and cannot be updated or deleted.");
    }

    // Every business mutation is audited in the same SaveChanges operation as
    // the mutation. If the audit insert fails, EF does not commit the business
    // changes. When a caller owns a wider transaction, the audit rows participate
    // in that transaction as well.
    private void AddAutomaticAuditRecords()
    {
        ChangeTracker.DetectChanges();

        var changedEntries = ChangeTracker.Entries()
            .Where(entry => entry.Entity is not AuditLog &&
                            entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(entry => ShouldAudit(entry.Metadata.ClrType.Name))
            .ToList();

        if (changedEntries.Count == 0)
            return;

        var httpContext = _httpContextAccessor?.HttpContext;
        var principal = httpContext?.User;
        var actorId = Guid.TryParse(
            principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedActor)
            ? parsedActor
            : (Guid?)null;
        var actorType = ResolveActorType(principal, httpContext);
        var correlationId = ResolveCorrelationId(httpContext?.TraceIdentifier);

        foreach (var entry in changedEntries)
        {
            var state = entry.State;
            var rawEntityType = entry.Metadata.ClrType.Name;
            var entityType = ResolveAuditEntityName(rawEntityType);
            var key = ResolveEntityKey(entry);
            var before = state == EntityState.Added ? null : CaptureValues(entry, current: false);
            var after = state == EntityState.Deleted ? null : CaptureValues(entry, current: true);
            var action = state switch
            {
                EntityState.Added => "Created",
                EntityState.Modified => "Updated",
                EntityState.Deleted => "Deleted",
                _ => "Changed"
            };

            AuditLogs.Add(new AuditLog
            {
                ActorUserId = actorId,
                ActorType = actorType,
                OccurredUtc = DateTime.UtcNow,
                CorrelationId = correlationId,
                Action = $"{entityType}.{action}",
                Outcome = "Succeeded",
                EntityType = entityType,
                EntityReference = key,
                DocumentId = ReadLong(entry, "DocumentId"),
                PostingId = ReadLong(entry, "PostingId"),
                ProductId = ReadLong(entry, "ProductId"),
                // TargetUserId references ss.UserProfile.UserId only. Do not fall back to a generic
                // entity Id: IdentityUser/IdentityRole IDs are not guaranteed to exist in UserProfile.
                TargetUserId = ReadGuid(entry, "UserId"),
                ImportBatchId = ReadLong(entry, "ImportBatchId"),
                JobRunId = ReadLong(entry, "JobRunId"),
                BeforeRedactedJson = before,
                AfterRedactedJson = after
            });
        }
    }

    private static string ResolveAuditEntityName(string entityName) =>
        entityName switch
        {
            "IdentityUser`1" => "User Account",
            "IdentityUserRole`1" => "User Role Assignment",
            "IdentityRole`1" => "Security Role",
            "WarehouseUserAssignment" => "Warehouse Access",
            "UserProfile" => "User Profile",
            _ => entityName
        };

    private static bool ShouldAudit(string entityName)
    {
        // High-volume telemetry and authentication-token payloads have their own
        // retention model and must never be copied into the general audit table.
        return !entityName.Contains("AuditLog", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("AiChatLog", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("AiToolCallLog", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("ForecastObservation", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("ForecastPoint", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("ForecastMetric", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("JobRun", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("NotificationDelivery", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("IdentityUserToken", StringComparison.OrdinalIgnoreCase) &&
               !entityName.Contains("IdentityUserLogin", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveActorType(ClaimsPrincipal? principal, HttpContext? httpContext)
    {
        if (principal?.Identity?.IsAuthenticated == true)
            return principal.FindFirst(ClaimTypes.Role)?.Value ?? "AuthenticatedUser";
        if (httpContext == null)
            return "System";
        if (httpContext.Request.Path.StartsWithSegments("/Payment", StringComparison.OrdinalIgnoreCase))
            return "ExternalGateway";
        return "Anonymous";
    }

    private static Guid ResolveCorrelationId(string? traceIdentifier)
    {
        if (Guid.TryParse(traceIdentifier, out var correlationId))
            return correlationId;

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.IsNullOrWhiteSpace(traceIdentifier) ? Guid.NewGuid().ToString("N") : traceIdentifier));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static string? ResolveEntityKey(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey();
        if (key == null)
            return null;

        return string.Join(",", key.Properties.Select(property =>
            $"{property.Name}={entry.Property(property.Name).CurrentValue ?? entry.Property(property.Name).OriginalValue}"));
    }

    private static long? ReadLong(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string propertyName)
    {
        var value = entry.Properties.FirstOrDefault(property => property.Metadata.Name == propertyName)?.CurrentValue;
        if (value == null)
            value = entry.Properties.FirstOrDefault(property => property.Metadata.Name == propertyName)?.OriginalValue;
        return value == null ? null : long.TryParse(value.ToString(), out var parsed) ? parsed : null;
    }

    private static Guid? ReadGuid(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string propertyName)
    {
        var property = entry.Properties.FirstOrDefault(item => item.Metadata.Name == propertyName);
        var value = property?.CurrentValue ?? property?.OriginalValue;
        return Guid.TryParse(value?.ToString(), out var parsed) ? parsed : null;
    }

    private static string? CaptureValues(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, bool current)
    {
        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in entry.Properties)
        {
            if (!current && entry.State == EntityState.Modified && !property.IsModified)
                continue;
            if (IsSensitiveProperty(property.Metadata.Name, entry.Metadata.ClrType.Name))
                continue;

            var value = current ? property.CurrentValue : property.OriginalValue;
            if (value == null || value is byte[] || value.GetType().IsClass && value is not string)
                continue;

            if (value is string text)
            {
                if (text.Length > 256)
                    continue;
                values[property.Metadata.Name] = text;
            }
            else if (value is DateTime dateTime)
                values[property.Metadata.Name] = dateTime.ToUniversalTime().ToString("O");
            else if (value is DateTimeOffset dateTimeOffset)
                values[property.Metadata.Name] = dateTimeOffset.ToUniversalTime().ToString("O");
            else if (value is Guid or decimal or int or long or short or bool or double or float or byte)
                values[property.Metadata.Name] = value;
        }

        return values.Count == 0 ? null : JsonSerializer.Serialize(values);
    }

    private static bool IsSensitiveProperty(string propertyName, string entityName)
    {
        var name = propertyName.ToLowerInvariant();
        if (name.Contains("password") || name.Contains("token") || name.Contains("secret") ||
            name.Contains("securitystamp") || name.Contains("email") || name.Contains("phone") ||
            name.Contains("address") || name.Contains("normalized") || name.Contains("connection") ||
            name.Contains("apikey") || name.Contains("credential") || name.Contains("twofactor"))
            return true;

        // Customer and user names are personal data; audit their stable IDs and
        // business changes without copying those names into the audit payload.
        return (entityName.Contains("Customer", StringComparison.OrdinalIgnoreCase) ||
                entityName.Contains("User", StringComparison.OrdinalIgnoreCase))
               && (name == "name" || name == "displayname" || name == "username");
    }

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AddAutomaticAuditRecords();
        EnsureAuditLogsAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AddAutomaticAuditRecords();
        EnsureAuditLogsAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ASP.NET Core Identity tables are kept in dbo; application tables retain
        // the schemas declared by the entity attributes (ss or dbo).
        modelBuilder.Entity<UserProfile>()
            .HasOne<IdentityUser<Guid>>()
            .WithOne()
            .HasForeignKey<UserProfile>(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        // A customer login is optional and one-to-one; Walk-in records remain unlinked.
        modelBuilder.Entity<Customer>()
            .HasOne<IdentityUser<Guid>>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<Customer>()
            .HasIndex(x => x.UserId)
            .IsUnique()
            .HasFilter("[UserId] IS NOT NULL");

        // The business has exactly one protected cash-only Walk-in customer.
        // Historical sales continue to reference the same system customer record.
        modelBuilder.Entity<Customer>()
            .HasIndex(x => x.IsWalkIn)
            .IsUnique()
            .HasFilter("[IsWalkIn] = 1");


        modelBuilder.Entity<CustomerReturnRequest>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequest>()
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey(x => x.OriginalSaleId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequest>()
            .HasOne<SalesReturn>()
            .WithMany()
            .HasForeignKey(x => x.ReturnDocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequest>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey(x => x.ReviewedByUserId)
            .HasPrincipalKey(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequest>()
            .HasIndex(x => new { x.CustomerId, x.RequestKey })
            .IsUnique();
        modelBuilder.Entity<CustomerReturnRequestLine>()
            .HasOne<CustomerReturnRequest>()
            .WithMany()
            .HasForeignKey(x => x.CustomerReturnRequestId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequestLine>()
            .HasOne<SaleLine>()
            .WithMany()
            .HasForeignKey(x => x.OriginalSaleLineId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerReturnRequestLine>()
            .HasIndex(x => new { x.CustomerReturnRequestId, x.OriginalSaleLineId })
            .IsUnique();

        modelBuilder.Entity<CustomerOrderRequest>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerOrderRequest>()
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey(x => x.ConvertedSaleId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerOrderRequest>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey(x => x.ReviewedByUserId)
            .HasPrincipalKey(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerOrderRequest>()
            .HasIndex(x => new { x.CustomerId, x.RequestKey })
            .IsUnique();
        modelBuilder.Entity<CustomerOrderRequestLine>()
            .HasOne<CustomerOrderRequest>()
            .WithMany()
            .HasForeignKey(x => x.CustomerOrderRequestId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerOrderRequestLine>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey(x => x.ProductId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<CustomerOrderRequestLine>()
            .HasIndex(x => new { x.CustomerOrderRequestId, x.ProductId })
            .IsUnique();

        modelBuilder.Entity<Payment>()
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey(x => x.AppliedToSaleId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<RefundObligation>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey(x => x.SourceDocumentId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<RefundObligation>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<RefundObligation>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey(x => x.CreatedByUserId)
            .HasPrincipalKey(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);
        modelBuilder.Entity<RefundObligation>()
            .HasIndex(x => x.SourceDocumentId).IsUnique();

        // FK_AccountAllocation_Credit
        modelBuilder.Entity<AccountAllocation>()
            .HasOne<AccountEntry>()
            .WithMany()
            .HasForeignKey("CreditEntryId")
            .HasPrincipalKey("AccountEntryId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountAllocation_Debit
        modelBuilder.Entity<AccountAllocation>()
            .HasOne<AccountEntry>()
            .WithMany()
            .HasForeignKey("DebitEntryId")
            .HasPrincipalKey("AccountEntryId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountAllocation_Request
        modelBuilder.Entity<AccountAllocation>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("RequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountAllocation_Reversed
        modelBuilder.Entity<AccountAllocation>()
            .HasOne<AccountAllocation>()
            .WithMany()
            .HasForeignKey("ReversesAllocationId")
            .HasPrincipalKey("AllocationId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountAllocation_User
        modelBuilder.Entity<AccountAllocation>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ActorUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountEntry_Customer
        modelBuilder.Entity<AccountEntry>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey("CustomerId")
            .HasPrincipalKey("CustomerId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountEntry_Posting
        modelBuilder.Entity<AccountEntry>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_AccountEntry_Supplier
        modelBuilder.Entity<AccountEntry>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("SupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Chat_User
        modelBuilder.Entity<AiChatLog>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("UserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ToolCall_Chat
        modelBuilder.Entity<AiToolCallLog>()
            .HasOne<AiChatLog>()
            .WithMany()
            .HasForeignKey("AiChatLogId")
            .HasPrincipalKey("AiChatLogId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ToolCall_Forecast
        modelBuilder.Entity<AiToolCallLog>()
            .HasOne<ForecastRun>()
            .WithMany()
            .HasForeignKey("ForecastRunId")
            .HasPrincipalKey("ForecastRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ToolCall_Posting
        modelBuilder.Entity<AiToolCallLog>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("SourcePostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ToolCall_Suggestion
        modelBuilder.Entity<AiToolCallLog>()
            .HasOne<ReorderSuggestion>()
            .WithMany()
            .HasForeignKey("SuggestionId")
            .HasPrincipalKey("SuggestionId")
            .OnDelete(DeleteBehavior.NoAction);

        // Per-user notification read state is independent of shared operational acknowledgement.
        modelBuilder.Entity<NotificationRead>(entity =>
        {
            entity.HasKey(x => new { x.AlertId, x.UserId });
            entity.ToTable("NotificationRead", "ss");
            entity.HasIndex(x => new { x.UserId, x.ReadUtc });
            entity.HasOne<Alert>().WithMany().HasForeignKey(x => x.AlertId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<UserProfile>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });

        // FK_Alert_Batch
        modelBuilder.Entity<Alert>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Alert_Job
        modelBuilder.Entity<Alert>()
            .HasOne<JobRun>()
            .WithMany()
            .HasForeignKey("JobRunId")
            .HasPrincipalKey("JobRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Alert_Product
        modelBuilder.Entity<Alert>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Alert_User
        modelBuilder.Entity<Alert>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("AcknowledgedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Approval_User
        modelBuilder.Entity<Approval>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ReviewedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Approval_Version
        modelBuilder.Entity<Approval>()
            .HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey("DocumentId", "VersionNo")
            .HasPrincipalKey("DocumentId", "VersionNo")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Actor
        modelBuilder.Entity<AuditLog>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ActorUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Document
        modelBuilder.Entity<AuditLog>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Import
        modelBuilder.Entity<AuditLog>()
            .HasOne<ImportBatch>()
            .WithMany()
            .HasForeignKey("ImportBatchId")
            .HasPrincipalKey("ImportBatchId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Job
        modelBuilder.Entity<AuditLog>()
            .HasOne<JobRun>()
            .WithMany()
            .HasForeignKey("JobRunId")
            .HasPrincipalKey("JobRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Posting
        modelBuilder.Entity<AuditLog>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_Product
        modelBuilder.Entity<AuditLog>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Audit_TargetUser
        modelBuilder.Entity<AuditLog>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("TargetUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Settings_User
        modelBuilder.Entity<BusinessSettings>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("UpdatedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Category_Parent
        modelBuilder.Entity<Category>()
            .HasOne<Category>()
            .WithMany()
            .HasForeignKey("ParentCategoryId")
            .HasPrincipalKey("CategoryId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Document_Request
        modelBuilder.Entity<Document>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("CreationRequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Document_User
        modelBuilder.Entity<Document>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("CreatedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_DocumentLine_Document
        modelBuilder.Entity<DocumentLine>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_DocumentLine_Import
        modelBuilder.Entity<DocumentLine>()
            .HasOne<ImportBatch>()
            .WithMany()
            .HasForeignKey("ImportBatchId")
            .HasPrincipalKey("ImportBatchId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_DocumentLine_Product
        modelBuilder.Entity<DocumentLine>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_DocumentVersion_Document
        modelBuilder.Entity<DocumentVersion>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_DocumentVersion_User
        modelBuilder.Entity<DocumentVersion>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("CapturedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Metric_Run
        modelBuilder.Entity<ForecastMetric>()
            .HasOne<ForecastRun>()
            .WithMany()
            .HasForeignKey("ForecastRunId")
            .HasPrincipalKey("ForecastRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Observation_Run
        modelBuilder.Entity<ForecastObservation>()
            .HasOne<ForecastRun>()
            .WithMany()
            .HasForeignKey("ForecastRunId")
            .HasPrincipalKey("ForecastRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ForecastPoint_Run
        modelBuilder.Entity<ForecastPoint>()
            .HasOne<ForecastRun>()
            .WithMany()
            .HasForeignKey("ForecastRunId")
            .HasPrincipalKey("ForecastRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Forecast_Job
        modelBuilder.Entity<ForecastRun>()
            .HasOne<JobRun>()
            .WithMany()
            .HasForeignKey("JobRunId")
            .HasPrincipalKey("JobRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Forecast_Product
        modelBuilder.Entity<ForecastRun>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRN_Document
        modelBuilder.Entity<GoodsReceipt>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRN_PO
        modelBuilder.Entity<GoodsReceipt>()
            .HasOne<PurchaseOrder>()
            .WithMany()
            .HasForeignKey("PurchaseOrderId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNLine_Batch
        modelBuilder.Entity<GoodsReceiptLine>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNLine_GRN
        modelBuilder.Entity<GoodsReceiptLine>()
            .HasOne<GoodsReceipt>()
            .WithMany()
            .HasForeignKey("DocumentId", "PurchaseOrderId")
            .HasPrincipalKey("DocumentId", "PurchaseOrderId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNLine_Line
        modelBuilder.Entity<GoodsReceiptLine>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("LineId", "DocumentId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNLine_POLine
        modelBuilder.Entity<GoodsReceiptLine>()
            .HasOne<PurchaseOrderLine>()
            .WithMany()
            .HasForeignKey("PurchaseOrderLineId", "PurchaseOrderId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<GoodsReceiptReversal>()
            .HasIndex(x => x.OriginalGoodsReceiptId)
            .IsUnique();

        // FK_GRNReversal_Document
        modelBuilder.Entity<GoodsReceiptReversal>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNReversal_Original
        modelBuilder.Entity<GoodsReceiptReversal>()
            .HasOne<GoodsReceipt>()
            .WithMany()
            .HasForeignKey("OriginalGoodsReceiptId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_GRNReversal_Posting
        modelBuilder.Entity<GoodsReceiptReversal>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId", "DocumentId")
            .HasPrincipalKey("PostingId", "DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // Warehouse-scoped stock transfer document endpoints.
        modelBuilder.Entity<StockChange>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<StockChange>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.DestinationWarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<StockChangeLine>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey(x => new { x.DestinationProductBatchId, x.ProductId })
            .HasPrincipalKey(x => new { x.ProductBatchId, x.ProductId })
            .OnDelete(DeleteBehavior.NoAction);

        // A document version may only be posted once, and retries use one idempotency key.
        modelBuilder.Entity<Posting>()
            .HasIndex(x => new { x.DocumentId, x.VersionNo })
            .IsUnique();

        modelBuilder.Entity<IdempotencyRequest>()
            .HasIndex(x => new { x.ActorUserId, x.Operation, x.RequestKey })
            .IsUnique();

        // FK_Request_User
        modelBuilder.Entity<IdempotencyRequest>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ActorUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Import_Confirmer
        modelBuilder.Entity<ImportBatch>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ConfirmedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Import_Creator
        modelBuilder.Entity<ImportBatch>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("CreatedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Import_Request
        modelBuilder.Entity<ImportBatch>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("RequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Job_Request
        modelBuilder.Entity<JobRun>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("RequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Job_User
        modelBuilder.Entity<JobRun>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("RequestedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Notification_Alert
        modelBuilder.Entity<NotificationDelivery>()
            .HasOne<Alert>()
            .WithMany()
            .HasForeignKey("AlertId")
            .HasPrincipalKey("AlertId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Notification_Job
        modelBuilder.Entity<NotificationDelivery>()
            .HasOne<JobRun>()
            .WithMany()
            .HasForeignKey("JobRunId")
            .HasPrincipalKey("JobRunId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_OpeningAccount_Customer
        modelBuilder.Entity<OpeningAccountBalance>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey("CustomerId")
            .HasPrincipalKey("CustomerId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_OpeningAccount_Document
        modelBuilder.Entity<OpeningAccountBalance>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_OpeningAccount_Import
        modelBuilder.Entity<OpeningAccountBalance>()
            .HasOne<ImportBatch>()
            .WithMany()
            .HasForeignKey("ImportBatchId")
            .HasPrincipalKey("ImportBatchId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_OpeningAccount_Supplier
        modelBuilder.Entity<OpeningAccountBalance>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("SupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<OpeningAccountBalance>()
            .HasIndex(x => x.CustomerId)
            .IsUnique()
            .HasFilter("[CustomerId] IS NOT NULL");

        modelBuilder.Entity<OpeningAccountBalance>()
            .HasIndex(x => x.SupplierId)
            .IsUnique()
            .HasFilter("[SupplierId] IS NOT NULL");

        // FK_Payment_Customer
        modelBuilder.Entity<Payment>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey("CustomerId")
            .HasPrincipalKey("CustomerId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Payment_Document
        modelBuilder.Entity<Payment>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Payment_PO
        modelBuilder.Entity<Payment>()
            .HasOne<PurchaseOrder>()
            .WithMany()
            .HasForeignKey("PurchaseOrderId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Payment_Supplier
        modelBuilder.Entity<Payment>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("SupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<PaymentReversal>()
            .HasIndex(x => x.OriginalPaymentId)
            .IsUnique();

        // FK_PaymentReversal_Document
        modelBuilder.Entity<PaymentReversal>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PaymentReversal_Original
        modelBuilder.Entity<PaymentReversal>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey("OriginalPaymentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PaymentReversal_Posting
        modelBuilder.Entity<PaymentReversal>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId", "DocumentId")
            .HasPrincipalKey("PostingId", "DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PaymentSettlement_Payment
        modelBuilder.Entity<PaymentSettlementEvent>()
            .HasOne<Payment>()
            .WithMany()
            .HasForeignKey("PaymentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PaymentSettlement_User
        modelBuilder.Entity<PaymentSettlementEvent>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("RecordedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Posting_Request
        modelBuilder.Entity<Posting>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("RequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Posting_User
        modelBuilder.Entity<Posting>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ActorUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Posting_Version
        modelBuilder.Entity<Posting>()
            .HasOne<DocumentVersion>()
            .WithMany()
            .HasForeignKey("DocumentId", "VersionNo")
            .HasPrincipalKey("DocumentId", "VersionNo")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Product_Category
        modelBuilder.Entity<Product>()
            .HasOne<Category>()
            .WithMany()
            .HasForeignKey("CategoryId")
            .HasPrincipalKey("CategoryId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Product_Supplier
        modelBuilder.Entity<Product>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("PreferredSupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Batch_Product
        modelBuilder.Entity<ProductBatch>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ProductBalance_Posting
        modelBuilder.Entity<ProductStockBalance>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("LastPostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ProductBalance_Product
        modelBuilder.Entity<ProductStockBalance>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PO_ClosingUser
        modelBuilder.Entity<PurchaseOrder>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ClosedOrCancelledByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PO_Document
        modelBuilder.Entity<PurchaseOrder>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_PO_Supplier
        modelBuilder.Entity<PurchaseOrder>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("SupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_POLine_Line
        modelBuilder.Entity<PurchaseOrderLine>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("LineId", "DocumentId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_POLine_PO
        modelBuilder.Entity<PurchaseOrderLine>()
            .HasOne<PurchaseOrder>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Suggestion_Forecast
        modelBuilder.Entity<ReorderSuggestion>()
            .HasOne<ForecastRun>()
            .WithMany()
            .HasForeignKey("ForecastRunId", "ProductId")
            .HasPrincipalKey("ForecastRunId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Suggestion_OutcomeUser
        modelBuilder.Entity<ReorderSuggestion>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("OutcomeByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Suggestion_Product
        modelBuilder.Entity<ReorderSuggestion>()
            .HasOne<Product>()
            .WithMany()
            .HasForeignKey("ProductId")
            .HasPrincipalKey("ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Suggestion_Supplier
        modelBuilder.Entity<ReorderSuggestion>()
            .HasOne<Supplier>()
            .WithMany()
            .HasForeignKey("SupplierId")
            .HasPrincipalKey("SupplierId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Sale_Customer
        modelBuilder.Entity<Sale>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey("CustomerId")
            .HasPrincipalKey("CustomerId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Sale_Document
        modelBuilder.Entity<Sale>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_SaleAllocation_Batch
        modelBuilder.Entity<SaleBatchAllocation>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_SaleAllocation_Line
        modelBuilder.Entity<SaleBatchAllocation>()
            .HasOne<SaleLine>()
            .WithMany()
            .HasForeignKey("SaleLineId", "SaleId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_SaleLine_Line
        modelBuilder.Entity<SaleLine>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("LineId", "DocumentId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_SaleLine_Sale
        modelBuilder.Entity<SaleLine>()
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Return_Document
        modelBuilder.Entity<SalesReturn>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Return_Sale
        modelBuilder.Entity<SalesReturn>()
            .HasOne<Sale>()
            .WithMany()
            .HasForeignKey("OriginalSaleId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_SalesReturn_Posting
        modelBuilder.Entity<SalesReturn>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId", "DocumentId")
            .HasPrincipalKey("PostingId", "DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ReturnLine_Allocation
        modelBuilder.Entity<SalesReturnLine>()
            .HasOne<SaleBatchAllocation>()
            .WithMany()
            .HasForeignKey("OriginalAllocationId", "OriginalSaleId", "ProductId")
            .HasPrincipalKey("AllocationId", "SaleId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ReturnLine_Line
        modelBuilder.Entity<SalesReturnLine>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("LineId", "DocumentId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_ReturnLine_Return
        modelBuilder.Entity<SalesReturnLine>()
            .HasOne<SalesReturn>()
            .WithMany()
            .HasForeignKey("DocumentId", "OriginalSaleId")
            .HasPrincipalKey("DocumentId", "OriginalSaleId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockBalance_Batch
        modelBuilder.Entity<StockBalance>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockBalance_Posting
        modelBuilder.Entity<StockBalance>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("LastPostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockChange_Document
        modelBuilder.Entity<StockChange>()
            .HasOne<Document>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockChangeLine_Batch
        modelBuilder.Entity<StockChangeLine>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockChangeLine_Header
        modelBuilder.Entity<StockChangeLine>()
            .HasOne<StockChange>()
            .WithMany()
            .HasForeignKey("DocumentId")
            .HasPrincipalKey("DocumentId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_StockChangeLine_Line
        modelBuilder.Entity<StockChangeLine>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("LineId", "DocumentId", "ProductId")
            .HasPrincipalKey("LineId", "DocumentId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Movement_Batch
        modelBuilder.Entity<StockMovement>()
            .HasOne<ProductBatch>()
            .WithMany()
            .HasForeignKey("ProductBatchId", "ProductId")
            .HasPrincipalKey("ProductBatchId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Movement_Posting
        modelBuilder.Entity<StockMovement>()
            .HasOne<Posting>()
            .WithMany()
            .HasForeignKey("PostingId")
            .HasPrincipalKey("PostingId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Movement_Reversed
        modelBuilder.Entity<StockMovement>()
            .HasOne<StockMovement>()
            .WithMany()
            .HasForeignKey("ReversesMovementId")
            .HasPrincipalKey("StockMovementId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Movement_Source
        modelBuilder.Entity<StockMovement>()
            .HasOne<DocumentLine>()
            .WithMany()
            .HasForeignKey("SourceLineId", "ProductId")
            .HasPrincipalKey("LineId", "ProductId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Conversion_POLine
        modelBuilder.Entity<SuggestionConversion>()
            .HasOne<PurchaseOrderLine>()
            .WithMany()
            .HasForeignKey("PurchaseOrderLineId")
            .HasPrincipalKey("LineId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Conversion_ReleaseUser
        modelBuilder.Entity<SuggestionConversion>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey("ReleasedByUserId")
            .HasPrincipalKey("UserId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Conversion_Request
        modelBuilder.Entity<SuggestionConversion>()
            .HasOne<IdempotencyRequest>()
            .WithMany()
            .HasForeignKey("RequestId")
            .HasPrincipalKey("RequestId")
            .OnDelete(DeleteBehavior.NoAction);

        // FK_Conversion_Suggestion
        modelBuilder.Entity<SuggestionConversion>()
            .HasOne<ReorderSuggestion>()
            .WithMany()
            .HasForeignKey("SuggestionId", "OpportunityKey")
            .HasPrincipalKey("SuggestionId", "OpportunityKey")
            .OnDelete(DeleteBehavior.NoAction);

        // Warehouse ownership and user assignment are explicit domain relationships.
        modelBuilder.Entity<Warehouse>()
            .HasIndex(x => x.Code)
            .IsUnique();

        modelBuilder.Entity<Warehouse>()
            .Property(x => x.IsActive)
            .HasDefaultValue(true);

        modelBuilder.Entity<Warehouse>()
            .Property(x => x.CreatedUtc)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        modelBuilder.Entity<WarehouseUserAssignment>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WarehouseUserAssignment>()
            .HasOne<UserProfile>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .HasPrincipalKey(x => x.UserId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<WarehouseUserAssignment>()
            .HasIndex(x => x.UserId)
            .IsUnique()
            .HasFilter("[IsPrimary] = 1");

        modelBuilder.Entity<WarehouseUserAssignment>()
            .Property(x => x.IsPrimary)
            .HasDefaultValue(false);

        modelBuilder.Entity<WarehouseUserAssignment>()
            .Property(x => x.AssignedUtc)
            .HasDefaultValueSql("SYSUTCDATETIME()");

        modelBuilder.Entity<ProductBatch>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<ProductStockBalance>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<PurchaseOrder>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        modelBuilder.Entity<Sale>()
            .HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(x => x.WarehouseId)
            .OnDelete(DeleteBehavior.NoAction);

        // Database-level CHECK constraints for core inventory & pricing invariants.
        modelBuilder.Entity<ProductStockBalance>()
            .ToTable(t => t.HasCheckConstraint(
                "CK_ProductStockBalance_Quantity_NonNegative",
                "[Quantity] >= 0"));

        modelBuilder.Entity<StockBalance>()
            .ToTable(t => t.HasCheckConstraint(
                "CK_StockBalance_Quantity_NonNegative",
                "[Quantity] >= 0"));

        modelBuilder.Entity<Product>()
            .ToTable(t => t.HasCheckConstraint(
                "CK_Product_Prices_NonNegative",
                "[SellingUnitPrice] >= 0 AND [DefaultPurchaseUnitCost] >= 0 AND [ManualReorderPoint] >= 0"));

        modelBuilder.Entity<SaleLine>()
            .ToTable(t => t.HasCheckConstraint(
                "CK_SaleLine_Quantity_Positive",
                "[Quantity] > 0"));

        modelBuilder.Entity<PurchaseOrderLine>()
            .ToTable(t => t.HasCheckConstraint(
                "CK_PurchaseOrderLine_OrderedQuantity_Positive",
                "[OrderedQuantity] > 0"));

    }
}
