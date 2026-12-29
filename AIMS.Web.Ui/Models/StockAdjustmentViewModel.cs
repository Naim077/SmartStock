using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public class StockAdjustmentViewModel
{
    public long DocumentId { get; set; }

    [Range(1, long.MaxValue, ErrorMessage = "Select a warehouse.")]
    public long WarehouseId { get; set; }

    [Required, StringLength(100)]
    public string ChangeKind { get; set; } = "Correction";

    [Required, StringLength(1000)]
    public string Reason { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? EvidenceReference { get; set; }

    public List<StockAdjustmentLineViewModel> Lines { get; set; } = new();
}

public class StockAdjustmentLineViewModel
{
    [Range(1, long.MaxValue)]
    public long ProductId { get; set; }

    [Range(1, long.MaxValue)]
    public long ProductBatchId { get; set; }

    [Required, StringLength(100)]
    public string Bucket { get; set; } = "Available";

    [Range(typeof(decimal), "-999999999", "999999999")]
    public decimal QuantityDelta { get; set; }

    [Range(typeof(decimal), "0", "999999999")]
    public decimal? CountedQuantity { get; set; }

    // Optional override used when a positive adjustment has no existing WAC/default cost.
    [Range(typeof(decimal), "0.01", "999999999", ErrorMessage = "Unit cost must be greater than zero.")]
    public decimal? ApprovedUnitCost { get; set; }
}
