using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public sealed class CustomerPaymentPostingResult
{
    public bool Succeeded { get; init; }
    public bool AlreadyProcessed { get; init; }
    public string Status { get; init; } = "Failed";
    public string Message { get; init; } = string.Empty;

    public static CustomerPaymentPostingResult Failure(string message) =>
        new() { Succeeded = false, Status = "Failed", Message = message };

    public static CustomerPaymentPostingResult Success(string status, string message, bool alreadyProcessed = false) =>
        new() { Succeeded = true, Status = status, Message = message, AlreadyProcessed = alreadyProcessed };
}

/// <summary>
/// Posts a server-validated SSLCommerz customer receipt to the customer sub-ledger.
/// </summary>
public sealed class CustomerPaymentPostingService
{
    private readonly ApplicationDbContext _db;

    public CustomerPaymentPostingService(ApplicationDbContext db) => _db = db;

    public Task<CustomerPaymentPostingResult> PostValidatedPaymentAsync(
        long paymentId, decimal validatedAmount, string? validatedCurrency,
        string? transactionId, string? riskLevel, string? evidenceReference) =>
        PostAsync(paymentId, validatedAmount, validatedCurrency, transactionId,
            riskLevel, evidenceReference, actorOverride: null, ownerReviewed: false);

    public Task<CustomerPaymentPostingResult> ApproveHeldPaymentAsync(
        long paymentId, Guid ownerId, string? reason) =>
        PostAsync(paymentId, null, null, null, "0", reason,
            actorOverride: ownerId, ownerReviewed: true);

