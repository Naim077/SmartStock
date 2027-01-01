using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIMS.DataAccess.Implementation;

public sealed class ManualPaymentPostingResult
{
    public bool Succeeded { get; init; }
    public bool AlreadyProcessed { get; init; }
    public long? PaymentDocumentId { get; init; }
    public string Message { get; init; } = string.Empty;

    public static ManualPaymentPostingResult Failure(string message) =>
        new() { Succeeded = false, Message = message };

    public static ManualPaymentPostingResult Success(long documentId, string message, bool alreadyProcessed = false) =>
        new() { Succeeded = true, PaymentDocumentId = documentId, Message = message, AlreadyProcessed = alreadyProcessed };
}

/// <summary>
/// Records counter receipts and supplier settlements against posted source documents.
/// Each payment, posting, sub-ledger entry, allocation, and idempotency result is atomic.
/// </summary>
public sealed class ManualPaymentPostingService
{
    private const string CurrencyCode = "BDT";
    private const string Operation = "payment.manual-record";
    private readonly ApplicationDbContext _db;
    private readonly ILogger<ManualPaymentPostingService> _logger;

    public ManualPaymentPostingService(
        ApplicationDbContext db,
        ILogger<ManualPaymentPostingService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<decimal> GetCustomerInvoiceDueAsync(long saleId)
    {
        var sale = await _db.Sales.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == saleId);
        var document = sale == null ? null : await _db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentId == saleId && x.Status == "Posted");
        if (sale == null || document == null)
            return 0m;

