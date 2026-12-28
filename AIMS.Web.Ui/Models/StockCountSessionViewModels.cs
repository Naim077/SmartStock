namespace AIMS.Web.Ui.Models;

public sealed class StockCountSessionRowViewModel
{
    public long DocumentId { get; set; }
    public string DocumentNo { get; set; } = string.Empty;
    public long WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public int LineCount { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public bool IsStale { get; set; }
}

public sealed class StockCountSessionDetailsViewModel
{
    public long DocumentId { get; set; }
    public string DocumentNo { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string? EvidenceReference { get; set; }
    public string Status { get; set; } = string.Empty;
    public int VersionNo { get; set; }
    public DateTime CreatedUtc { get; set; }
    public bool IsStale { get; set; }
    public List<StockCountSessionLineViewModel> Lines { get; set; } = new();
}

public sealed class StockCountSessionLineViewModel
{
    public long ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public long ProductBatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public string Bucket { get; set; } = string.Empty;
    public decimal ExpectedQuantity { get; set; }
    public decimal CountedQuantity { get; set; }
    public decimal Variance => CountedQuantity - ExpectedQuantity;
    public long CapturedProductMovementVersion { get; set; }
    public long CurrentProductMovementVersion { get; set; }
    public long CapturedBucketMovementVersion { get; set; }
    public long CurrentBucketMovementVersion { get; set; }
    public decimal CurrentQuantity { get; set; }
    public bool IsStale =>
        CapturedProductMovementVersion != CurrentProductMovementVersion ||
        CapturedBucketMovementVersion != CurrentBucketMovementVersion ||
        ExpectedQuantity != CurrentQuantity;
}
