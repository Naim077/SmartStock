namespace AIMS.DataAccess.Interface;

public sealed record InventoryPostingResult(bool Succeeded, bool AlreadyPosted, long? PostingId, string? ErrorMessage)
{
    public static InventoryPostingResult Success(long? postingId, bool alreadyPosted = false) =>
        new(true, alreadyPosted, postingId, null);

    public static InventoryPostingResult Failure(string message) =>
        new(false, false, null, message);
}

public interface IInventoryPostingService
{
    Task<InventoryPostingResult> PostGoodsReceiptAsync(long documentId, Guid actorUserId);
    Task<InventoryPostingResult> PostGoodsReceiptReversalAsync(long documentId, Guid actorUserId);
    Task<InventoryPostingResult> PostSaleAsync(long documentId, Guid actorUserId);
    Task<InventoryPostingResult> PostSalesReturnAsync(long documentId, Guid actorUserId);
    Task<InventoryPostingResult> PostStockTransferAsync(long documentId, Guid actorUserId);
    Task<InventoryPostingResult> ApproveStockAdjustmentAsync(long documentId, Guid actorUserId);
}
