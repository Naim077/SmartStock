using AIMS.Entities;

namespace AIMS.Web.Ui.Models;

public sealed class SupplierLedgerViewModel
{
    public Supplier Supplier { get; set; } = null!;
    public decimal TotalReceipts { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal TotalReversed { get; set; }
    public decimal Outstanding { get; set; }
    public List<SupplierLedgerReceiptRowViewModel> Receipts { get; set; } = new();
    public List<SupplierLedgerPaymentRowViewModel> Payments { get; set; } = new();
}

public sealed class SupplierLedgerReceiptRowViewModel
{
    public long DocumentId { get; set; }
    public string DocumentNo { get; set; } = string.Empty;
    public DateTime PostedUtc { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public string Status { get; set; } = "Posted";
    public decimal ReceiptAmount { get; set; }
    public decimal AllocatedAmount { get; set; }
    public decimal OutstandingAmount { get; set; }
}

public sealed class SupplierLedgerPaymentRowViewModel
{
    public long DocumentId { get; set; }
    public string DocumentNo { get; set; } = string.Empty;
    public DateTime PostedUtc { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public decimal Amount { get; set; }
    public decimal AllocatedAmount { get; set; }
    public string Method { get; set; } = string.Empty;
    public string? Reference { get; set; }
    public string Status { get; set; } = "Paid";
}