        var posting = await _db.Postings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.DocumentId == saleId && x.VersionNo == document.CurrentVersionNo);
        if (posting == null)
            return Money(sale.TotalAmount);

        var debit = await _db.AccountEntries.AsNoTracking().SingleOrDefaultAsync(x =>
            x.PostingId == posting.PostingId && x.CustomerId == sale.CustomerId &&
            x.EntryKind == "CustomerInvoice" && x.Side == "Debit");
        if (debit == null)
            return Money(sale.TotalAmount);

        var allocated = await _db.AccountAllocations.AsNoTracking()
            .Where(x => x.DebitEntryId == debit.AccountEntryId &&
                        x.ReversesAllocationId == null &&
                        !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
            .SumAsync(x => (decimal?)x.Amount) ?? 0m;
        return Math.Max(0m, Money(debit.Amount - allocated));
    }

    public async Task<decimal> GetSupplierPayableAsync(
        long supplierId,
        IReadOnlyCollection<long>? warehouseIds = null)
    {
        var entries = await GetSupplierPayableEntriesAsync(supplierId, lockRows: false, warehouseIds);
        if (entries.Count == 0)
            return 0m;

        var ids = entries.Select(x => x.Entry.AccountEntryId).ToArray();
        var allocations = await _db.AccountAllocations.AsNoTracking()
            .Where(x => ids.Contains(x.CreditEntryId) &&
                        x.ReversesAllocationId == null &&
                        !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
            .GroupBy(x => x.CreditEntryId)
            .Select(g => new { EntryId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.EntryId, x => x.Amount);

        return Money(entries.Sum(x => Math.Max(0m,
            x.Entry.Amount - allocations.GetValueOrDefault(x.Entry.AccountEntryId))));
    }

    public async Task<decimal> GetCustomerOpeningDueAsync(long customerId)
    {
        var entries = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join opening in _db.OpeningAccountBalances.AsNoTracking() on posting.DocumentId equals opening.DocumentId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            where entry.CustomerId == customerId &&
                  entry.EntryKind == "CustomerOpeningBalance" &&
                  entry.Side == "Debit" && opening.CustomerId == customerId &&
                  document.DocumentKind == "OpeningAccountBalance" && document.Status == "Posted"
            select new { EntryId = entry.AccountEntryId, entry.Amount })
            .ToListAsync();
        if (entries.Count == 0)
            return 0m;
        var ids = entries.Select(x => x.EntryId).ToArray();
        var allocations = await _db.AccountAllocations.AsNoTracking()
            .Where(x => ids.Contains(x.DebitEntryId) &&
                        x.ReversesAllocationId == null &&
                        !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
            .GroupBy(x => x.DebitEntryId)
            .Select(g => new { EntryId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.EntryId, x => x.Amount);
        return Money(entries.Sum(x => Math.Max(0m, x.Amount - allocations.GetValueOrDefault(x.EntryId))));
    }

    public Task<ManualPaymentPostingResult> PostCustomerReceiptAsync(
        long saleId, decimal amount, string method, DateTime paymentDate,
        string? reference, decimal? cashTendered, Guid actorId, Guid requestKey) =>
        PostAsync("CustomerReceipt", saleId, null, amount, method, paymentDate,
            reference, cashTendered, actorId, requestKey, null, null);

    public Task<ManualPaymentPostingResult> PostCustomerOpeningReceiptAsync(
        long customerId, decimal amount, string method, DateTime paymentDate,
        string? reference, decimal? cashTendered, Guid actorId, Guid requestKey) =>
        PostAsync("CustomerOpeningReceipt", null, null, amount, method, paymentDate,
            reference, cashTendered, actorId, requestKey, null, customerId);

    public Task<ManualPaymentPostingResult> PostSupplierPaymentAsync(
        long supplierId, decimal amount, string method, DateTime paymentDate,
        string? reference, Guid actorId, Guid requestKey,
        IReadOnlyCollection<long>? warehouseIds = null) =>
        PostAsync("SupplierPayment", null, supplierId, amount, method, paymentDate,
            reference, null, actorId, requestKey, warehouseIds, null);

    private async Task<ManualPaymentPostingResult> PostAsync(
        string paymentKind, long? saleId, long? supplierId, decimal amount,
        string method, DateTime paymentDate, string? reference, decimal? cashTendered,
        Guid actorId, Guid requestKey, IReadOnlyCollection<long>? supplierWarehouseIds,
        long? customerOpeningId = null)
    {
        if (actorId == Guid.Empty || requestKey == Guid.Empty)
            return ManualPaymentPostingResult.Failure("The payment request is invalid. Refresh the form and try again.");
        if (amount <= 0m || amount > 999999999m)
            return ManualPaymentPostingResult.Failure("Enter a valid payment amount.");
        if (paymentDate.Date > BangladeshTime.Today.AddDays(1))
            return ManualPaymentPostingResult.Failure("The payment date cannot be in the future.");
        if (method is not ("Cash" or "BankTransfer" or "Cheque"))
            return ManualPaymentPostingResult.Failure("Select Cash, Bank Transfer, or Cheque.");
        if (method is "BankTransfer" or "Cheque" && string.IsNullOrWhiteSpace(reference))
            return ManualPaymentPostingResult.Failure("A bank or cheque reference is required for this payment method.");
        var isCustomerReceipt = paymentKind is "CustomerReceipt" or "CustomerOpeningReceipt";
        if (method == "Cash" && isCustomerReceipt &&
            (!cashTendered.HasValue || cashTendered.Value < amount))
            return ManualPaymentPostingResult.Failure("Cash tendered must be at least the amount being applied to the invoice.");

        amount = Money(amount);
        reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (reference?.Length > 200)
            return ManualPaymentPostingResult.Failure("Payment reference cannot exceed 200 characters.");

        var warehouseScope = supplierWarehouseIds == null
            ? "ALL"
            : string.Join(",", supplierWarehouseIds.Distinct().OrderBy(x => x));
        var payload = string.Join("|", paymentKind, saleId, supplierId, customerOpeningId, amount.ToString("0.00"),
            method, paymentDate.Date.ToString("yyyy-MM-dd"), reference ?? string.Empty,
            cashTendered?.ToString("0.00") ?? string.Empty, warehouseScope);
        var payloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));

        var stage = "beginning transaction";
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            stage = "checking payment idempotency";
            var existingRequest = await _db.IdempotencyRequests
                .FromSqlInterpolated($"SELECT * FROM [ss].[IdempotencyRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [ActorUserId] = {actorId} AND [Operation] = {Operation} AND [RequestKey] = {requestKey}")
                .SingleOrDefaultAsync();
            if (existingRequest != null)
            {
                if (!CryptographicOperations.FixedTimeEquals(existingRequest.PayloadHash, payloadHash))
                    return await FailAsync(tx, "This payment request key was already used with different details.");
                if (existingRequest.RequestStatus == "Completed")
                {
                    using var resultDoc = JsonDocument.Parse(existingRequest.ResultJson ?? "{}");
                    var id = resultDoc.RootElement.TryGetProperty("PaymentDocumentId", out var idValue) &&
                             idValue.TryGetInt64(out var parsedId) ? parsedId : 0;
                    await tx.CommitAsync();
                    return id > 0
                        ? ManualPaymentPostingResult.Success(id, "This payment was already recorded.", true)
                        : ManualPaymentPostingResult.Failure("The previous payment request result could not be recovered.");
                }
                return await FailAsync(tx, "This payment request is already being processed.");
            }

            var request = new IdempotencyRequest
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

            Sale? sale = null;
            Document? sourceDocument = null;
            AccountEntry? invoiceEntry = null;
            List<(AccountEntry Entry, DateTime PostedUtc)> supplierPayables = new();
            List<(AccountEntry Entry, DateTime PostedUtc)> customerOpeningReceivables = new();

            stage = "validating source balance";
            if (paymentKind == "CustomerReceipt")
            {
                if (!saleId.HasValue)
                    return await FailAsync(tx, "Select the posted customer invoice to receive payment against.");

                sale = await _db.Sales.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {saleId.Value}")
                    .SingleOrDefaultAsync();
                sourceDocument = sale == null ? null : await _db.Documents.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {saleId.Value}")
                    .SingleOrDefaultAsync();
                if (sale == null || sourceDocument == null || sourceDocument.Status != "Posted")
                    return await FailAsync(tx, "Only a posted customer invoice can receive a counter payment.");

                var invoicePosting = await _db.Postings.SingleOrDefaultAsync(x =>
                    x.DocumentId == sale.DocumentId && x.VersionNo == sourceDocument.CurrentVersionNo);
                if (invoicePosting == null)
                    return await FailAsync(tx, "The original invoice posting was not found.");

                invoiceEntry = await _db.AccountEntries.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK, HOLDLOCK) WHERE [PostingId] = {invoicePosting.PostingId} AND [CustomerId] = {sale.CustomerId} AND [EntryKind] = {"CustomerInvoice"} AND [Side] = {"Debit"}")
                    .SingleOrDefaultAsync();

                if (invoiceEntry == null)
                {
                    invoiceEntry = new AccountEntry
                    {
                        PostingId = invoicePosting.PostingId,
                        CustomerId = sale.CustomerId,
                        EntryKind = "CustomerInvoice",
                        Side = "Debit",
                        Amount = Money(sale.TotalAmount)
                    };
                    _db.AccountEntries.Add(invoiceEntry);
                    await _db.SaveChangesAsync();
                }

                var allocated = await _db.AccountAllocations
                    .Where(x => x.DebitEntryId == invoiceEntry.AccountEntryId &&
                                x.ReversesAllocationId == null &&
                                !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                    .SumAsync(x => (decimal?)x.Amount) ?? 0m;
                var due = Math.Max(0m, Money(invoiceEntry.Amount - allocated));
                if (amount > due)
                    return await FailAsync(tx, $"The payment exceeds the current invoice due of {due:0.00} BDT.");
            }
            else if (paymentKind == "CustomerOpeningReceipt")
            {
                if (!customerOpeningId.HasValue ||
                    !await _db.Customers.AnyAsync(x => x.CustomerId == customerOpeningId.Value))
                    return await FailAsync(tx, "Select an existing customer.");

                var openingQuery = _db.AccountEntries.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK,HOLDLOCK) WHERE [CustomerId]={customerOpeningId.Value} AND [EntryKind]={"CustomerOpeningBalance"} AND [Side]={"Debit"}");
                var openingRows = await (
                    from entry in openingQuery
                    join openingPosting in _db.Postings on entry.PostingId equals openingPosting.PostingId
                    join openingDocument in _db.Documents on openingPosting.DocumentId equals openingDocument.DocumentId
                    join opening in _db.OpeningAccountBalances on openingDocument.DocumentId equals opening.DocumentId
                    where opening.CustomerId == customerOpeningId.Value &&
                          openingDocument.DocumentKind == "OpeningAccountBalance" && openingDocument.Status == "Posted"
                    orderby openingPosting.PostedUtc, entry.AccountEntryId
                    select new { Entry = entry, PostedUtc = openingPosting.PostedUtc })
                    .ToListAsync();
                customerOpeningReceivables = openingRows.Select(x => (x.Entry, x.PostedUtc)).ToList();

                var ids = customerOpeningReceivables.Select(x => x.Entry.AccountEntryId).ToArray();
                var allocated = ids.Length == 0
                    ? new Dictionary<long, decimal>()
                    : await _db.AccountAllocations
                        .Where(x => ids.Contains(x.DebitEntryId) &&
                                    x.ReversesAllocationId == null &&
                                    !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                        .GroupBy(x => x.DebitEntryId)
                        .Select(g => new { EntryId = g.Key, Amount = g.Sum(a => a.Amount) })
                        .ToDictionaryAsync(x => x.EntryId, x => x.Amount);
                var due = Money(customerOpeningReceivables.Sum(x =>
                    Math.Max(0m, x.Entry.Amount - allocated.GetValueOrDefault(x.Entry.AccountEntryId))));
                if (due <= 0m)
                    return await FailAsync(tx, "This customer has no approved opening debt to settle.");
                if (amount > due)
                    return await FailAsync(tx, $"The receipt exceeds the customer's current opening balance due of {due:0.00} BDT.");
            }
            else if (paymentKind == "SupplierPayment")
            {
                if (!supplierId.HasValue ||
                    !await _db.Suppliers.AnyAsync(x => x.SupplierId == supplierId.Value))
                    return await FailAsync(tx, "Select an existing supplier.");
                supplierPayables = await GetSupplierPayableEntriesAsync(
                    supplierId.Value, lockRows: true, supplierWarehouseIds);
                var ids = supplierPayables.Select(x => x.Entry.AccountEntryId).ToArray();
                var allocated = ids.Length == 0
                    ? new Dictionary<long, decimal>()
                    : await _db.AccountAllocations
                        .Where(x => ids.Contains(x.CreditEntryId) &&
                                    x.ReversesAllocationId == null &&
                                    !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                        .GroupBy(x => x.CreditEntryId)
                        .Select(g => new { EntryId = g.Key, Amount = g.Sum(a => a.Amount) })
                        .ToDictionaryAsync(x => x.EntryId, x => x.Amount);
                var payable = Money(supplierPayables.Sum(x => Math.Max(0m,
                    x.Entry.Amount - allocated.GetValueOrDefault(x.Entry.AccountEntryId))));
                if (amount > payable)
                    return await FailAsync(tx, $"The payment exceeds the supplier's current payable of {payable:0.00} BDT. Advance payments are not supported.");
                if (payable <= 0m)
                    return await FailAsync(tx, "This supplier has no posted payable balance to settle.");
            }
            else
            {
                return await FailAsync(tx, "Unsupported payment type.");
            }

            var now = DateTime.UtcNow;
            var document = new Document
            {
                DocumentKind = "Payment",
                DocumentNo = "MAN-" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant(),
                Status = "Paid",
                CurrentVersionNo = 1,
                CurrencyCode = CurrencyCode,
                CreatedByUserId = actorId,
                CreationRequestId = request.RequestId,
                CreatedUtc = now
            };
            _db.Documents.Add(document);
            await _db.SaveChangesAsync();

            var payment = new Payment
            {
                DocumentId = document.DocumentId,
                PaymentKind = isCustomerReceipt ? "CustomerReceipt" : paymentKind,
                CustomerId = sale?.CustomerId ?? customerOpeningId,
                AppliedToSaleId = sale?.DocumentId,
                SupplierId = supplierId,
                Amount = amount,
                Method = method,
                ExternalReference = reference,
                ExternalEffectiveDate = paymentDate.Date,
                CashTenderedAmount = method == "Cash" && isCustomerReceipt ? Money(cashTendered!.Value) : null,
                CashChangeAmount = method == "Cash" && isCustomerReceipt ? Money(cashTendered!.Value - amount) : null
            };
            // Every Posting must reference an immutable DocumentVersion. Without this
            // snapshot, the FK to (DocumentId, VersionNo) rejects the payment posting.
            var paymentSnapshotJson = JsonSerializer.Serialize(new
            {
                document.DocumentId,
                document.DocumentKind,
                document.DocumentNo,
                document.Status,
                document.CurrentVersionNo,
                document.CurrencyCode,
                payment.PaymentKind,
                payment.CustomerId,
                payment.SupplierId,
                payment.AppliedToSaleId,
                payment.Amount,
                payment.Method,
                payment.ExternalReference,
                payment.ExternalEffectiveDate,
                payment.CashTenderedAmount,
                payment.CashChangeAmount
            });

            _db.Payments.Add(payment);
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = document.DocumentId,
                VersionNo = document.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(paymentSnapshotJson)),
                SnapshotJson = paymentSnapshotJson,
                CapturedByUserId = actorId,
                CapturedUtc = now
            });

            stage = "saving payment, document version, and posting";
            var posting = new Posting
            {
                DocumentId = document.DocumentId,
                VersionNo = 1,
                RequestId = request.RequestId,
                ActorUserId = actorId,
                PostedUtc = now,
                BusinessDate = BangladeshTime.Today,
                CorrelationId = Guid.NewGuid()
            };
            _db.Postings.Add(posting);
            await _db.SaveChangesAsync();

            stage = "saving settlement ledger entry";
            var settlementEntry = new AccountEntry
            {
                PostingId = posting.PostingId,
                CustomerId = sale?.CustomerId ?? customerOpeningId,
                SupplierId = supplierId,
                EntryKind = isCustomerReceipt ? "CustomerReceipt" : paymentKind,
                Side = isCustomerReceipt ? "Credit" : "Debit",
                Amount = amount
            };
            _db.AccountEntries.Add(settlementEntry);
            await _db.SaveChangesAsync();

            if (paymentKind == "CustomerReceipt")
            {
                _db.AccountAllocations.Add(new AccountAllocation
                {
                    CreditEntryId = settlementEntry.AccountEntryId,
                    DebitEntryId = invoiceEntry!.AccountEntryId,
                    Amount = amount,
                    AllocationKind = "CustomerReceipt",
                    RequestId = request.RequestId,
                    ActorUserId = actorId,
                    AllocatedUtc = now,
                    Reason = $"Counter receipt {document.DocumentNo}"
                });
            }
            else if (paymentKind == "CustomerOpeningReceipt")
            {
                var remaining = amount;
                var entryIds = customerOpeningReceivables.Select(x => x.Entry.AccountEntryId).ToArray();
                var allocated = entryIds.Length == 0
                    ? new Dictionary<long, decimal>()
                    : await _db.AccountAllocations
                        .Where(x => entryIds.Contains(x.DebitEntryId) &&
                                    x.ReversesAllocationId == null &&
                                    !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                        .GroupBy(x => x.DebitEntryId)
                        .Select(g => new { EntryId = g.Key, Amount = g.Sum(a => a.Amount) })
                        .ToDictionaryAsync(x => x.EntryId, x => x.Amount);

                foreach (var receivable in customerOpeningReceivables.OrderBy(x => x.PostedUtc).ThenBy(x => x.Entry.AccountEntryId))
                {
                    var open = Math.Max(0m, Money(receivable.Entry.Amount - allocated.GetValueOrDefault(receivable.Entry.AccountEntryId)));
                    var applied = Math.Min(remaining, open);
                    if (applied <= 0m)
                        continue;

                    _db.AccountAllocations.Add(new AccountAllocation
                    {
                        CreditEntryId = settlementEntry.AccountEntryId,
                        DebitEntryId = receivable.Entry.AccountEntryId,
                        Amount = applied,
                        AllocationKind = "CustomerOpeningReceipt",
                        RequestId = request.RequestId,
                        ActorUserId = actorId,
                        AllocatedUtc = now,
                        Reason = $"Opening balance counter receipt {document.DocumentNo}"
                    });
                    remaining = Money(remaining - applied);
                    if (remaining <= 0m)
                        break;
                }

                if (remaining > 0m)
                    return await FailAsync(tx, "The opening balance changed while recording this receipt. No payment was saved.");
            }
            else
            {
                var remaining = amount;
                var entryIds = supplierPayables.Select(x => x.Entry.AccountEntryId).ToArray();
                var allocated = entryIds.Length == 0
                    ? new Dictionary<long, decimal>()
                    : await _db.AccountAllocations
                        .Where(x => entryIds.Contains(x.CreditEntryId) &&
                                    x.ReversesAllocationId == null &&
                                    !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                        .GroupBy(x => x.CreditEntryId)
                        .Select(g => new { EntryId = g.Key, Amount = g.Sum(a => a.Amount) })
                        .ToDictionaryAsync(x => x.EntryId, x => x.Amount);

                foreach (var payable in supplierPayables.OrderBy(x => x.PostedUtc).ThenBy(x => x.Entry.AccountEntryId))
                {
                    var open = Math.Max(0m, Money(payable.Entry.Amount - allocated.GetValueOrDefault(payable.Entry.AccountEntryId)));
                    var applied = Math.Min(remaining, open);
                    if (applied <= 0m)
                        continue;

                    _db.AccountAllocations.Add(new AccountAllocation
                    {
                        CreditEntryId = payable.Entry.AccountEntryId,
                        DebitEntryId = settlementEntry.AccountEntryId,
                        Amount = applied,
                        AllocationKind = "SupplierPayment",
                        RequestId = request.RequestId,
                        ActorUserId = actorId,
                        AllocatedUtc = now,
                        Reason = $"Supplier settlement {document.DocumentNo}"
                    });
                    remaining = Money(remaining - applied);
                    if (remaining <= 0m)
                        break;
                }

                if (remaining > 0m)
                    return await FailAsync(tx, "The payable balance changed while recording this settlement. No payment was saved.");
            }

            stage = "saving payable allocations and settlement event";
            _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
            {
                PaymentId = document.DocumentId,
                EventNo = 1,
                SettlementStatus = "Paid",
                ExternalReference = reference ?? document.DocumentNo,
                EvidenceReference = method == "Cash" ? "Manual cash receipt" : $"{method} settlement recorded",
                RecordedByUserId = actorId,
                RecordedUtc = now
            });

            stage = "committing payment transaction";
            request.RequestStatus = "Completed";
            request.CompletedUtc = now;
            request.ResultJson = JsonSerializer.Serialize(new { PaymentDocumentId = document.DocumentId, PaymentKind = paymentKind, Amount = amount });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return ManualPaymentPostingResult.Success(document.DocumentId,
                paymentKind switch
                {
                    "CustomerReceipt" => "Customer receipt recorded and allocated to the invoice.",
                    "CustomerOpeningReceipt" => "Customer opening-balance receipt recorded and allocated at the counter.",
                    _ => "Supplier payment recorded and allocated to posted receipts or approved opening payables."
                });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Manual payment posting failed during {Stage}. PaymentKind={PaymentKind}, SupplierId={SupplierId}, ActorUserId={ActorUserId}.",
                stage, paymentKind, supplierId, actorId);

            try
            {
                await tx.RollbackAsync();
            }
            catch (Exception rollbackException)
            {
                _logger.LogError(rollbackException,
                    "Rollback also failed after manual payment posting failed during {Stage}.", stage);
            }

            _db.ChangeTracker.Clear();
            return ManualPaymentPostingResult.Failure("The payment could not be recorded. No ledger changes were committed. The failure has been logged for investigation.");
        }
    }

    private async Task<List<(AccountEntry Entry, DateTime PostedUtc)>> GetSupplierPayableEntriesAsync(
        long supplierId,
        bool lockRows,
        IReadOnlyCollection<long>? warehouseIds = null)
    {
        if (warehouseIds != null && warehouseIds.Count == 0)
            return new List<(AccountEntry Entry, DateTime PostedUtc)>();

        IQueryable<AccountEntry> query = _db.AccountEntries.AsNoTracking();
        if (lockRows)
        {
            query = _db.AccountEntries.FromSqlInterpolated(
                $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK, HOLDLOCK) WHERE [SupplierId] = {supplierId} AND [Side] = {"Credit"} AND [EntryKind] = {"SupplierReceipt"}");
        }

        var rows = await (
            from entry in query
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join receipt in _db.GoodsReceipts.AsNoTracking() on document.DocumentId equals receipt.DocumentId
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            where entry.SupplierId == supplierId && entry.Side == "Credit" &&
                  entry.EntryKind == "SupplierReceipt" &&
                  (document.Status == "Posted" || document.Status == "Reversed") &&
                  (warehouseIds == null || warehouseIds.Contains(order.WarehouseId))
            orderby posting.PostedUtc, entry.AccountEntryId
            select new { Entry = entry, posting.PostedUtc })
            .ToListAsync();

        var result = rows.Select(x => (Entry: x.Entry, x.PostedUtc)).ToList();
        // Opening payables have no warehouse attribution, so only an unscoped
        // Owner can settle them. Assigned-warehouse Managers remain restricted.
        if (warehouseIds == null)
        {
            IQueryable<AccountEntry> openingQuery = _db.AccountEntries.AsNoTracking();
            if (lockRows)
                openingQuery = _db.AccountEntries.FromSqlInterpolated(
                    $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK,HOLDLOCK) WHERE [SupplierId]={supplierId} AND [EntryKind]={"SupplierOpeningBalance"} AND [Side]={"Credit"}");
            var openingRows = await (
                from entry in openingQuery
                join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
                join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
                join opening in _db.OpeningAccountBalances.AsNoTracking() on document.DocumentId equals opening.DocumentId
                where entry.SupplierId == supplierId && entry.Side == "Credit" &&
                      entry.EntryKind == "SupplierOpeningBalance" && opening.SupplierId == supplierId &&
                      document.DocumentKind == "OpeningAccountBalance" && document.Status == "Posted"
                orderby posting.PostedUtc, entry.AccountEntryId
                select new { Entry = entry, posting.PostedUtc })
                .ToListAsync();
            result.AddRange(openingRows.Select(x => (Entry: x.Entry, x.PostedUtc)));
        }

        return result.OrderBy(x => x.PostedUtc).ThenBy(x => x.Entry.AccountEntryId).ToList();
    }

    private async Task<ManualPaymentPostingResult> FailAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, string message)
    {
        await tx.RollbackAsync();
        _db.ChangeTracker.Clear();
        return ManualPaymentPostingResult.Failure(message);
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
