using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Services;

public sealed class SslCommerzReconciliationService
{
    private readonly ApplicationDbContext _db;
    private readonly ISslCommerzService _gateway;
    private readonly CustomerPaymentPostingService _postingService;
    private readonly CustomerCheckoutReservationService _checkoutReservations;
    private readonly ILogger<SslCommerzReconciliationService> _logger;

    public SslCommerzReconciliationService(
        ApplicationDbContext db,
        ISslCommerzService gateway,
        CustomerPaymentPostingService postingService,
        CustomerCheckoutReservationService checkoutReservations,
        ILogger<SslCommerzReconciliationService> logger)
    {
        _db = db;
        _gateway = gateway;
        _postingService = postingService;
        _checkoutReservations = checkoutReservations;
        _logger = logger;
    }

    public async Task<int> ReconcilePendingAsync(CancellationToken cancellationToken = default)
    {
        if (!_gateway.IsConfigured)
            return 0;

        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        var pendingIds = await (
            from payment in _db.Payments.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on payment.DocumentId equals document.DocumentId
            where payment.Method == "SSLCommerz" &&
                  payment.PaymentKind == "CustomerReceipt" &&
                  (document.Status == "Pending" || document.Status == "Initiated") &&
                  document.CreatedUtc <= cutoff
            orderby document.CreatedUtc
            select payment.DocumentId)
            .Take(50)
            .ToListAsync(cancellationToken);

        var reconciled = 0;
        foreach (var paymentId in pendingIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var payment = await _db.Payments.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == paymentId, cancellationToken);
                var document = await _db.Documents.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == paymentId, cancellationToken);
                if (payment == null || document == null ||
                    (document.Status != "Pending" && document.Status != "Initiated") ||
                    string.IsNullOrWhiteSpace(payment.ExternalReference))
                    continue;

                var query = await _gateway.QueryTransactionAsync(payment.ExternalReference, cancellationToken);
                var status = query.Status?.Trim().ToUpperInvariant();

                if (status is "VALID" or "VALIDATED")
                {
                    if (string.IsNullOrWhiteSpace(query.ValId))
                        continue;

                    var validation = await _gateway.ValidatePaymentAsync(query.ValId, cancellationToken);
                    if (!validation.IsValid ||
                        Math.Abs(validation.Amount - payment.Amount) > 0.01m ||
                        !string.Equals(validation.TransactionId, payment.ExternalReference, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(validation.Currency, document.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(document.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var result = await _postingService.PostValidatedPaymentAsync(
                        payment.DocumentId,
                        validation.Amount,
                        validation.Currency,
                        payment.ExternalReference,
                        validation.RiskLevel ?? query.RiskLevel,
                        validation.ValId ?? validation.BankTransactionId ?? "Transaction Query API");
                    if (result.Succeeded)
                        reconciled++;
                    continue;
                }

                if (status is "FAILED" or "CANCELLED" or "EXPIRED")
                {
                    var current = await _db.Documents.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.DocumentId == paymentId, cancellationToken);
                    if (current == null || (current.Status != "Pending" && current.Status != "Initiated"))
                        continue;

                    var settledStatus = status == "CANCELLED" ? "Cancelled" :
                        status == "EXPIRED" ? "Expired" : "Failed";
                    if (payment.AppliedToSaleId.HasValue &&
                        await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value))
                    {
                        var reason = $"SSLCommerz Transaction Query API reported {settledStatus}; reserved stock was released.";
                        if (await _checkoutReservations.ReleaseForSaleAsync(
                                payment.AppliedToSaleId.Value, reason, settledStatus))
                            reconciled++;
                    }
                    else
                    {
                        var tracked = await _db.Documents.SingleOrDefaultAsync(
                            x => x.DocumentId == paymentId, cancellationToken);
                        if (tracked == null || (tracked.Status != "Pending" && tracked.Status != "Initiated"))
                            continue;

                        tracked.Status = settledStatus;
                        var eventNo = (await _db.PaymentSettlementEvents
                            .Where(x => x.PaymentId == paymentId)
                            .Select(x => (int?)x.EventNo)
                            .MaxAsync(cancellationToken)) ?? 0;
                        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
                        {
                            PaymentId = paymentId,
                            EventNo = eventNo + 1,
                            SettlementStatus = tracked.Status,
                            ExternalReference = payment.ExternalReference,
                            EvidenceReference = "Recovered by SSLCommerz Transaction Query API.",
                            RecordedByUserId = tracked.CreatedByUserId,
                            RecordedUtc = DateTime.UtcNow
                        });
                        await _db.SaveChangesAsync(cancellationToken);
                        reconciled++;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not reconcile SSLCommerz payment document {PaymentId}.", paymentId);
            }
        }

        return reconciled;
    }
}
