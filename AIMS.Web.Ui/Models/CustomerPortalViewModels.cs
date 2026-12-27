using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public sealed class CustomerInvitationViewModel
{
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? InvitationUrl { get; set; }
}

public sealed class AcceptInvitationViewModel
{
    [Required]
    public Guid UserId { get; set; }

    [Required]
    public string Token { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), MinLength(8)]
    public string Password { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(Password))]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class CustomerPortalProductViewModel
{
    public long ProductId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal SellingPrice { get; set; }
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

    [Required, StringLength(11)]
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

    [Required, DataType(DataType.Password), MinLength(8)]
    public string NewPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(NewPassword))]
    public string ConfirmPassword { get; set; } = string.Empty;
}
