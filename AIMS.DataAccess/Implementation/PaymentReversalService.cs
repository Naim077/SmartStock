using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public sealed record PaymentReversalResult(
    bool Succeeded,
    bool AlreadyReversed,
    long? ReversalDocumentId,
    string Message)
{
    public static PaymentReversalResult Success(long documentId, bool alreadyReversed = false) =>
        new(true, alreadyReversed, documentId,
            alreadyReversed ? "This payment has already been reversed." : "Payment reversal posted. The original ledger allocations were reversed.");

    public static PaymentReversalResult Failure(string message) =>
        new(false, false, null, message);
}

/// <summary>
/// Creates an auditable compensating posting for a paid customer receipt or supplier payment.
/// The original payment and allocations are never deleted.
/// </summary>
public sealed class PaymentReversalService
{
    private const string Operation = "payment.reverse";

    private readonly ApplicationDbContext _db;

    public PaymentReversalService(ApplicationDbContext db) => _db = db;

    public async Task<PaymentReversalResult> ReverseAsync(long paymentId, Guid actorId, string reason)
    {
        if (paymentId <= 0 || actorId == Guid.Empty)
            return PaymentReversalResult.Failure("The payment reversal request is invalid.");

        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length < 3 || reason.Length > 500)
            return PaymentReversalResult.Failure("Enter a reversal reason between 3 and 500 characters.");

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var originalDocument = await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}")
                .SingleOrDefaultAsync();
            var payment = await _db.Payments.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Payment] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}")
                .SingleOrDefaultAsync();

            if (originalDocument == null || payment == null ||
                originalDocument.DocumentKind != "Payment")
                return await FailAsync(tx, "The original payment could not be found.");

            var existingReversal = await _db.PaymentReversals.AsNoTracking()
                .SingleOrDefaultAsync(x => x.OriginalPaymentId == paymentId);
            if (existingReversal != null)
            {
                await tx.CommitAsync();
                return PaymentReversalResult.Success(existingReversal.DocumentId, alreadyReversed: true);
            }

            if (!string.Equals(originalDocument.Status, "Paid", StringComparison.OrdinalIgnoreCase))
                return await FailAsync(tx, "Only a fully paid and posted payment can be reversed.");

            if (payment.PaymentKind is not ("CustomerReceipt" or "SupplierPayment"))
                return await FailAsync(tx, "Only customer receipts and supplier payments can be reversed.");

            if (payment.PaymentKind == "CustomerReceipt" &&
                await _db.RefundObligations.AnyAsync(x => x.SourceDocumentId == paymentId))
                return await FailAsync(tx, "This payment has a refund obligation. Resolve that refund obligation before attempting a payment reversal.");

            var originalPosting = await _db.Postings.SingleOrDefaultAsync(x =>
                x.DocumentId == paymentId && x.VersionNo == originalDocument.CurrentVersionNo);
            if (originalPosting == null)
                return await FailAsync(tx, "The original payment posting is missing.");

            var isCustomerReceipt = payment.PaymentKind == "CustomerReceipt";
            var expectedSide = isCustomerReceipt ? "Credit" : "Debit";
            var settlementEntry = await _db.AccountEntries.FromSqlInterpolated(
                $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK, HOLDLOCK) WHERE [PostingId] = {originalPosting.PostingId} AND [EntryKind] = {payment.PaymentKind} AND [Side] = {expectedSide}")
                .SingleOrDefaultAsync();

            if (settlementEntry == null ||
                (isCustomerReceipt && settlementEntry.CustomerId != payment.CustomerId) ||
                (!isCustomerReceipt && settlementEntry.SupplierId != payment.SupplierId))
                return await FailAsync(tx, "The original settlement ledger entry is missing or does not match the payment.");

            if (payment.Amount != settlementEntry.Amount)
                return await FailAsync(tx, "The recorded payment amount does not match its posted ledger entry. Reconcile the payment before reversal.");

            List<AccountAllocation> originalAllocations;
            if (isCustomerReceipt)
            {
                originalAllocations = await _db.AccountAllocations
                    .FromSqlInterpolated(
                        $"SELECT * FROM [ss].[AccountAllocation] WITH (UPDLOCK, HOLDLOCK) WHERE [CreditEntryId] = {settlementEntry.AccountEntryId} AND [ReversesAllocationId] IS NULL")
                    .OrderBy(x => x.AllocationId)
                    .ToListAsync();
            }
            else
            {
                originalAllocations = await _db.AccountAllocations
                    .FromSqlInterpolated(
                        $"SELECT * FROM [ss].[AccountAllocation] WITH (UPDLOCK, HOLDLOCK) WHERE [DebitEntryId] = {settlementEntry.AccountEntryId} AND [ReversesAllocationId] IS NULL")
                    .OrderBy(x => x.AllocationId)
                    .ToListAsync();
            }

            if (originalAllocations.Count == 0 ||
                originalAllocations.Any(x => x.Amount <= 0m) ||
                Money(originalAllocations.Sum(x => x.Amount)) != settlementEntry.Amount)
                return await FailAsync(tx, "The original payment is not fully allocated or its allocations do not match the payment amount.");

            var allocationIds = originalAllocations.Select(x => x.AllocationId).ToArray();
            if (await _db.AccountAllocations.AnyAsync(x =>
                x.ReversesAllocationId.HasValue && allocationIds.Contains(x.ReversesAllocationId.Value)))
                return await FailAsync(tx, "One or more original payment allocations have already been reversed.");

            var requestKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{actorId}|{Operation}|{paymentId}"));
            var requestKey = new Guid(requestKeyBytes.AsSpan(0, 16));
            var payload = $"{paymentId}|{payment.PaymentKind}|{settlementEntry.Amount:0.00}|{reason}";
            var payloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));

            var request = await _db.IdempotencyRequests.FromSqlInterpolated(
                $"SELECT * FROM [ss].[IdempotencyRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [ActorUserId] = {actorId} AND [Operation] = {Operation} AND [RequestKey] = {requestKey}")
                .SingleOrDefaultAsync();
            if (request != null)
            {
                if (!CryptographicOperations.FixedTimeEquals(request.PayloadHash, payloadHash))
                    return await FailAsync(tx, "This reversal request key was already used with different details.");
                if (request.RequestStatus == "Completed")
                {
                    var previous = await _db.PaymentReversals.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.OriginalPaymentId == paymentId);
                    if (previous != null)
                    {
                        await tx.CommitAsync();
                        return PaymentReversalResult.Success(previous.DocumentId, alreadyReversed: true);
                    }
                }
                return await FailAsync(tx, "A previous reversal request is still being processed.");
            }

            request = new IdempotencyRequest
            {
                ActorUserId = actorId,
                Operation = Operation,
                RequestKey = requestKey,
                PayloadHash = payloadHash,
                RequestStatus = "InProgress",
                CreatedUtc = DateTime.UtcNow
            };
            _db.IdempotencyRequests.Add(request);
            await _db.SaveChangesAsync();

            var now = DateTime.UtcNow;
            var reversalDocument = new Document
            {
                DocumentKind = "PaymentReversal",
                DocumentNo = $"PAY-REV-{paymentId}",
                Status = "Posted",
                CurrentVersionNo = 1,
                CurrencyCode = originalDocument.CurrencyCode,
                CreatedByUserId = actorId,
                CreationRequestId = request.RequestId,
                CreatedUtc = now
            };
            _db.Documents.Add(reversalDocument);
            await _db.SaveChangesAsync();

            var snapshot = JsonSerializer.Serialize(new
            {
                reversalDocument.DocumentId,
                reversalDocument.DocumentKind,
                reversalDocument.CurrentVersionNo,
                OriginalPaymentId = paymentId,
                payment.PaymentKind,
                settlementEntry.Amount,
                Reason = reason
            });
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = reversalDocument.DocumentId,
                VersionNo = reversalDocument.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)),
                SnapshotJson = snapshot,
                CapturedByUserId = actorId,
                CapturedUtc = now
            });

            var posting = new Posting
            {
                DocumentId = reversalDocument.DocumentId,
                VersionNo = reversalDocument.CurrentVersionNo,
                RequestId = request.RequestId,
                ActorUserId = actorId,
                PostedUtc = now,
                BusinessDate = BangladeshTime.Today,
                CorrelationId = Guid.NewGuid()
            };
            _db.Postings.Add(posting);
            await _db.SaveChangesAsync();

            var reversalEntry = new AccountEntry
            {
                PostingId = posting.PostingId,
                CustomerId = payment.CustomerId,
                SupplierId = payment.SupplierId,
                EntryKind = isCustomerReceipt ? "CustomerReceiptReversal" : "SupplierPaymentReversal",
                Side = isCustomerReceipt ? "Debit" : "Credit",
                Amount = settlementEntry.Amount
            };
            _db.AccountEntries.Add(reversalEntry);
            await _db.SaveChangesAsync();

            foreach (var allocation in originalAllocations)
            {
                _db.AccountAllocations.Add(new AccountAllocation
                {
                    CreditEntryId = allocation.CreditEntryId,
                    DebitEntryId = allocation.DebitEntryId,
                    Amount = allocation.Amount,
                    AllocationKind = "PaymentReversal",
                    ReversesAllocationId = allocation.AllocationId,
                    RequestId = request.RequestId,
                    ActorUserId = actorId,
                    AllocatedUtc = now,
                    Reason = reason
                });
            }

            _db.PaymentReversals.Add(new PaymentReversal
            {
                DocumentId = reversalDocument.DocumentId,
                OriginalPaymentId = paymentId,
                PostingId = posting.PostingId,
                Reason = reason
            });

            _db.Approvals.Add(new Approval
            {
                DocumentId = reversalDocument.DocumentId,
                VersionNo = reversalDocument.CurrentVersionNo,
                Purpose = "PaymentReversal",
                Decision = "Approved",
                Reason = reason,
                ReviewedByUserId = actorId,
                ReviewedUtc = now
            });

            originalDocument.Status = "Reversed";
            var eventNo = (await _db.PaymentSettlementEvents
                .Where(x => x.PaymentId == paymentId)
                .Select(x => (int?)x.EventNo)
                .MaxAsync()) ?? 0;
            _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
            {
                PaymentId = paymentId,
                EventNo = eventNo + 1,
                SettlementStatus = "Reversed",
                ExternalReference = payment.ExternalReference ?? originalDocument.DocumentNo,
                EvidenceReference = reason,
                RecordedByUserId = actorId,
                RecordedUtc = now
            });

            request.RequestStatus = "Completed";
            request.CompletedUtc = now;
            request.ResultJson = JsonSerializer.Serialize(new
            {
                ReversalDocumentId = reversalDocument.DocumentId,
                OriginalPaymentId = paymentId,
                posting.PostingId
            });

            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return PaymentReversalResult.Success(reversalDocument.DocumentId);
        }
        catch (Exception)
        {
            return await FailAsync(tx,
                "Payment reversal failed. No ledger or allocation changes were committed.");
        }
    }

    private async Task<PaymentReversalResult> FailAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        string message)
    {
        await transaction.RollbackAsync();
        _db.ChangeTracker.Clear();
        return PaymentReversalResult.Failure(message);
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
