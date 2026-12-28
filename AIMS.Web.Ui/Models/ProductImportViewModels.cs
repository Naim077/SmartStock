namespace AIMS.Web.Ui.Models;

public sealed class ProductImportIndexViewModel
{
    public List<ProductImportBatchRowViewModel> Batches { get; set; } = new();
}

public sealed class ProductImportBatchRowViewModel
{
    public long ImportBatchId { get; set; }
    public string SourceName { get; set; } = string.Empty;
    public int SourceRowCount { get; set; }
    public string ValidationStatus { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
}

public sealed class ProductImportPreviewViewModel
{
    public long ImportBatchId { get; set; }
    public string SourceName { get; set; } = string.Empty;
    public int SourceRowCount { get; set; }
    public string ValidationStatus { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
    public string? ValidationSummary { get; set; }
    public List<ProductImportPreviewRowViewModel> Rows { get; set; } = new();
}

public sealed class ProductImportPreviewRowViewModel
{
    public int RowNumber { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string? Barcode { get; set; }
    public long CategoryId { get; set; }
    public string BaseUnit { get; set; } = string.Empty;
    public decimal SellingUnitPrice { get; set; }
    public decimal DefaultPurchaseUnitCost { get; set; }
    public decimal ManualReorderPoint { get; set; }
    public byte QuantityScale { get; set; }
    public decimal? QuantityIncrement { get; set; }
    public decimal PackQuantity { get; set; }
    public decimal MinimumOrderQuantity { get; set; }
    public long? PreferredSupplierId { get; set; }
    public string? ImageAssetReference { get; set; }
    public bool ExpiryTracked { get; set; }
    public List<string> Errors { get; set; } = new();
}
