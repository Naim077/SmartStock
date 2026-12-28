using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public sealed class GoodsReceiptReversalViewModel
{
    public long OriginalGoodsReceiptId { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public long PurchaseOrderId { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public string WarehouseName { get; set; } = string.Empty;
    public DateTime ReceivedUtc { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public decimal PayableAmount { get; set; }
    public bool AlreadyReversed { get; set; }
    public bool HasDraftReversal { get; set; }
    public long? ReversalDocumentId { get; set; }
    public string? ReversalStatus { get; set; }
    public string? ExistingReason { get; set; }

    [Required, StringLength(500, MinimumLength = 3)]
    public string Reason { get; set; } = string.Empty;
}
