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
    [Range(typeof(decimal), "0", "999999999", ErrorMessage = "Quantity must be between 0 and 999,999,999.")]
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
    [Range(typeof(decimal), "0", "999999999", ErrorMessage = "Quantity must be between 0 and 999,999,999.")]
    public decimal Quantity { get; set; }
    [Required, StringLength(50)]
    public string Disposition { get; set; } = "Restock";
}
public sealed class StockTransferEntryViewModel
{
    [Range(1, long.MaxValue, ErrorMessage = "Select a source warehouse.")]
    public long SourceWarehouseId { get; set; }
    [Range(1, long.MaxValue, ErrorMessage = "Select a destination warehouse.")]
    public long DestinationWarehouseId { get; set; }
    [Required, StringLength(1000)] public string Reason { get; set; } = "";
    [MinLength(1, ErrorMessage = "Add at least one transfer line.")]
    public List<StockTransferLineEntryViewModel> Lines { get; set; } = new() { new() };
}
public sealed class StockTransferLineEntryViewModel
{
    [Range(1, long.MaxValue, ErrorMessage = "Select a product batch.")]
    public long ProductBatchId { get; set; }
    [Required, StringLength(450)] public string Bucket { get; set; } = "Available";
    [StringLength(450)] public string? DestinationBucket { get; set; }
    [Range(typeof(decimal), "0.01", "999999999", ErrorMessage = "Transfer quantity must be greater than zero.")]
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
