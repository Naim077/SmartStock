using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Services;

/// <summary>
/// Owns the Available -> Reserved -> (sale issue or release) customer-checkout
/// stock lifecycle. All bucket changes are made under a serializable transaction.
/// </summary>
public sealed class CustomerCheckoutReservationService
{
    private const string Available = "Available";
    private const string Reserved = "Reserved";
    private readonly ApplicationDbContext _db;
    private readonly ILogger<CustomerCheckoutReservationService> _logger;

    public CustomerCheckoutReservationService(
        ApplicationDbContext db,
        ILogger<CustomerCheckoutReservationService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<bool> IsCheckoutSaleAsync(long saleId)
    {
        var references = await (
            from saleLine in _db.SaleLines.AsNoTracking()
            join documentLine in _db.DocumentLines.AsNoTracking()
                on saleLine.LineId equals documentLine.LineId
            where saleLine.DocumentId == saleId
            select documentLine.SourceReference)
            .ToListAsync();

        return references.Any(value => CheckoutReservationSnapshot.TryParse(value) != null);
    }

    public async Task<bool> ReleaseForSaleAsync(
        long saleId,
        string reason,
        string paymentStatus)
    {
        if (paymentStatus is not ("Failed" or "Cancelled" or "Expired" or "RefundDue"))
            throw new ArgumentOutOfRangeException(nameof(paymentStatus));

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var saleDocument = await _db.Documents
                .FromSqlInterpolated(
                    $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {saleId}")
                .SingleOrDefaultAsync();

            if (saleDocument == null || saleDocument.DocumentKind != "Sale" ||
                !string.Equals(saleDocument.Status, "Draft", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync();
                return false;
            }

            var sale = await _db.Sales
                .FromSqlInterpolated(
                    $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {saleId}")
                .SingleOrDefaultAsync();
            if (sale == null)
            {
                await tx.RollbackAsync();
                return false;
            }

            var saleLines = await _db.SaleLines
                .Where(x => x.DocumentId == saleId)
                .OrderBy(x => x.LineId)
                .ToListAsync();
            if (saleLines.Count == 0)
            {
                await tx.RollbackAsync();
                return false;
            }

            var lineIds = saleLines.Select(x => x.LineId).ToArray();
            var documentLines = await _db.DocumentLines
                .Where(x => lineIds.Contains(x.LineId))
                .ToDictionaryAsync(x => x.LineId);

            // Use the same aggregate-before-batch lock order as checkout and sale posting.
            foreach (var productId in saleLines.Select(x => x.ProductId).Distinct().OrderBy(x => x))
            {
                await _db.ProductStockBalances
                    .FromSqlInterpolated(
                        $"SELECT * FROM [ss].[ProductStockBalance] WITH (UPDLOCK, HOLDLOCK) WHERE [WarehouseId] = {sale.WarehouseId} AND [ProductId] = {productId}")
                    .SingleOrDefaultAsync();
            }

            var changes = new List<ReleaseMovement>();
            foreach (var saleLine in saleLines)
            {
                if (!documentLines.TryGetValue(saleLine.LineId, out var documentLine))
                    throw new InvalidOperationException($"Checkout sale line {saleLine.LineId} has no document line.");

                var snapshot = CheckoutReservationSnapshot.TryParse(documentLine.SourceReference);
                if (snapshot == null)
                    throw new InvalidOperationException("A checkout sale contains a malformed reservation snapshot.");
                if (snapshot.Status != "Reserved")
                {
                    await tx.RollbackAsync();
                    return false;
                }
                if (snapshot.Allocations.Count == 0 ||
                    snapshot.Allocations.Any(x => x.ProductBatchId <= 0 || x.Quantity <= 0m) ||
                    Math.Abs(snapshot.Allocations.Sum(x => x.Quantity) - saleLine.Quantity) > 0.01m)
                    throw new InvalidOperationException("Checkout reservation quantities do not match the sale line.");

                foreach (var allocation in snapshot.Allocations)
                {
                    var available = await GetBucketAsync(
                        allocation.ProductBatchId, Available, saleLine.ProductId);
                    var reserved = await GetBucketAsync(
                        allocation.ProductBatchId, Reserved, saleLine.ProductId);
                    if (reserved.Quantity < allocation.Quantity)
                        throw new InvalidOperationException(
                            $"Reserved bucket {allocation.ProductBatchId} is lower than the checkout reservation.");

                    reserved.Quantity = Money(reserved.Quantity - allocation.Quantity);
                    reserved.MovementVersion++;
                    available.Quantity = Money(available.Quantity + allocation.Quantity);
                    available.MovementVersion++;
                    changes.Add(new ReleaseMovement(
                        saleLine.ProductId, allocation.ProductBatchId, allocation.Quantity));
                }

                snapshot.Status = "Released";
                snapshot.ReleaseReason = string.IsNullOrWhiteSpace(reason)
                    ? "Customer checkout ended."
                    : reason.Trim();
                documentLine.SourceReference = snapshot.Serialize();
            }

            var now = DateTime.UtcNow;
            var normalizedReason = string.IsNullOrWhiteSpace(reason)
                ? "Customer checkout ended."
                : reason.Trim();
            var payload = JsonSerializer.Serialize(new
            {
                SaleDocumentId = saleId,
                PaymentStatus = paymentStatus,
                Reason = normalizedReason,
                Lines = changes
            });
            var payloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            var releaseRequest = new IdempotencyRequest
            {
                ActorUserId = saleDocument.CreatedByUserId,
                Operation = "customer.checkout.release",
                RequestKey = new Guid(payloadHash.AsSpan(0, 16)),
                PayloadHash = payloadHash,
                RequestStatus = "InProgress",
                CreatedUtc = now
            };
            _db.IdempotencyRequests.Add(releaseRequest);
            await _db.SaveChangesAsync();

            var releaseDocumentNo = $"CRL-{saleId}-{Guid.NewGuid():N}";
            var releaseDocument = new Document
            {
                DocumentKind = "CheckoutReservationRelease",
                DocumentNo = releaseDocumentNo[..Math.Min(40, releaseDocumentNo.Length)],
                Status = "Posted",
                CurrentVersionNo = 1,
                CurrencyCode = saleDocument.CurrencyCode,
                CreatedByUserId = saleDocument.CreatedByUserId,
                CreatedUtc = now,
                CreationRequestId = releaseRequest.RequestId
            };
            _db.Documents.Add(releaseDocument);
            await _db.SaveChangesAsync();

            var releaseLines = new List<DocumentLine>();
            short lineNumber = 1;
            foreach (var change in changes)
            {
                releaseLines.Add(new DocumentLine
                {
                    DocumentId = releaseDocument.DocumentId,
                    LineNumber = lineNumber++,
                    ProductId = change.ProductId,
                    SourceReference = $"CheckoutRelease:{saleId}"
                });
            }
            _db.DocumentLines.AddRange(releaseLines);
            await _db.SaveChangesAsync();

            var releaseSnapshot = JsonSerializer.Serialize(new
            {
                releaseDocument.DocumentId,
                releaseDocument.DocumentKind,
                releaseDocument.DocumentNo,
                releaseDocument.CurrentVersionNo,
                SaleDocumentId = saleId,
                Reason = normalizedReason,
                Lines = changes
            });
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = releaseDocument.DocumentId,
                VersionNo = releaseDocument.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(releaseSnapshot)),
                SnapshotJson = releaseSnapshot,
                CapturedByUserId = saleDocument.CreatedByUserId,
                CapturedUtc = now
            });

            var releasePosting = new Posting
            {
                DocumentId = releaseDocument.DocumentId,
                VersionNo = releaseDocument.CurrentVersionNo,
                RequestId = releaseRequest.RequestId,
                ActorUserId = saleDocument.CreatedByUserId,
                PostedUtc = now,
                BusinessDate = BangladeshTime.Today,
                CorrelationId = new Guid(payloadHash.AsSpan(0, 16))
            };
            _db.Postings.Add(releasePosting);
            await _db.SaveChangesAsync();

            foreach (var change in changes)
            {
                var reservedBalance = await GetBucketAsync(
                    change.ProductBatchId, Reserved, change.ProductId);
                var availableBalance = await GetBucketAsync(
                    change.ProductBatchId, Available, change.ProductId);
                reservedBalance.LastPostingId = releasePosting.PostingId;
                availableBalance.LastPostingId = releasePosting.PostingId;
            }

            for (var index = 0; index < changes.Count; index++)
            {
                var change = changes[index];
                var line = releaseLines[index];
                _db.StockMovements.Add(new StockMovement
                {
                    PostingId = releasePosting.PostingId,
                    SourceLineId = line.LineId,
                    ProductId = change.ProductId,
                    ProductBatchId = change.ProductBatchId,
                    Bucket = Reserved,
                    MovementKind = "CustomerCheckoutRelease",
                    QuantityDelta = -change.Quantity,
                    ValueDelta = 0m,
                    Reason = normalizedReason
                });
                _db.StockMovements.Add(new StockMovement
                {
                    PostingId = releasePosting.PostingId,
                    SourceLineId = line.LineId,
                    ProductId = change.ProductId,
                    ProductBatchId = change.ProductBatchId,
                    Bucket = Available,
                    MovementKind = "CustomerCheckoutRelease",
                    QuantityDelta = change.Quantity,
                    ValueDelta = 0m,
                    Reason = normalizedReason
                });
            }

            // Only outstanding attempts are transitioned. A verified callback
            // that already posted the sale wins the sale-document lock and cannot
            // be undone by a late failure/cancel callback.
            var paymentRows = await (
                from payment in _db.Payments
                join paymentDocument in _db.Documents
                    on payment.DocumentId equals paymentDocument.DocumentId
                where payment.AppliedToSaleId == saleId &&
                      payment.Method == "SSLCommerz" &&
                      payment.PaymentKind == "CustomerReceipt" &&
                      (paymentDocument.Status == "Pending" ||
                       paymentDocument.Status == "Initiated" ||
                       paymentDocument.Status == "HeldForReview")
                select new { Payment = payment, Document = paymentDocument })
                .ToListAsync();

            foreach (var row in paymentRows)
            {
                var eventNo = (await _db.PaymentSettlementEvents
                    .Where(x => x.PaymentId == row.Payment.DocumentId)
                    .Select(x => (int?)x.EventNo)
                    .MaxAsync()) ?? 0;
                var wasHeldForReview = row.Document.Status == "HeldForReview";
                if (!wasHeldForReview)
                    row.Document.Status = paymentStatus;
                _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
                {
                    PaymentId = row.Payment.DocumentId,
                    EventNo = eventNo + 1,
                    SettlementStatus = wasHeldForReview ? "HeldForReview" : paymentStatus,
                    ExternalReference = row.Payment.ExternalReference,
                    EvidenceReference = normalizedReason,
                    RecordedByUserId = row.Document.CreatedByUserId,
                    RecordedUtc = now
                });
            }

            saleDocument.Status = "Cancelled";
            releaseRequest.RequestStatus = "Completed";
            releaseRequest.CompletedUtc = now;
            releaseRequest.ResultJson = JsonSerializer.Serialize(new
            {
                ReleaseDocumentId = releaseDocument.DocumentId,
                SaleDocumentId = saleId,
                ReleasedBatchLines = changes.Count,
                PaymentStatus = paymentStatus
            });

            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return true;
        }
        catch (Exception exception)
        {
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            _logger.LogError(
                exception,
                "Failed to release customer checkout reservation for sale {SaleId}.",
                saleId);
            return false;
        }
    }

    public async Task<int> ReleaseExpiredAsync()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-30);
        var saleIds = await (
            from payment in _db.Payments.AsNoTracking()
            join paymentDocument in _db.Documents.AsNoTracking()
                on payment.DocumentId equals paymentDocument.DocumentId
            where payment.Method == "SSLCommerz" &&
                  payment.PaymentKind == "CustomerReceipt" &&
                  payment.AppliedToSaleId.HasValue &&
                  (paymentDocument.Status == "Pending" ||
                   paymentDocument.Status == "Initiated" ||
                   paymentDocument.Status == "HeldForReview") &&
                  paymentDocument.CreatedUtc <= cutoff
            orderby paymentDocument.CreatedUtc
            select payment.AppliedToSaleId!.Value)
            .Distinct()
            .Take(100)
            .ToListAsync();

        var released = 0;
        foreach (var saleId in saleIds)
        {
            if (await ReleaseForSaleAsync(
                    saleId,
                    "SSLCommerz checkout reservation expired after 30 minutes.",
                    "Expired"))
                released++;
        }

        return released;
    }

    private async Task<StockBalance> GetBucketAsync(long batchId, string bucket, long productId)
    {
        var balance = await _db.StockBalances
            .FromSqlInterpolated(
                $"SELECT * FROM [ss].[StockBalance] WITH (UPDLOCK, HOLDLOCK) WHERE [ProductBatchId] = {batchId} AND [Bucket] = {bucket}")
            .SingleOrDefaultAsync();
        if (balance != null)
            return balance;

        balance = new StockBalance
        {
            ProductBatchId = batchId,
            ProductId = productId,
            Bucket = bucket,
            Quantity = 0m,
            MovementVersion = 0
        };
        _db.StockBalances.Add(balance);
        return balance;
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed record ReleaseMovement(long ProductId, long ProductBatchId, decimal Quantity);
}
