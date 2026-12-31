using System.ComponentModel.DataAnnotations;
using AIMS.Web.Ui.Validation;

namespace AIMS.Web.Ui.Models;

public sealed class CustomerPortalDashboardViewModel
{
    public string CustomerName { get; set; } = string.Empty;
    public int PendingOrderRequests { get; set; }
    public int PendingReturnRequests { get; set; }
    public int PostedInvoices { get; set; }
    public decimal DueBalance { get; set; }
    public bool IsReadOnly { get; set; }
    public List<CustomerPortalInvoiceRowViewModel> RecentInvoices { get; set; } = new();
}

public sealed class CustomerInvitationViewModel
{
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? InvitationUrl { get; set; }
    public bool CanLinkExistingAccount { get; set; }
    public bool HasConflictingAccount { get; set; }
    public bool EmailConfigured { get; set; }
    public bool EmailSent { get; set; }
    public int EmailAttemptCount { get; set; }
    public string? EmailStatusMessage { get; set; }
}

public sealed class AcceptInvitationViewModel
{
    [Required]
    public Guid UserId { get; set; }

    [Required]
    public string Token { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), MinLength(12)]
    public string Password { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(Password))]
    public string ConfirmPassword { get; set; } = string.Empty;
}


public sealed class CustomerOrderRequestLineInputViewModel
{
    [Range(1, long.MaxValue)]
    public long ProductId { get; set; }

    [Range(typeof(decimal), "0.0001", "999999999", ErrorMessage = "Enter a quantity greater than zero.")]
    public decimal Quantity { get; set; }

    public decimal DisplayedUnitPrice { get; set; }
}

public class CustomerOrderRequestEntryViewModel
{
    [Required]
    public Guid RequestKey { get; set; }

    [Required, StringLength(20)]
    public string FulfilmentType { get; set; } = "Delivery";

    [StringLength(500)]
    public string? DeliveryAddress { get; set; }

    [StringLength(50)]
    public string? PickupLocationCode { get; set; }

    [MinLength(1, ErrorMessage = "Add at least one product line.")]
    [MaxLength(100, ErrorMessage = "A checkout can contain at most 100 product lines.")]
    public List<CustomerOrderRequestLineInputViewModel> Lines { get; set; } = new() { new() };
}

public sealed class GuestCheckoutEntryViewModel : CustomerOrderRequestEntryViewModel
{
    [Required, StringLength(200)]
    public string CustomerName { get; set; } = string.Empty;

    [Required, StrictEmail, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, ElevenDigitPhone]
    public string Phone { get; set; } = string.Empty;

    [Required, StringLength(500)]
    public string BillingAddress { get; set; } = string.Empty;

    // Honeypot field: genuine customers leave this empty.
    [StringLength(200)]
    public string? Website { get; set; }
}

public sealed class CustomerPickupLocationViewModel
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
}

public sealed class CustomerOrderRequestLineViewModel
{
    public long ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPriceAtSubmission { get; set; }
}

public sealed class CustomerOrderRequestRowViewModel
{
    public string CustomerName { get; set; } = string.Empty;
    public long RequestId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public long? ConvertedSaleId { get; set; }
    public decimal RequestedTotal { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public List<CustomerOrderRequestLineViewModel> Lines { get; set; } = new();
}

public sealed class CustomerPortalProductViewModel
{
    public long ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal SellingPrice { get; set; }
    public byte QuantityScale { get; set; }
    public decimal? QuantityIncrement { get; set; }
    public string? ImageAssetReference { get; set; }
    public bool IsInStock { get; set; }
}

public sealed class CustomerPortalInvoiceRowViewModel
{
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime InvoiceUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "BDT";
    public decimal TotalAmount { get; set; }
    public string? PickupStatus { get; set; }
    public string? PickupLocationName { get; set; }
}

public sealed class CustomerPortalInvoiceLineViewModel
{
    public string ProductName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string Unit { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal NetAmount { get; set; }
}

public sealed class CustomerPortalInvoiceViewModel
{
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime InvoiceUtc { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public decimal TotalAmount { get; set; }
    public decimal DueAmount { get; set; }
    public bool IsReadOnly { get; set; }
    public bool OnlinePaymentConfigured { get; set; }
    public string? PickupStatus { get; set; }
    public string? PickupLocationName { get; set; }
    public string? PickupLocationAddress { get; set; }
    public DateTime? PickupReadyUtc { get; set; }
    public DateTime? PickupCollectedUtc { get; set; }
    public List<CustomerPortalInvoiceLineViewModel> Lines { get; set; } = new();
}

public sealed class CustomerPortalPaymentViewModel
{
    public long PaymentId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public string Method { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
}

public sealed class CustomerPortalRefundViewModel
{
    public long SourceDocumentId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
}


public sealed class CustomerReturnRequestLineInputViewModel
{
    public long SaleLineId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class CustomerReturnRequestEntryViewModel
{
    public long SaleId { get; set; }
    public Guid RequestKey { get; set; }
    [Required, StringLength(1000, MinimumLength = 3)]
    public string Reason { get; set; } = string.Empty;
    public List<CustomerReturnRequestLineInputViewModel> Lines { get; set; } = new();
    public List<CustomerReturnRequestLineViewModel> AvailableLines { get; set; } = new();
}

public sealed class CustomerReturnRequestLineViewModel
{
    public long SaleLineId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal SoldQuantity { get; set; }
    public decimal ReturnableQuantity { get; set; }
    public decimal RequestedQuantity { get; set; }
}

public sealed class CustomerReturnRequestRowViewModel
{
    public long RequestId { get; set; }
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public long? ReturnDocumentId { get; set; }
    public List<CustomerReturnRequestLineViewModel> Lines { get; set; } = new();
}

public sealed class CustomerPortalReturnViewModel
{
    public long ReturnId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal CreditAmount { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
}

public sealed class CustomerPortalProfileViewModel
{
    [Required, StringLength(200)]
    public string Name { get; set; } = string.Empty;

    [StringLength(11)]
    public string Phone { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Address { get; set; }

    public string Email { get; set; } = string.Empty;
    public decimal CreditLimit { get; set; }
    public decimal DueBalance { get; set; }
    public bool IsReadOnly { get; set; }
}

public sealed class CustomerChangePasswordViewModel
{
    [Required, DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), MinLength(12)]
    public string NewPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(NewPassword))]
    public string ConfirmPassword { get; set; } = string.Empty;
}
