namespace AIMS.Web.Ui.Models;

public sealed class SalesReportRowViewModel
{
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime BusinessDate { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "BDT";
    public decimal NetSales { get; set; }
    public decimal CostOfGoodsSold { get; set; }
    public decimal GrossMargin { get; set; }
    public decimal MarginPercent { get; set; }
}

public sealed class SalesReportViewModel
{
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public long? WarehouseId { get; set; }
    public List<SalesReportRowViewModel> Rows { get; set; } = new();
    public decimal TotalNetSales { get; set; }
    public decimal TotalCogs { get; set; }
    public decimal TotalGrossMargin { get; set; }
}

public sealed class PurchaseReceiptReportRowViewModel
{
    public long ReceiptId { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public DateTime BusinessDate { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "BDT";
    public decimal ReceivedQuantity { get; set; }
    public decimal InventoryValue { get; set; }
    public decimal PayableAmount { get; set; }
}

public sealed class PurchaseReceiptReportViewModel
{
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public long? WarehouseId { get; set; }
    public List<PurchaseReceiptReportRowViewModel> Rows { get; set; } = new();
    public decimal TotalInventoryValue { get; set; }
    public decimal TotalPayable { get; set; }
}

public sealed class ExpiringStockReportRowViewModel
{
    public long ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public long ProductBatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public DateTime ExpiryDate { get; set; }
    public int DaysUntilExpiry { get; set; }
    public decimal AvailableQuantity { get; set; }
}

public sealed class ExpiringStockReportViewModel
{
    public DateTime AsOfDate { get; set; }
    public DateTime ThroughDate { get; set; }
    public List<ExpiringStockReportRowViewModel> Rows { get; set; } = new();
}

public sealed class DeadStockReportRowViewModel
{
    public long ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public long ProductBatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public decimal AvailableQuantity { get; set; }
    public DateTime? LastMovementUtc { get; set; }
    public int DaysWithoutMovement { get; set; }
}

public sealed class DeadStockReportViewModel
{
    public DateTime AsOfDate { get; set; }
    public int ThresholdDays { get; set; }
    public List<DeadStockReportRowViewModel> Rows { get; set; } = new();
}