    public async Task<CustomerPaymentPostingResult> RejectHeldPaymentAsync(
        long paymentId, Guid ownerId, string reason)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var payment = await _db.Payments.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Payment] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}").SingleOrDefaultAsync();
            var document = await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}").SingleOrDefaultAsync();

            if (payment == null || document == null || payment.PaymentKind != "CustomerReceipt" || payment.CustomerId == null)
                return await FailAsync(tx, "Customer payment was not found.");
            if (document.Status == "RefundDue")
            {
                await tx.CommitAsync();
                return CustomerPaymentPostingResult.Success("RefundDue", "A refund obligation already exists.", true);
            }
            if (document.Status != "HeldForReview")
                return await FailAsync(tx, "Only a payment held for review can be rejected.");
            if (string.IsNullOrWhiteSpace(reason))
                return await FailAsync(tx, "A rejection reason is required.");

            if (!await _db.RefundObligations.AnyAsync(x => x.SourceDocumentId == paymentId))
            {
                _db.RefundObligations.Add(new RefundObligation
                {
                    SourceDocumentId = paymentId,
                    CustomerId = payment.CustomerId.Value,
                    Amount = payment.Amount,
                    CurrencyCode = document.CurrencyCode,
                    Reason = reason.Trim(),
                    Status = "Open",
                    CreatedByUserId = ownerId,
                    CreatedUtc = DateTime.UtcNow
                });
            }

            document.Status = "RefundDue";
            await AppendEventAsync(paymentId, ownerId, "RefundObligationCreated", payment.ExternalReference, reason.Trim());
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return CustomerPaymentPostingResult.Success("RefundDue", "Payment rejected. A refund obligation was recorded.");
        }
        catch
        {
            return await FailAsync(tx, "The review could not be saved. No changes were committed.");
        }
    }

    private async Task<CustomerPaymentPostingResult> PostAsync(
        long paymentId, decimal? validatedAmount, string? validatedCurrency,
        string? transactionId, string? riskLevel, string? evidenceReference,
        Guid? actorOverride, bool ownerReviewed)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var payment = await _db.Payments.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Payment] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}").SingleOrDefaultAsync();
            var document = await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {paymentId}").SingleOrDefaultAsync();

            if (payment == null || document == null || payment.PaymentKind != "CustomerReceipt" ||
                payment.CustomerId == null || payment.AppliedToSaleId == null)
                return await FailAsync(tx, "This receipt is not linked to a customer invoice and cannot be posted.");

            if (document.Status == "Paid")
            {
                await tx.CommitAsync();
                return CustomerPaymentPostingResult.Success("Paid", "Payment was already posted.", true);
            }
            if (document.Status == "RefundDue")
            {
                await tx.CommitAsync();
                return CustomerPaymentPostingResult.Success("RefundDue", "Payment already has a refund obligation.", true);
            }

            if (ownerReviewed)
            {
                if (document.Status != "HeldForReview" ||
                    !await _db.PaymentSettlementEvents.AnyAsync(x =>
                        x.PaymentId == paymentId && x.SettlementStatus == "HeldForReview"))
                    return await FailAsync(tx, "Only a server-validated held payment can be approved.");
            }
            else
            {
                if (document.Status != "Pending" && document.Status != "Initiated")
                    return await FailAsync(tx, "The payment attempt is no longer pending.");
                if (!validatedAmount.HasValue ||
                    Math.Abs(validatedAmount.Value - payment.Amount) > 0.01m ||
                    !string.Equals(validatedCurrency, document.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(document.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(transactionId) ||
                    !string.Equals(transactionId, payment.ExternalReference, StringComparison.OrdinalIgnoreCase))
                    return await FailAsync(tx, "Validated payment amount, currency, or transaction ID does not match the saved attempt.");
            }

            var effectiveRisk = ownerReviewed ? "0" : riskLevel;
            if (!ownerReviewed && !string.Equals(effectiveRisk, "0", StringComparison.OrdinalIgnoreCase))
            {
                document.Status = "HeldForReview";
                await AppendEventAsync(paymentId, document.CreatedByUserId, "HeldForReview",
                    transactionId, evidenceReference ?? "Risk level is missing or requires Owner review.");
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
                return CustomerPaymentPostingResult.Success("HeldForReview",
                    "Payment is verified but has not reduced the invoice due. Owner review is required.");
            }

            var actorId = actorOverride ?? document.CreatedByUserId;
            var sale = await _db.Sales.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {payment.AppliedToSaleId.Value}").SingleOrDefaultAsync();
            var saleDocument = sale == null ? null : await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {payment.AppliedToSaleId.Value}").SingleOrDefaultAsync();

            if (sale == null || saleDocument == null || sale.CustomerId != payment.CustomerId ||
                !string.Equals(saleDocument.Status, "Posted", StringComparison.OrdinalIgnoreCase))
                return await FailAsync(tx, "Payment must belong to the linked customer's confirmed invoice.");

            var invoicePosting = await _db.Postings.SingleOrDefaultAsync(x =>
                x.DocumentId == sale.DocumentId && x.VersionNo == saleDocument.CurrentVersionNo);
            if (invoicePosting == null)
                return await FailAsync(tx, "The original invoice posting was not found.");

            var invoiceEntry = await _db.AccountEntries.SingleOrDefaultAsync(x =>
                x.PostingId == invoicePosting.PostingId && x.CustomerId == sale.CustomerId &&
                x.EntryKind == "CustomerInvoice" && x.Side == "Debit");
            if (invoiceEntry == null)
            {
                invoiceEntry = new AccountEntry
                {
                    PostingId = invoicePosting.PostingId,
                    CustomerId = sale.CustomerId,
                    EntryKind = "CustomerInvoice",
                    Side = "Debit",
                    Amount = decimal.Round(sale.TotalAmount, 2, MidpointRounding.AwayFromZero)
                };
                _db.AccountEntries.Add(invoiceEntry);
                await _db.SaveChangesAsync();
            }

            var allocated = await _db.AccountAllocations
                .Where(x => x.DebitEntryId == invoiceEntry.AccountEntryId &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .SumAsync(x => (decimal?)x.Amount) ?? 0m;
            var outstanding = Math.Max(0m, decimal.Round(
                invoiceEntry.Amount - allocated, 2, MidpointRounding.AwayFromZero));

            var requestKeyBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"customer-payment|{paymentId}"));
            var requestKey = new Guid(requestKeyBytes.AsSpan(0, 16));
            const string operation = "customer-payment.post";
            var existingRequest = await _db.IdempotencyRequests.SingleOrDefaultAsync(x =>
                x.ActorUserId == actorId && x.Operation == operation && x.RequestKey == requestKey);
            if (existingRequest?.RequestStatus == "Completed")
            {
                await tx.CommitAsync();
                return CustomerPaymentPostingResult.Success("Paid", "Payment was already posted.", true);
            }
            if (existingRequest != null)
                return await FailAsync(tx, "A prior payment posting is still being processed.");

            var request = new IdempotencyRequest
            {
                ActorUserId = actorId,
                Operation = operation,
                RequestKey = requestKey,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{paymentId}|{payment.Amount:0.00}|{payment.ExternalReference}|{sale.DocumentId}")),
                RequestStatus = "InProgress",
                CreatedUtc = DateTime.UtcNow
            };
            _db.IdempotencyRequests.Add(request);
            await _db.SaveChangesAsync();

            var posting = new Posting
            {
                DocumentId = paymentId,
                VersionNo = document.CurrentVersionNo,
                RequestId = request.RequestId,
                ActorUserId = actorId,
                PostedUtc = DateTime.UtcNow,
                BusinessDate = DateTime.UtcNow.Date,
                CorrelationId = Guid.NewGuid()
            };
            _db.Postings.Add(posting);
            await _db.SaveChangesAsync();

            var applied = Math.Min(outstanding, payment.Amount);
            var excess = decimal.Round(payment.Amount - applied, 2, MidpointRounding.AwayFromZero);
            if (applied > 0)
            {
                var creditEntry = new AccountEntry
                {
                    PostingId = posting.PostingId,
                    CustomerId = sale.CustomerId,
                    EntryKind = "CustomerReceipt",
                    Side = "Credit",
                    Amount = applied
                };
                _db.AccountEntries.Add(creditEntry);
                await _db.SaveChangesAsync();
                _db.AccountAllocations.Add(new AccountAllocation
                {
                    CreditEntryId = creditEntry.AccountEntryId,
                    DebitEntryId = invoiceEntry.AccountEntryId,
                    Amount = applied,
                    AllocationKind = "CustomerReceipt",
                    RequestId = request.RequestId,
                    ActorUserId = actorId,
                    AllocatedUtc = posting.PostedUtc,
                    Reason = $"SSLCommerz receipt {payment.ExternalReference}"
                });
            }

            if (excess > 0 && !await _db.RefundObligations.AnyAsync(x => x.SourceDocumentId == paymentId))
            {
                _db.RefundObligations.Add(new RefundObligation
                {
                    SourceDocumentId = paymentId,
                    CustomerId = sale.CustomerId,
                    Amount = excess,
                    CurrencyCode = document.CurrencyCode,
                    Reason = "Verified payment exceeded the remaining invoice due at settlement.",
                    Status = "Open",
                    CreatedByUserId = actorId,
                    CreatedUtc = posting.PostedUtc
                });
            }

            payment.ExternalEffectiveDate = posting.BusinessDate;
            document.Status = "Paid";
            request.RequestStatus = "Completed";
            request.CompletedUtc = posting.PostedUtc;
            request.ResultJson = JsonSerializer.Serialize(new
            {
                posting.PostingId, paymentId, sale.DocumentId, AppliedAmount = applied, RefundObligation = excess
            });

            await AppendEventAsync(paymentId, actorId, excess > 0 ? "PaidWithRefundDue" : "Paid",
                payment.ExternalReference, evidenceReference);
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return CustomerPaymentPostingResult.Success("Paid",
                excess > 0 ? $"Payment posted. {excess:0.00} BDT is recorded as a refund obligation." :
                "Payment was posted and allocated to the invoice.");
        }
        catch
        {
            return await FailAsync(tx, "The payment could not be posted. No ledger changes were committed.");
        }
    }

    private async Task AppendEventAsync(long paymentId, Guid actorId, string status,
        string? externalReference, string? evidence)
    {
        var eventNo = (await _db.PaymentSettlementEvents.Where(x => x.PaymentId == paymentId)
            .Select(x => (int?)x.EventNo).MaxAsync()) ?? 0;
        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
        {
            PaymentId = paymentId,
            EventNo = eventNo + 1,
            SettlementStatus = status,
            ExternalReference = externalReference,
            EvidenceReference = evidence,
            RecordedByUserId = actorId,
            RecordedUtc = DateTime.UtcNow
        });
    }

    private async Task<CustomerPaymentPostingResult> FailAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, string message)
    {
        await tx.RollbackAsync();
        _db.ChangeTracker.Clear();
        return CustomerPaymentPostingResult.Failure(message);
    }
}
