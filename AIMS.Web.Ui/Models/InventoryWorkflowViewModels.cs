using System.ComponentModel.DataAnnotations;
namespace AIMS.Web.Ui.Models;

public sealed class GoodsReceiptEntryViewModel
{
    public long PurchaseOrderId { get; set; }
    [StringLength(200)] public string? SupplierDeliveryReference { get; set; }
    public List<GoodsReceiptLineEntryViewModel> Lines { get; set; } = new();
}
public sealed class GoodsReceiptLineEntryViewModel
{
    public long PurchaseOrderLineId { get; set; }
    public decimal Quantity { get; set; }
    [StringLength(100)] public string? BatchNumber { get; set; }
    public DateTime? ExpiryDate { get; set; }
}
public sealed class ReturnEntryViewModel
{
    public long OriginalSaleId { get; set; }
    [Required, StringLength(1000)] public string Reason { get; set; } = "";
    public List<ReturnLineEntryViewModel> Lines { get; set; } = new();
}
public sealed class ReturnLineEntryViewModel
{
    public long OriginalAllocationId { get; set; }
    public decimal Quantity { get; set; }
    public string Disposition { get; set; } = "Restock";
}
public sealed class StockTransferEntryViewModel
{
    public long SourceWarehouseId { get; set; }
    public long DestinationWarehouseId { get; set; }
    [Required, StringLength(1000)] public string Reason { get; set; } = "";
    public List<StockTransferLineEntryViewModel> Lines { get; set; } = new() { new() };
}
public sealed class StockTransferLineEntryViewModel
{
    public long ProductBatchId { get; set; }
    [StringLength(450)] public string Bucket { get; set; } = "Available";
    [StringLength(450)] public string? DestinationBucket { get; set; }
    public decimal Quantity { get; set; }
}
public sealed class ReturnAllocationOptionViewModel
{
    public long AllocationId { get; set; }
    public string ProductName { get; set; } = "";
    public long ProductBatchId { get; set; }
    public decimal SoldQuantity { get; set; }
    public decimal ReturnedQuantity { get; set; }
    public decimal RemainingQuantity => SoldQuantity - ReturnedQuantity;
}
