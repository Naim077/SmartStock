namespace AIMS.Web.Ui.Models;

public sealed class CustomerDueReportRowViewModel
{
    public long CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public long InvoiceId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime BusinessDate { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public decimal InvoiceAmount { get; set; }
    public decimal AppliedAmount { get; set; }
    public decimal DueAmount { get; set; }
}

public sealed class CustomerDueReportViewModel
{
    public DateTime AsOfDate { get; set; }
    public List<CustomerDueReportRowViewModel> Rows { get; set; } = new();
    public decimal TotalDue { get; set; }
}

public sealed class SupplierPayableReportRowViewModel
{
    public long SupplierId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public long ReceiptId { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public DateTime BusinessDate { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public decimal ReceiptAmount { get; set; }
    public decimal AppliedAmount { get; set; }
    public decimal OutstandingAmount { get; set; }
}

public sealed class SupplierPayableReportViewModel
{
    public DateTime AsOfDate { get; set; }
    public List<SupplierPayableReportRowViewModel> Rows { get; set; } = new();
    public decimal TotalOutstanding { get; set; }
}

public sealed class StockLedgerReportRowViewModel
{
    public long StockMovementId { get; set; }
    public long PostingId { get; set; }
    public DateTime BusinessDate { get; set; }
    public long ProductId { get; set; }
    public string ProductSku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public long WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public long ProductBatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public string MovementKind { get; set; } = string.Empty;
    public decimal QuantityDelta { get; set; }
    public decimal ValueDelta { get; set; }
}

public sealed class StockLedgerReportViewModel
{
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public long? ProductId { get; set; }
    public long? WarehouseId { get; set; }
    public List<StockLedgerReportRowViewModel> Rows { get; set; } = new();
}
