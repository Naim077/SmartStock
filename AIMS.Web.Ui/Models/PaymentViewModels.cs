using System.ComponentModel.DataAnnotations;
using AIMS.Entities;
using AIMS.Web.Ui.Validation;

namespace AIMS.Web.Ui.Models;

public sealed class PaymentIndexViewModel
{
    public List<PaymentRowViewModel> Rows { get; set; } = new();
    public string Search { get; set; } = string.Empty;
    public string SelectedStatus { get; set; } = "All";
    public int TotalPayments { get; set; }
    public int PaidPayments { get; set; }
    public int PendingPayments { get; set; }
    public decimal PaidAmountTotal { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public bool GatewayConfigured { get; set; }
    public bool IsSandbox { get; set; } = true;
}

public sealed class PaymentRowViewModel
{
    public Payment Payment { get; set; } = null!;
    public Document Document { get; set; } = null!;
    public string CounterpartyName { get; set; } = string.Empty;
    public string LatestStatus { get; set; } = "Initiated";
}

public sealed class InitiatePaymentViewModel
{
    [Required]
    [RegularExpression("^(CustomerReceipt|SupplierPayment)$", ErrorMessage = "Select a valid payment type.")]
    public string PaymentKind { get; set; } = "CustomerReceipt";

    public long? CustomerId { get; set; }
    public long? SupplierId { get; set; }
    public long? SaleId { get; set; }
    public long? PurchaseOrderId { get; set; }

    [Required(ErrorMessage = "Enter a payment amount.")]
    [Range(typeof(decimal), "10.00", "999999999", ErrorMessage = "Amount must be at least 10.00 BDT (SSLCommerz minimum).")]
    public decimal Amount { get; set; }

    [Required(ErrorMessage = "Customer or payer name is required.")]
    [StringLength(200)]
    public string PayerName { get; set; } = string.Empty;

    [Required(ErrorMessage = "A valid email address is required for SSLCommerz.")]
    [StrictEmail]
    [StringLength(256)]
    public string PayerEmail { get; set; } = string.Empty;

    [Required(ErrorMessage = "An 11-digit phone number is required for SSLCommerz.")]
    [ElevenDigitPhone]
    public string PayerPhone { get; set; } = string.Empty;

    [StringLength(500)]
    public string? PayerAddress { get; set; }

    [StringLength(200)]
    public string ProductName { get; set; } = "SmartStock Invoice Payment";

    public bool GatewayConfigured { get; set; }
    public bool IsSandbox { get; set; } = true;
}

public sealed class PaymentDetailsViewModel
{
    public Payment Payment { get; set; } = null!;
    public Document Document { get; set; } = null!;
    public string CounterpartyName { get; set; } = string.Empty;
    public List<PaymentSettlementEvent> Events { get; set; } = new();
    public List<PaymentAllocationRowViewModel> Allocations { get; set; } = new();
    public PaymentReversal? Reversal { get; set; }
    public Document? ReversalDocument { get; set; }
}

public sealed class PaymentAllocationRowViewModel
{
    public long SourceDocumentId { get; set; }
    public string SourceDocumentNo { get; set; } = string.Empty;
    public string SourceDocumentKind { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateTime PostedUtc { get; set; }
    public string AllocationKind { get; set; } = string.Empty;
    public bool IsReversed { get; set; }
}

public sealed class RefundObligationRowViewModel
{
    public long RefundObligationId { get; set; }
    public long SourceDocumentId { get; set; }
    public string SourceReference { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public DateTime CreatedUtc { get; set; }
    public DateTime? ResolvedUtc { get; set; }
    public string? ResolutionReference { get; set; }
}

public sealed class PaymentResultViewModel
{
    public bool Succeeded { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? TransactionId { get; set; }
    public decimal? Amount { get; set; }
    public string Currency { get; set; } = "BDT";
    public long? PaymentDocumentId { get; set; }
    public long? SaleId { get; set; }
    public bool IsCustomerPortalPayment { get; set; }
    public bool IsGuestCheckout { get; set; }
    public string? InvoiceNumber { get; set; }
}


public sealed class PaymentSourceOptionViewModel
{
    public long Id { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Outstanding { get; set; }
    public bool IsAvailable { get; set; } = true;
}

public sealed class ManualPaymentEntryViewModel
{
    public long? SaleId { get; set; }
    public long? CustomerId { get; set; }
    public long? SupplierId { get; set; }

    [Required]
    [Range(typeof(decimal), "0.01", "999999999", ErrorMessage = "Enter a positive payment amount.")]
    public decimal Amount { get; set; }

    [Required]
    [RegularExpression("^(Cash|BankTransfer|Cheque)$", ErrorMessage = "Select Cash, Bank Transfer, or Cheque.")]
    public string Method { get; set; } = "Cash";

    [Required]
    [DataType(DataType.Date)]
    public DateTime PaymentDate { get; set; } = BangladeshTime.Today;

    [StringLength(200)]
    public string? Reference { get; set; }

    [Range(typeof(decimal), "0.00", "999999999", ErrorMessage = "Enter a valid cash tendered amount.")]
    public decimal? CashTenderedAmount { get; set; }

    public string CounterpartyName { get; set; } = string.Empty;
    public decimal Outstanding { get; set; }
    public Guid RequestKey { get; set; } = Guid.NewGuid();
}
