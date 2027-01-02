using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIMS.DataAccess.Interface;
using AIMS.Entities;
using Microsoft.EntityFrameworkCore;

namespace AIMS.DataAccess.Implementation;

public sealed class InventoryPostingService : IInventoryPostingService
{
    private const string Available = "Available";
    private const string Damaged = "Damaged";
    private readonly ApplicationDbContext _db;

    public InventoryPostingService(ApplicationDbContext db) => _db = db;

    public Task<InventoryPostingResult> PostGoodsReceiptAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "GoodsReceipt", "goods-receipt.post", ApplyGoodsReceiptAsync);

    public Task<InventoryPostingResult> PostGoodsReceiptReversalAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "GoodsReceiptReversal", "goods-receipt.reverse", ApplyGoodsReceiptReversalAsync);

    public Task<InventoryPostingResult> PostSaleAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "Sale", "sale.fulfill", ApplySaleAsync);

    public Task<InventoryPostingResult> PostSalesReturnAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "SalesReturn", "sales-return.post", ApplyReturnAsync);

    public Task<InventoryPostingResult> PostStockTransferAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "StockTransfer", "stock-transfer.post", ApplyTransferAsync);

    public Task<InventoryPostingResult> ApproveStockAdjustmentAsync(long id, Guid actor) =>
        ExecuteAsync(id, actor, "StockChange", "stock-adjustment.approve", ApplyAdjustmentAsync);

    private async Task<InventoryPostingResult> ExecuteAsync(
        long documentId, Guid actorId, string kind, string operation,
        Func<Document, Posting, Task<string?>> apply)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var document = await _db.Documents
                .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK, ROWLOCK) WHERE [DocumentId] = {documentId}")
                .SingleOrDefaultAsync();
            if (document == null || !document.DocumentKind.Equals(kind, StringComparison.OrdinalIgnoreCase))
                return await FailAsync(tx, "The document does not exist or has the wrong document type.");

            var existing = await _db.Postings.SingleOrDefaultAsync(x =>
                x.DocumentId == documentId && x.VersionNo == document.CurrentVersionNo);
            if (existing != null)
            {
                await tx.CommitAsync();
                return InventoryPostingResult.Success(existing.PostingId, true);
            }

            var expectedStatus = kind.Equals("StockChange", StringComparison.OrdinalIgnoreCase)
                ? "Submitted"
                : "Draft";

            if (kind.Equals("Sale", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(document.DocumentNo))
                await AssignSequentialInvoiceNumberAsync(document);
            if (!document.Status.Equals(expectedStatus, StringComparison.OrdinalIgnoreCase))
                return await FailAsync(tx, kind.Equals("StockChange", StringComparison.OrdinalIgnoreCase)
                    ? "Only submitted stock adjustments can be approved and posted."
                    : "Only draft documents can be posted.");

            if (kind.Equals("StockChange", StringComparison.OrdinalIgnoreCase))
            {
                var submittedChange = await _db.StockChanges.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == documentId);
                var submittedLines = await _db.StockChangeLines.AsNoTracking()
                    .Where(x => x.DocumentId == documentId)
                    .OrderBy(x => x.LineId)
                    .ToListAsync();
                var submittedSnapshot = await _db.DocumentVersions.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == documentId &&
                                               x.VersionNo == document.CurrentVersionNo);

                if (submittedChange == null || submittedLines.Count == 0 || submittedSnapshot == null)
                    return await FailAsync(tx, "The submitted adjustment snapshot is missing. Reopen and submit the draft again.");

                var submittedPayload = JsonSerializer.Serialize(new
                {
                    document.DocumentId,
                    document.DocumentKind,
                    document.CurrentVersionNo,
                    document.CurrencyCode,
                    submittedChange.ChangeKind,
                    submittedChange.Reason,
                    submittedChange.EvidenceReference,
                    submittedChange.WarehouseId,
                    Lines = submittedLines
                });
                var submittedHash = SHA256.HashData(Encoding.UTF8.GetBytes(submittedPayload));
                if (!CryptographicOperations.FixedTimeEquals(submittedHash, submittedSnapshot.PayloadHash))
                    return await FailAsync(tx, "The submitted adjustment was changed after submission. Reopen it, review the current stock, and submit a new version.");
            }

            var key = RequestKey(actorId, operation, documentId, document.CurrentVersionNo);
            var request = await _db.IdempotencyRequests.SingleOrDefaultAsync(x =>
                x.ActorUserId == actorId && x.Operation == operation && x.RequestKey == key);
            if (request?.RequestStatus.Equals("Completed", StringComparison.OrdinalIgnoreCase) == true)
            {
                var previous = await _db.Postings.SingleOrDefaultAsync(x => x.RequestId == request.RequestId);
                if (previous != null)
                {
                    await tx.CommitAsync();
                    return InventoryPostingResult.Success(previous.PostingId, true);
                }
            }
            if (request != null)
                return await FailAsync(tx, "A previous posting request is still being processed. Refresh and retry.");

            request = new IdempotencyRequest
            {
                ActorUserId = actorId,
                Operation = operation,
                RequestKey = key,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes($"{operation}|{documentId}|{document.CurrentVersionNo}")),
                RequestStatus = "InProgress",
                CreatedUtc = DateTime.UtcNow
            };
            _db.IdempotencyRequests.Add(request);
            await _db.SaveChangesAsync();

            var versionExists = await _db.DocumentVersions.AnyAsync(x =>
                x.DocumentId == documentId && x.VersionNo == document.CurrentVersionNo);
            if (!versionExists)
            {
                var json = JsonSerializer.Serialize(new
                {
                    document.DocumentId,
                    document.DocumentKind,
                    document.DocumentNo,
                    document.Status,
                    document.CurrentVersionNo,
                    document.CurrencyCode,
                    document.CreatedByUserId,
                    document.CreatedUtc
                });
                _db.DocumentVersions.Add(new DocumentVersion
                {
                    DocumentId = documentId,
                    VersionNo = document.CurrentVersionNo,
                    PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(json)),
                    SnapshotJson = json,
                    CapturedByUserId = actorId,
                    CapturedUtc = DateTime.UtcNow
                });
                await _db.SaveChangesAsync();
            }

            var posting = new Posting
            {
                DocumentId = documentId,
                VersionNo = document.CurrentVersionNo,
                RequestId = request.RequestId,
                ActorUserId = actorId,
                PostedUtc = DateTime.UtcNow,
                BusinessDate = BangladeshTime.Today,
                CorrelationId = Guid.NewGuid()
            };
            _db.Postings.Add(posting);
            await _db.SaveChangesAsync();

            var error = await apply(document, posting);
            if (!string.IsNullOrWhiteSpace(error))
                return await FailAsync(tx, error);

            document.Status = "Posted";
            request.RequestStatus = "Completed";
            request.CompletedUtc = DateTime.UtcNow;
            request.ResultJson = JsonSerializer.Serialize(new { posting.PostingId, document.DocumentId, document.CurrentVersionNo });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return InventoryPostingResult.Success(posting.PostingId);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await FailAsync(tx, "Inventory changed during posting. No changes were committed; refresh and retry.");
        }
        catch (DbUpdateException)
        {
            return await FailAsync(tx, "The posting conflicted with another inventory operation. No changes were committed.");
        }
        catch (Exception)
        {
            return await FailAsync(tx, "The posting failed. No inventory changes were committed.");
        }
    }

    private async Task AssignSequentialInvoiceNumberAsync(Document document)
    {
        // The posting transaction is serializable. Locking the singleton settings
        // row serializes invoice-number allocation across concurrent sale postings.
        var settings = await _db.BusinessSettingses
            .FromSqlInterpolated($"SELECT * FROM [ss].[BusinessSettings] WITH (UPDLOCK, HOLDLOCK) WHERE [SettingsId] = 1")
            .AsNoTracking()
            .SingleOrDefaultAsync();

        var prefix = new string((settings?.InvoicePrefix ?? "INV")
            .Trim()
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(20)
            .ToArray());
        if (string.IsNullOrWhiteSpace(prefix))
            prefix = "INV";

        var seriesPrefix = $"{prefix}-{DateTime.UtcNow:yyyy}-";
        var latestNumber = await _db.Documents.AsNoTracking()
            .Where(x => x.DocumentKind == "Sale" && x.DocumentNo != null &&
                        x.DocumentNo.StartsWith(seriesPrefix))
            .OrderByDescending(x => x.DocumentId)
            .Select(x => x.DocumentNo)
            .FirstOrDefaultAsync();

        long currentSequence = 0;
        if (!string.IsNullOrWhiteSpace(latestNumber) &&
            latestNumber.StartsWith(seriesPrefix, StringComparison.Ordinal) &&
            long.TryParse(latestNumber[seriesPrefix.Length..], out var parsedSequence))
            currentSequence = parsedSequence;

        document.DocumentNo = $"{seriesPrefix}{checked(currentSequence + 1):D6}";
    }

    private async Task<string?> ApplyGoodsReceiptAsync(Document document, Posting posting)
    {
        var receipt = await _db.GoodsReceipts.SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (receipt == null) return "Goods receipt header not found.";

        var po = await _db.PurchaseOrders
            .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {receipt.PurchaseOrderId}")
            .SingleOrDefaultAsync();
        if (po == null) return "Purchase order not found.";

        var poDocument = await _db.Documents
            .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {po.DocumentId}")
            .SingleOrDefaultAsync();
        if (poDocument == null ||
            !(poDocument.Status.Equals("Approved", StringComparison.OrdinalIgnoreCase) ||
              poDocument.Status.Equals("PartiallyReceived", StringComparison.OrdinalIgnoreCase)))
            return "Goods can only be received against an approved or partially received purchase order.";

        var lines = await _db.GoodsReceiptLines.Where(x => x.DocumentId == document.DocumentId)
            .OrderBy(x => x.LineId).ToListAsync();
        if (lines.Count == 0) return "Add at least one receipt line.";

        var poLines = await _db.PurchaseOrderLines
            .FromSqlInterpolated($"SELECT * FROM [ss].[PurchaseOrderLine] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {po.DocumentId}")
            .ToListAsync();
        var poLineMap = poLines.ToDictionary(x => x.LineId);
        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var batches = await _db.ProductBatches.Where(x => batchIds.Contains(x.ProductBatchId))
            .ToDictionaryAsync(x => x.ProductBatchId);
        var requestedByPoLine = lines.GroupBy(x => x.PurchaseOrderLineId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        foreach (var line in lines)
        {
            if (line.Quantity <= 0 || line.UnitCost < 0)
                return "Receipt quantities must be positive and unit costs cannot be negative.";
            if (line.PurchaseOrderId != po.DocumentId ||
                !poLineMap.TryGetValue(line.PurchaseOrderLineId, out var poLine) ||
                poLine.ProductId != line.ProductId || poLine.UnitCost != line.UnitCost)
                return "A receipt line does not match the approved purchase order.";
            if (!batches.TryGetValue(line.ProductBatchId, out var batch) ||
                batch.ProductId != line.ProductId || batch.WarehouseId != po.WarehouseId)
                return "Every received batch must belong to the purchase order's warehouse.";
            if (!line.Bucket.Equals(Available, StringComparison.OrdinalIgnoreCase))
                return "Goods receipts must add stock to the Available bucket.";
        }
        foreach (var pair in requestedByPoLine)
        {
            if (!poLineMap.TryGetValue(pair.Key, out var poLine))
                return "Receipt line references an unknown purchase order line.";
            if (pair.Value > poLine.OrderedQuantity - poLine.ClosedQuantity - poLine.NetReceivedQuantity)
                return "The receipt exceeds the outstanding purchase-order quantity.";
        }

        var bucketBalances = new Dictionary<(long, string), StockBalance>();
        var productBalances = new Dictionary<(long, long), ProductStockBalance>();
        foreach (var line in lines)
        {
            var batch = batches[line.ProductBatchId];
            var value = Money(line.Quantity * line.UnitCost);
            line.InventoryValue = value;
            line.PayableAmount = value;
            batch.FirstReceivedUtc ??= posting.PostedUtc;

            var bb = await GetBucketAsync(bucketBalances, batch.ProductBatchId, Available, line.ProductId);
            bb.Quantity = Qty(bb.Quantity + line.Quantity);
            bb.MovementVersion++;
            bb.LastPostingId = posting.PostingId;

            var pb = await GetProductAsync(productBalances, po.WarehouseId, line.ProductId);
            pb.Quantity = Qty(pb.Quantity + line.Quantity);
            pb.InventoryValue = Money(pb.InventoryValue + value);
            pb.MovementVersion++;
            pb.LastPostingId = posting.PostingId;

            var poLine = poLineMap[line.PurchaseOrderLineId];
            poLine.NetReceivedQuantity = Qty(poLine.NetReceivedQuantity + line.Quantity);
            _db.StockMovements.Add(new StockMovement
            {
                PostingId = posting.PostingId,
                SourceLineId = line.LineId,
                ProductId = line.ProductId,
                ProductBatchId = batch.ProductBatchId,
                Bucket = Available,
                MovementKind = "GoodsReceipt",
                QuantityDelta = line.Quantity,
                ValueDelta = value,
                Reason = $"Goods receipt {document.DocumentId}"
            });
        }

        var totalPayable = Money(lines.Sum(x => x.PayableAmount));
        if (totalPayable > 0m)
        {
            // A posted goods receipt creates supplier payable on its own posting.
            // Supplier payments later debit and allocate against this credit entry.
            _db.AccountEntries.Add(new AccountEntry
            {
                PostingId = posting.PostingId,
                SupplierId = po.SupplierId,
                EntryKind = "SupplierReceipt",
                Side = "Credit",
                Amount = totalPayable
            });
        }

        var complete = poLineMap.Values.All(x => x.NetReceivedQuantity + x.ClosedQuantity >= x.OrderedQuantity);
        poDocument.Status = complete ? "Received" : "PartiallyReceived";
        po.FinalReceiptUtc = complete ? posting.PostedUtc : null;
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> ApplyGoodsReceiptReversalAsync(Document document, Posting posting)
    {
        var reversal = await _db.GoodsReceiptReversals
            .SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (reversal != null)
            return "This reversal document has already been posted or linked.";

        var snapshot = await _db.DocumentVersions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId &&
                                       x.VersionNo == document.CurrentVersionNo);
        if (snapshot == null)
            return "The reversal request snapshot is missing. Reopen the reversal request and try again.";

        var snapshotHash = SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.SnapshotJson));
        if (!CryptographicOperations.FixedTimeEquals(snapshotHash, snapshot.PayloadHash))
            return "The reversal request snapshot failed its integrity check. Reopen it and ask the Owner to review the request.";

        using var snapshotJson = JsonDocument.Parse(snapshot.SnapshotJson);
        if (!snapshotJson.RootElement.TryGetProperty("OriginalGoodsReceiptId", out var originalIdValue) ||
            !originalIdValue.TryGetInt64(out var originalReceiptId) ||
            originalReceiptId <= 0 ||
            !snapshotJson.RootElement.TryGetProperty("Reason", out var reasonValue))
            return "The reversal request does not contain a valid original receipt and reason.";

        var reason = reasonValue.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length < 3 || reason.Length > 500)
            return "Enter a reversal reason between 3 and 500 characters.";
        if (!string.Equals(document.DocumentNo, $"GRN-REV-{originalReceiptId}", StringComparison.Ordinal))
            return "The reversal document reference does not match the original goods receipt.";

        var originalDocument = await _db.Documents.FromSqlInterpolated(
            $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {originalReceiptId}")
            .SingleOrDefaultAsync();
        var originalReceipt = await _db.GoodsReceipts
            .SingleOrDefaultAsync(x => x.DocumentId == originalReceiptId);
        if (originalDocument == null || originalReceipt == null ||
            originalDocument.DocumentKind != "GoodsReceipt" ||
            !originalDocument.Status.Equals("Posted", StringComparison.OrdinalIgnoreCase))
            return "Only a posted goods receipt can be reversed.";

        if (await _db.GoodsReceiptReversals.AnyAsync(x => x.OriginalGoodsReceiptId == originalReceiptId))
            return "This goods receipt already has a reversal. A receipt can be reversed only once.";

        var originalPosting = await _db.Postings.SingleOrDefaultAsync(x =>
            x.DocumentId == originalReceiptId && x.VersionNo == originalDocument.CurrentVersionNo);
        if (originalPosting == null)
            return "The original goods receipt posting could not be found.";

        var lines = await _db.GoodsReceiptLines
            .Where(x => x.DocumentId == originalReceiptId)
            .OrderBy(x => x.LineId)
            .ToListAsync();
        if (lines.Count == 0)
            return "The original goods receipt has no lines to reverse.";

        var po = await _db.PurchaseOrders.FromSqlInterpolated(
            $"SELECT * FROM [ss].[PurchaseOrder] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {originalReceipt.PurchaseOrderId}")
            .SingleOrDefaultAsync();
        var poDocument = po == null ? null : await _db.Documents.FromSqlInterpolated(
            $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {originalReceipt.PurchaseOrderId}")
            .SingleOrDefaultAsync();
        if (po == null || poDocument == null ||
            poDocument.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
            return "The linked purchase order is missing or cancelled; this receipt cannot be reversed.";

        var poLines = await _db.PurchaseOrderLines.FromSqlInterpolated(
            $"SELECT * FROM [ss].[PurchaseOrderLine] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {po.DocumentId}")
            .ToListAsync();
        var poLineMap = poLines.ToDictionary(x => x.LineId);
        if (lines.Any(x => !poLineMap.ContainsKey(x.PurchaseOrderLineId) ||
                           poLineMap[x.PurchaseOrderLineId].ProductId != x.ProductId ||
                           poLineMap[x.PurchaseOrderLineId].NetReceivedQuantity < x.Quantity))
            return "The purchase order's received quantities no longer match this goods receipt.";

        var originalLineIds = lines.Select(line => line.LineId).ToArray();
        var originalMovements = await _db.StockMovements.AsNoTracking()
            .Where(x => x.PostingId == originalPosting.PostingId &&
                        originalLineIds.Contains(x.SourceLineId))
            .ToListAsync();
        if (originalMovements.Count != lines.Count ||
            lines.Any(line => !originalMovements.Any(movement =>
                movement.SourceLineId == line.LineId &&
                movement.ProductBatchId == line.ProductBatchId &&
                movement.ProductId == line.ProductId &&
                movement.MovementKind == "GoodsReceipt" &&
                movement.Bucket == Available &&
                movement.QuantityDelta == line.Quantity &&
                movement.ValueDelta == line.InventoryValue)))
            return "The original receipt movement history is incomplete or does not match its source lines.";

        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var laterMovementExists = await _db.StockMovements.AsNoTracking()
            .AnyAsync(x => batchIds.Contains(x.ProductBatchId) && x.PostingId != originalPosting.PostingId);
        if (laterMovementExists)
            return "This receipt's batches have subsequent stock movements. Return or reconcile those quantities through a separate authorized workflow; the original receipt cannot be erased.";

        var batches = await _db.ProductBatches
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToDictionaryAsync(x => x.ProductBatchId);
        if (batches.Count != batchIds.Length ||
            lines.Any(line => !batches.TryGetValue(line.ProductBatchId, out var batch) ||
                              batch.ProductId != line.ProductId ||
                              batch.WarehouseId != po.WarehouseId ||
                              !line.Bucket.Equals(Available, StringComparison.OrdinalIgnoreCase)))
            return "The receipt batches no longer match the original purchase-order warehouse.";

        var bucketBalances = new Dictionary<(long, string), StockBalance>();
        var productBalances = new Dictionary<(long, long), ProductStockBalance>();
        var quantitiesByProduct = lines.GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var valuesByProduct = lines.GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => Money(g.Sum(x => x.InventoryValue)));

        foreach (var line in lines)
        {
            if (line.Quantity <= 0m || line.UnitCost < 0m ||
                line.InventoryValue != Money(line.Quantity * line.UnitCost) ||
                line.PayableAmount != line.InventoryValue)
                return "A receipt line has invalid quantity, cost, inventory value or payable value.";

            var bucket = await GetBucketAsync(bucketBalances, line.ProductBatchId, Available, line.ProductId);
            if (bucket.Quantity != line.Quantity)
                return $"The full available quantity for batch {batches[line.ProductBatchId].BatchNumber ?? line.ProductBatchId.ToString()} is no longer present. No reversal was committed.";
        }

        foreach (var pair in quantitiesByProduct)
        {
            var product = await GetProductAsync(productBalances, po.WarehouseId, pair.Key);
            var newQuantity = Qty(product.Quantity - pair.Value);
            var newValue = Money(product.InventoryValue - valuesByProduct[pair.Key]);
            if (newQuantity < 0m || newValue < 0m)
                return "Reversal would make the warehouse quantity or inventory value negative.";
            if (newQuantity == 0m && newValue != 0m)
                return "Reversal would leave a non-zero inventory value with zero stock. Reconcile the product valuation before retrying.";
        }

        var totalPayable = Money(lines.Sum(x => x.PayableAmount));
        AccountEntry? originalPayable = null;
        if (totalPayable > 0m)
        {
            originalPayable = await _db.AccountEntries.FromSqlInterpolated(
                $"SELECT * FROM [ss].[AccountEntry] WITH (UPDLOCK, HOLDLOCK) WHERE [PostingId] = {originalPosting.PostingId} AND [SupplierId] = {po.SupplierId} AND [EntryKind] = {"SupplierReceipt"} AND [Side] = {"Credit"}")
                .SingleOrDefaultAsync();
            if (originalPayable == null || originalPayable.Amount != totalPayable)
                return "The original supplier payable entry is missing or does not match the receipt value.";

            var allocated = await _db.AccountAllocations
                .Where(x => x.CreditEntryId == originalPayable.AccountEntryId &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .SumAsync(x => (decimal?)x.Amount) ?? 0m;
            if (allocated > 0m)
                return "This goods receipt has already been settled or allocated. Reverse the supplier payment first, then retry the goods receipt reversal.";
        }

        foreach (var line in lines)
        {
            var batch = batches[line.ProductBatchId];
            var bucket = bucketBalances[(line.ProductBatchId, Available)];
            bucket.Quantity = Qty(bucket.Quantity - line.Quantity);
            bucket.MovementVersion++;
            bucket.LastPostingId = posting.PostingId;

            _db.StockMovements.Add(new StockMovement
            {
                PostingId = posting.PostingId,
                SourceLineId = line.LineId,
                ProductId = line.ProductId,
                ProductBatchId = batch.ProductBatchId,
                Bucket = Available,
                MovementKind = "GoodsReceiptReversal",
                QuantityDelta = -line.Quantity,
                ValueDelta = -line.InventoryValue,
                Reason = reason
            });
        }

        foreach (var pair in quantitiesByProduct)
        {
            var product = productBalances[(po.WarehouseId, pair.Key)];
            product.Quantity = Qty(product.Quantity - pair.Value);
            product.InventoryValue = Money(product.InventoryValue - valuesByProduct[pair.Key]);
            if (product.Quantity == 0m)
                product.InventoryValue = 0m;
            product.MovementVersion++;
            product.LastPostingId = posting.PostingId;
        }

        foreach (var lineGroup in lines.GroupBy(x => x.PurchaseOrderLineId))
        {
            var poLine = poLineMap[lineGroup.Key];
            var reversedQuantity = lineGroup.Sum(x => x.Quantity);
            poLine.NetReceivedQuantity = Qty(poLine.NetReceivedQuantity - reversedQuantity);
        }

        if (poDocument.Status.Equals("Closed", StringComparison.OrdinalIgnoreCase))
        {
            // A closed purchase order remains closed; its receipt history is still reversed.
        }
        else
        {
            var fullyReceived = poLines.All(x =>
                x.NetReceivedQuantity + x.ClosedQuantity >= x.OrderedQuantity);
            var anyReceived = poLines.Any(x => x.NetReceivedQuantity > 0m);
            poDocument.Status = fullyReceived ? "Received" :
                anyReceived ? "PartiallyReceived" : "Approved";
            po.FinalReceiptUtc = fullyReceived ? po.FinalReceiptUtc : null;
        }

        if (originalPayable != null)
        {
            var reversalEntry = new AccountEntry
            {
                PostingId = posting.PostingId,
                SupplierId = po.SupplierId,
                EntryKind = "SupplierReceiptReversal",
                Side = "Debit",
                Amount = totalPayable
            };
            _db.AccountEntries.Add(reversalEntry);
            await _db.SaveChangesAsync();

            _db.AccountAllocations.Add(new AccountAllocation
            {
                CreditEntryId = originalPayable.AccountEntryId,
                DebitEntryId = reversalEntry.AccountEntryId,
                Amount = totalPayable,
                AllocationKind = "SupplierReceiptReversal",
                RequestId = posting.RequestId,
                ActorUserId = posting.ActorUserId,
                AllocatedUtc = posting.PostedUtc,
                Reason = reason
            });
        }

        _db.GoodsReceiptReversals.Add(new GoodsReceiptReversal
        {
            DocumentId = document.DocumentId,
            OriginalGoodsReceiptId = originalReceiptId,
            PostingId = posting.PostingId,
            Reason = reason
        });
        originalDocument.Status = "Reversed";
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> ApplySaleAsync(Document document, Posting posting)
    {
        var sale = await _db.Sales.SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (sale == null)
            return "Sale header not found.";

        var customer = await _db.Customers
            .FromSqlInterpolated($"SELECT * FROM [ss].[Customer] WITH (UPDLOCK,HOLDLOCK) WHERE [CustomerId]={sale.CustomerId}")
            .SingleOrDefaultAsync();
        if (customer == null)
            return "The sale customer no longer exists.";

        var lines = await _db.SaleLines
            .Where(x => x.DocumentId == sale.DocumentId)
            .OrderBy(x => x.LineId)
            .ToListAsync();
        if (lines.Count == 0)
            return "Add at least one sale line.";

        var saleLineIds = lines.Select(x => x.LineId).ToArray();
        var documentLines = await _db.DocumentLines
            .Where(x => saleLineIds.Contains(x.LineId))
            .ToDictionaryAsync(x => x.LineId);
        if (documentLines.Count != lines.Count)
            return "A sale line is missing its source document line.";

        var checkoutSnapshots = new Dictionary<long, CheckoutReservationSnapshot>();
        foreach (var line in lines)
        {
            var snapshot = CheckoutReservationSnapshot.TryParse(documentLines[line.LineId].SourceReference);
            if (snapshot != null)
                checkoutSnapshots[line.LineId] = snapshot;
        }

        var isCustomerCheckout = checkoutSnapshots.Count > 0;
        if (isCustomerCheckout)
        {
            if (checkoutSnapshots.Count != lines.Count)
                return "The customer checkout reservation snapshot is incomplete.";

            var checkoutKeys = checkoutSnapshots.Values.Select(x => x.CheckoutKey).Distinct().ToArray();
            if (checkoutKeys.Length != 1)
                return "Sale lines do not belong to the same customer checkout.";

            foreach (var line in lines)
            {
                var snapshot = checkoutSnapshots[line.LineId];
                if (snapshot.Status != "Reserved" || snapshot.ExpiresUtc <= DateTime.UtcNow)
                    return "The customer checkout reservation has expired or was already released.";
                if (snapshot.Allocations.Count == 0 ||
                    snapshot.Allocations.Any(x => x.ProductBatchId <= 0 || x.Quantity <= 0m) ||
                    snapshot.Allocations.GroupBy(x => x.ProductBatchId).Any(x => x.Count() > 1) ||
                    Math.Abs(snapshot.Allocations.Sum(x => x.Quantity) - line.Quantity) > 0.01m)
                    return "The reserved batch quantities do not match the customer order quantity.";
            }
        }

        if (sale.TotalAmount <= 0m)
            return "The sale total must be greater than zero.";

        var checkoutAmount = Money(sale.CheckoutPaymentAmount ?? 0m);
        if (checkoutAmount < 0m || checkoutAmount > Money(sale.TotalAmount))
            return "The checkout payment amount is invalid.";
        if (!WalkInCheckoutRules.IsFullyPaid(customer, sale.TotalAmount, checkoutAmount))
            return "Walk-in sales must be paid in full before stock can be issued.";
        if (checkoutAmount > 0m)
        {
            if (!WalkInCheckoutRules.IsValidPaymentMethod(customer, sale.CheckoutPaymentMethod))
                return customer.IsWalkIn
                    ? "Walk-in sales must be settled in cash at the counter."
                    : "Select a valid checkout payment method.";
            if (sale.CheckoutPaymentMethod == "Cash" &&
                (!sale.CheckoutCashTenderedAmount.HasValue ||
                 sale.CheckoutCashTenderedAmount.Value < checkoutAmount))
                return "Cash received must cover the complete checkout payment.";
            if (sale.CheckoutPaymentMethod is "BankTransfer" or "Cheque" &&
                string.IsNullOrWhiteSpace(sale.CheckoutPaymentReference))
                return "A bank-transfer or cheque reference is required.";
        }
        else if (customer.IsWalkIn)
        {
            return "Walk-in sales must have a full checkout payment.";
        }

        // Enforce the credit limit against the posted net customer ledger balance,
        // including opening balances, receipts, returns and reversal postings.
        // Checkout receipts reduce this sale's new exposure before the limit check.
        if (customer.CreditLimit < 0m)
            return "The customer's configured credit limit is invalid.";

        var currentCustomerDue = await CustomerLedgerBalance.GetOutstandingAsync(_db, customer.CustomerId);
        CustomerCreditLimitAssessment creditAssessment;
        try
        {
            creditAssessment = CustomerCreditLimitRules.Assess(
                currentCustomerDue, sale.TotalAmount, checkoutAmount, customer.CreditLimit);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "The customer credit settings or checkout payment amount is invalid.";
        }

        if (!creditAssessment.IsWithinLimit)
        {
            return $"Credit limit exceeded for {customer.Name}. Current balance due: {creditAssessment.CurrentDue:N2} BDT; " +
                   $"this sale's unpaid amount: {Money(creditAssessment.SaleAmount - creditAssessment.CheckoutPaymentAmount):N2} BDT; " +
                   $"projected balance: {creditAssessment.ProjectedDue:N2} BDT; credit limit: {creditAssessment.CreditLimit:N2} BDT.";
        }

        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId) && x.IsActive)
            .ToDictionaryAsync(x => x.ProductId);
        if (products.Count != productIds.Length)
            return "A sale product no longer exists or is inactive.";

        var bucketBalances = new Dictionary<(long, string), StockBalance>();
        var productBalances = new Dictionary<(long, long), ProductStockBalance>();
        var unitCosts = new Dictionary<long, decimal>();

        // Lock and read each aggregate product balance before approving the
        // pricing snapshot. The same locked WAC values are then used for COGS.
        foreach (var productId in productIds)
        {
            var productBalance = await GetProductAsync(productBalances, sale.WarehouseId, productId);
            unitCosts[productId] = productBalance.Quantity > 0m
                ? Money(productBalance.InventoryValue / productBalance.Quantity)
                : Money(products[productId].DefaultPurchaseUnitCost);
        }

        var discountApprovalPercent = await _db.BusinessSettingses.AsNoTracking()
            .Select(x => x.DiscountApprovalPercent)
            .FirstOrDefaultAsync();
        var pricingAssessment = SalePricingApprovalRules.Assess(
            sale, document.CurrentVersionNo, lines, unitCosts, discountApprovalPercent);
        if (pricingAssessment.RequiresApproval)
        {
            var approvedSnapshot = await _db.DocumentVersions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId &&
                                           x.VersionNo == document.CurrentVersionNo);
            if (approvedSnapshot == null ||
                !CryptographicOperations.FixedTimeEquals(
                    approvedSnapshot.PayloadHash, pricingAssessment.PayloadHash))
                return "Sale pricing or inventory cost changed after review. Reopen the draft and request pricing approval again.";

            if (pricingAssessment.HasDiscount &&
                !await _db.Approvals.AnyAsync(x =>
                    x.DocumentId == document.DocumentId &&
                    x.VersionNo == document.CurrentVersionNo &&
                    x.Purpose == "SalesDiscount" &&
                    x.Decision == "Approved"))
                return "This sale contains a discount and requires Owner/Manager approval before fulfilment.";

            if (pricingAssessment.HasBelowCostLine &&
                !await _db.Approvals.AnyAsync(x =>
                    x.DocumentId == document.DocumentId &&
                    x.VersionNo == document.CurrentVersionNo &&
                    x.Purpose == "BelowCostSale" &&
                    x.Decision == "Approved"))
                return "This sale contains a below-cost line and requires Owner approval before fulfilment.";
        }

        var today = BangladeshTime.Today;
        var batches = await _db.ProductBatches
            .Where(x => x.WarehouseId == sale.WarehouseId &&
                        productIds.Contains(x.ProductId) &&
                        (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date >= today))
            .ToListAsync();
        var byProduct = products.Keys.ToDictionary(
            productId => productId,
            productId => BatchAllocationPlanner.OrderBatches(
                    batches.Where(batch => batch.ProductId == productId),
                    products[productId].ExpiryTracked)
                .ToList());

        foreach (var productId in productIds)
        {
            if (!byProduct.ContainsKey(productId))
                byProduct[productId] = new List<ProductBatch>();

            if (isCustomerCheckout)
            {
                foreach (var line in lines.Where(x => x.ProductId == productId))
                {
                    foreach (var allocation in checkoutSnapshots[line.LineId].Allocations)
                    {
                        var batch = byProduct[productId]
                            .SingleOrDefault(x => x.ProductBatchId == allocation.ProductBatchId);
                        if (batch == null)
                            return "A reserved batch is expired, missing, or belongs to a different warehouse.";
                        await GetBucketAsync(bucketBalances, batch.ProductBatchId, "Reserved", productId);
                    }
                }
            }
            else
            {
                foreach (var batch in byProduct[productId])
                    await GetBucketAsync(bucketBalances, batch.ProductBatchId, Available, productId);
            }
        }

        foreach (var line in lines)
        {
            if (line.Quantity <= 0m)
                return "Sale quantity must be positive.";

            var pb = productBalances[(sale.WarehouseId, line.ProductId)];
            var unitCost = unitCosts[line.ProductId];
            var snapshot = isCustomerCheckout ? checkoutSnapshots[line.LineId] : null;
            var sourceBucket = snapshot == null ? Available : "Reserved";
            var candidates = new List<(ProductBatch Batch, StockBalance Balance, decimal AllocatableQuantity)>();

            if (snapshot != null)
            {
                foreach (var allocation in snapshot.Allocations)
                {
                    var batch = byProduct[line.ProductId]
                        .SingleOrDefault(x => x.ProductBatchId == allocation.ProductBatchId);
                    if (batch == null)
                        return "A reserved batch is expired, missing, or belongs to a different warehouse.";

                    var balance = bucketBalances[(batch.ProductBatchId, sourceBucket)];
                    if (balance.Quantity < allocation.Quantity)
                        return "Reserved stock is no longer available. The payment will be held for review.";
                    candidates.Add((batch, balance, allocation.Quantity));
                }
            }
            else
            {
                foreach (var batch in byProduct[line.ProductId])
                {
                    var balance = bucketBalances[(batch.ProductBatchId, sourceBucket)];
                    if (balance.Quantity > 0m)
                        candidates.Add((batch, balance, balance.Quantity));
                }
            }

            var fulfillableQuantity = candidates.Sum(x =>
                Math.Max(0m, Math.Min(x.Balance.Quantity, x.AllocatableQuantity)));
            if (fulfillableQuantity < line.Quantity || pb.Quantity < line.Quantity)
            {
                var bucketDescription = snapshot == null ? "Available" : "Reserved";
                return $"Insufficient {bucketDescription} stock in the selected warehouse for {line.ProductNameSnapshot}.";
            }

            var remaining = line.Quantity;
            var lineValue = 0m;
            for (var i = 0; i < candidates.Count && remaining > 0m; i++)
            {
                var candidate = candidates[i];
                var batch = candidate.Batch;
                var balance = candidate.Balance;
                var take = Math.Min(remaining, Math.Min(balance.Quantity, candidate.AllocatableQuantity));
                var value = i == candidates.Count - 1 || take == remaining
                    ? Money(line.Quantity * unitCost - lineValue)
                    : Money(take * unitCost);

                balance.Quantity = Qty(balance.Quantity - take);
                balance.MovementVersion++;
                balance.LastPostingId = posting.PostingId;
                lineValue = Money(lineValue + value);
                remaining = Qty(remaining - take);

                _db.SaleBatchAllocations.Add(new SaleBatchAllocation
                {
                    SaleLineId = line.LineId,
                    SaleId = sale.DocumentId,
                    ProductId = line.ProductId,
                    ProductBatchId = batch.ProductBatchId,
                    Quantity = take,
                    InventoryValue = value
                });
                _db.StockMovements.Add(new StockMovement
                {
                    PostingId = posting.PostingId,
                    SourceLineId = line.LineId,
                    ProductId = line.ProductId,
                    ProductBatchId = batch.ProductBatchId,
                    Bucket = sourceBucket,
                    MovementKind = snapshot == null ? "Sale" : "CustomerCheckoutSale",
                    QuantityDelta = -take,
                    ValueDelta = -value,
                    Reason = snapshot == null
                        ? $"Sale {sale.DocumentId}"
                        : $"Issue reserved customer checkout sale {sale.DocumentId}"
                });
            }

            if (remaining > 0m)
                return "Insufficient stock after batch allocation.";

            if (snapshot != null)
            {
                snapshot.Status = "Consumed";
                documentLines[line.LineId].SourceReference = snapshot.Serialize();
            }

            pb.Quantity = Qty(pb.Quantity - line.Quantity);
            pb.InventoryValue = Money(pb.InventoryValue - lineValue);
            if (pb.Quantity < 0m || pb.InventoryValue < 0m)
                return "Sale would make the warehouse balance negative.";
            if (pb.Quantity == 0m)
                pb.InventoryValue = 0m;
            pb.MovementVersion++;
            pb.LastPostingId = posting.PostingId;
            line.WacAtPosting = unitCost;
            line.CogsValue = lineValue;
        }

        // Record the invoice receivable first, then allocate any checkout tender
        // to it. Both entries, the payment document and the stock issue share the
        // enclosing serializable transaction: none can commit independently.
        var invoiceEntry = new AccountEntry
        {
            PostingId = posting.PostingId,
            CustomerId = sale.CustomerId,
            EntryKind = "CustomerInvoice",
            Side = "Debit",
            Amount = Money(sale.TotalAmount)
        };
        _db.AccountEntries.Add(invoiceEntry);
        await _db.SaveChangesAsync();

        if (checkoutAmount > 0m)
        {
            var paymentError = await RecordSaleCheckoutReceiptAsync(
                sale, document, posting, invoiceEntry, checkoutAmount);
            if (!string.IsNullOrWhiteSpace(paymentError))
                return paymentError;
        }

        if (isCustomerCheckout)
        {
            var fulfilmentTypes = checkoutSnapshots.Values
                .Select(x => x.FulfilmentType)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (fulfilmentTypes.Length != 1 ||
                (fulfilmentTypes[0] != "Delivery" && fulfilmentTypes[0] != "Pickup"))
                return "The customer checkout contains inconsistent fulfilment details.";

            if (string.Equals(fulfilmentTypes[0], "Pickup", StringComparison.OrdinalIgnoreCase))
            {
                var pickupSnapshot = checkoutSnapshots.Values.First();
                if (string.IsNullOrWhiteSpace(pickupSnapshot.PickupLocationName) ||
                    string.IsNullOrWhiteSpace(pickupSnapshot.PickupLocationAddress))
                    return "The selected pickup branch details are incomplete.";

                var pickupWarehouse = await _db.Warehouses.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.WarehouseId == sale.WarehouseId);
                if (pickupWarehouse == null ||
                    !pickupWarehouse.Code.StartsWith("PICKUP-", StringComparison.OrdinalIgnoreCase))
                    return "The selected pickup warehouse is no longer configured as a pickup branch.";

                var existingPickup = await _db.PickupFulfilments
                    .SingleOrDefaultAsync(x => x.SaleId == sale.DocumentId);
                if (existingPickup == null)
                {
                    _db.PickupFulfilments.Add(new PickupFulfilment
                    {
                        SaleId = sale.DocumentId,
                        WarehouseId = sale.WarehouseId,
                        PickupLocationNameSnapshot = pickupSnapshot.PickupLocationName.Trim(),
                        PickupLocationAddressSnapshot = pickupSnapshot.PickupLocationAddress.Trim(),
                        Status = PickupFulfilmentStatuses.AwaitingPreparation,
                        CreatedUtc = posting.PostedUtc
                    });
                }
                else if (existingPickup.WarehouseId != sale.WarehouseId)
                {
                    return "The existing pickup handover record belongs to a different branch.";
                }
            }
        }

        // The pickup task is committed with the verified sale and inventory issue.
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> RecordSaleCheckoutReceiptAsync(
        Sale sale,
        Document saleDocument,
        Posting salePosting,
        AccountEntry invoiceEntry,
        decimal amount)
    {
        var method = sale.CheckoutPaymentMethod!;
        if (string.Equals(method, "SSLCommerz", StringComparison.OrdinalIgnoreCase))
            return await RecordSslCommerzCheckoutReceiptAsync(sale, saleDocument, salePosting, invoiceEntry, amount);

        var now = salePosting.PostedUtc;
        var tendered = method == "Cash"
            ? Money(sale.CheckoutCashTenderedAmount!.Value)
            : (decimal?)null;
        var reference = string.IsNullOrWhiteSpace(sale.CheckoutPaymentReference)
            ? null
            : sale.CheckoutPaymentReference.Trim();

        var checkoutPayload = string.Join("|",
            "sale.checkout-payment",
            sale.DocumentId,
            salePosting.VersionNo,
            amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            method,
            reference ?? string.Empty,
            tendered?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        var checkoutPayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(checkoutPayload));
        var checkoutRequest = new IdempotencyRequest
        {
            ActorUserId = salePosting.ActorUserId,
            Operation = "sale.checkout-payment",
            RequestKey = new Guid(checkoutPayloadHash.AsSpan(0, 16)),
            PayloadHash = checkoutPayloadHash,
            RequestStatus = "InProgress",
            CreatedUtc = now
        };
        _db.IdempotencyRequests.Add(checkoutRequest);
        await _db.SaveChangesAsync();

        var paymentDocumentNo = $"POS-{sale.DocumentId}-{Guid.NewGuid():N}";
        var paymentDocument = new Document
        {
            DocumentKind = "Payment",
            DocumentNo = paymentDocumentNo[..Math.Min(40, paymentDocumentNo.Length)],
            Status = "Paid",
            CurrentVersionNo = 1,
            CurrencyCode = saleDocument.CurrencyCode,
            CreatedByUserId = salePosting.ActorUserId,
            CreatedUtc = now,
            CreationRequestId = checkoutRequest.RequestId
        };
        _db.Documents.Add(paymentDocument);
        await _db.SaveChangesAsync();

        var payment = new Payment
        {
            DocumentId = paymentDocument.DocumentId,
            PaymentKind = "CustomerReceipt",
            CustomerId = sale.CustomerId,
            AppliedToSaleId = sale.DocumentId,
            Amount = amount,
            Method = method,
            ExternalReference = reference,
            ExternalEffectiveDate = now.Date,
            CashTenderedAmount = tendered,
            CashChangeAmount = tendered.HasValue ? Money(tendered.Value - amount) : null
        };
        _db.Payments.Add(payment);

        var paymentSnapshotJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            paymentDocument.DocumentId,
            paymentDocument.DocumentKind,
            paymentDocument.DocumentNo,
            paymentDocument.CurrentVersionNo,
            SaleDocumentId = sale.DocumentId,
            payment.PaymentKind,
            payment.CustomerId,
            payment.AppliedToSaleId,
            payment.Amount,
            payment.Method,
            payment.ExternalReference,
            payment.ExternalEffectiveDate,
            payment.CashTenderedAmount,
            payment.CashChangeAmount
        });
        _db.DocumentVersions.Add(new DocumentVersion
        {
            DocumentId = paymentDocument.DocumentId,
            VersionNo = paymentDocument.CurrentVersionNo,
            PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(paymentSnapshotJson)),
            SnapshotJson = paymentSnapshotJson,
            CapturedByUserId = salePosting.ActorUserId,
            CapturedUtc = now
        });

        var paymentPosting = new Posting
        {
            DocumentId = paymentDocument.DocumentId,
            VersionNo = paymentDocument.CurrentVersionNo,
            RequestId = checkoutRequest.RequestId,
            ActorUserId = salePosting.ActorUserId,
            PostedUtc = now,
            BusinessDate = BangladeshTime.Today,
            CorrelationId = salePosting.CorrelationId
        };
        _db.Postings.Add(paymentPosting);
        await _db.SaveChangesAsync();

        var receiptEntry = new AccountEntry
        {
            PostingId = paymentPosting.PostingId,
            CustomerId = sale.CustomerId,
            EntryKind = "CustomerReceipt",
            Side = "Credit",
            Amount = amount
        };
        _db.AccountEntries.Add(receiptEntry);
        await _db.SaveChangesAsync();

        _db.AccountAllocations.Add(new AccountAllocation
        {
            CreditEntryId = receiptEntry.AccountEntryId,
            DebitEntryId = invoiceEntry.AccountEntryId,
            Amount = amount,
            AllocationKind = "CustomerReceipt",
            RequestId = checkoutRequest.RequestId,
            ActorUserId = salePosting.ActorUserId,
            AllocatedUtc = now,
            Reason = $"Walk-in/customer checkout receipt for sale {sale.DocumentId}"
        });

        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
        {
            PaymentId = paymentDocument.DocumentId,
            EventNo = 1,
            SettlementStatus = "Paid",
            ExternalReference = reference ?? paymentDocument.DocumentNo,
            EvidenceReference = method == "Cash"
                ? "Cash received at sale checkout"
                : $"{method} reference recorded at sale checkout",
            RecordedByUserId = salePosting.ActorUserId,
            RecordedUtc = now
        });

        checkoutRequest.RequestStatus = "Completed";
        checkoutRequest.CompletedUtc = now;
        checkoutRequest.ResultJson = JsonSerializer.Serialize(new
        {
            PaymentDocumentId = paymentDocument.DocumentId,
            SaleDocumentId = sale.DocumentId,
            Amount = amount
        });

        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> RecordSslCommerzCheckoutReceiptAsync(
        Sale sale,
        Document saleDocument,
        Posting salePosting,
        AccountEntry invoiceEntry,
        decimal amount)
    {
        var reference = sale.CheckoutPaymentReference?.Trim();
        if (string.IsNullOrWhiteSpace(reference))
            return "SSLCommerz checkout transaction reference is missing.";

        const string gatewayMethod = "SSLCommerz";
        var payment = await _db.Payments
            .FromSqlInterpolated(
                $"SELECT * FROM [ss].[Payment] WITH (UPDLOCK, HOLDLOCK) WHERE [ExternalReference] = {reference} AND [AppliedToSaleId] = {sale.DocumentId} AND [Method] = {gatewayMethod}")
            .SingleOrDefaultAsync();
        if (payment == null ||
            payment.PaymentKind != "CustomerReceipt" ||
            payment.CustomerId != sale.CustomerId ||
            Math.Abs(payment.Amount - amount) > 0.01m)
            return "The validated SSLCommerz checkout payment record does not match the sale.";

        var paymentDocument = await _db.Documents
            .FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {payment.DocumentId}")
            .SingleOrDefaultAsync();
        if (paymentDocument == null ||
            paymentDocument.DocumentKind != "Payment" ||
            (paymentDocument.Status != "Pending" && paymentDocument.Status != "Initiated") ||
            !string.Equals(paymentDocument.CurrencyCode, saleDocument.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(paymentDocument.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase))
            return "The SSLCommerz payment attempt is no longer pending or has an invalid currency.";

        var now = salePosting.PostedUtc;
        var checkoutPayload = string.Join("|",
            "sale.checkout-payment",
            sale.DocumentId,
            salePosting.VersionNo,
            amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            "SSLCommerz",
            reference);
        var checkoutPayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(checkoutPayload));
        var checkoutRequest = new IdempotencyRequest
        {
            ActorUserId = salePosting.ActorUserId,
            Operation = "sale.checkout-payment",
            RequestKey = new Guid(checkoutPayloadHash.AsSpan(0, 16)),
            PayloadHash = checkoutPayloadHash,
            RequestStatus = "InProgress",
            CreatedUtc = now
        };
        _db.IdempotencyRequests.Add(checkoutRequest);
        await _db.SaveChangesAsync();

        paymentDocument.Status = "Paid";
        payment.ExternalEffectiveDate = now.Date;
        var paymentSnapshotJson = JsonSerializer.Serialize(new
        {
            paymentDocument.DocumentId,
            paymentDocument.DocumentKind,
            paymentDocument.DocumentNo,
            paymentDocument.CurrentVersionNo,
            paymentDocument.Status,
            SaleDocumentId = sale.DocumentId,
            payment.PaymentKind,
            payment.CustomerId,
            payment.AppliedToSaleId,
            payment.Amount,
            payment.Method,
            payment.ExternalReference,
            payment.ExternalEffectiveDate
        });
        if (!await _db.DocumentVersions.AnyAsync(x =>
                x.DocumentId == paymentDocument.DocumentId &&
                x.VersionNo == paymentDocument.CurrentVersionNo))
        {
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = paymentDocument.DocumentId,
                VersionNo = paymentDocument.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(paymentSnapshotJson)),
                SnapshotJson = paymentSnapshotJson,
                CapturedByUserId = salePosting.ActorUserId,
                CapturedUtc = now
            });
        }

        var paymentPosting = new Posting
        {
            DocumentId = paymentDocument.DocumentId,
            VersionNo = paymentDocument.CurrentVersionNo,
            RequestId = checkoutRequest.RequestId,
            ActorUserId = salePosting.ActorUserId,
            PostedUtc = now,
            BusinessDate = BangladeshTime.Today,
            CorrelationId = salePosting.CorrelationId
        };
        _db.Postings.Add(paymentPosting);
        await _db.SaveChangesAsync();

        var receiptEntry = new AccountEntry
        {
            PostingId = paymentPosting.PostingId,
            CustomerId = sale.CustomerId,
            EntryKind = "CustomerReceipt",
            Side = "Credit",
            Amount = amount
        };
        _db.AccountEntries.Add(receiptEntry);
        await _db.SaveChangesAsync();

        _db.AccountAllocations.Add(new AccountAllocation
        {
            CreditEntryId = receiptEntry.AccountEntryId,
            DebitEntryId = invoiceEntry.AccountEntryId,
            Amount = amount,
            AllocationKind = "CustomerReceipt",
            RequestId = checkoutRequest.RequestId,
            ActorUserId = salePosting.ActorUserId,
            AllocatedUtc = now,
            Reason = $"SSLCommerz customer checkout {reference}"
        });

        var lastEvent = (await _db.PaymentSettlementEvents
            .Where(x => x.PaymentId == payment.DocumentId)
            .Select(x => (int?)x.EventNo)
            .MaxAsync()) ?? 0;
        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
        {
            PaymentId = payment.DocumentId,
            EventNo = lastEvent + 1,
            SettlementStatus = "Paid",
            ExternalReference = reference,
            EvidenceReference = "SSLCommerz validation accepted and sale posting committed.",
            RecordedByUserId = salePosting.ActorUserId,
            RecordedUtc = now
        });

        checkoutRequest.RequestStatus = "Completed";
        checkoutRequest.CompletedUtc = now;
        checkoutRequest.ResultJson = JsonSerializer.Serialize(new
        {
            PaymentDocumentId = payment.DocumentId,
            SaleDocumentId = sale.DocumentId,
            Amount = amount,
            TransactionId = reference
        });

        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> ApplyReturnAsync(Document document, Posting posting)
    {
        var ret = await _db.SalesReturns.SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (ret == null) return "Sales return header not found.";
        var sale = await _db.Sales
            .FromSqlInterpolated($"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {ret.OriginalSaleId}")
            .SingleOrDefaultAsync();
        if (sale == null) return "Original sale not found.";
        var saleDoc = await _db.Documents.Where(x => x.DocumentId == sale.DocumentId).SingleOrDefaultAsync();
        if (saleDoc == null || !saleDoc.Status.Equals("Posted", StringComparison.OrdinalIgnoreCase))
            return "Only fulfilled sales can be returned.";

        var lines = await _db.SalesReturnLines.Where(x => x.DocumentId == document.DocumentId)
            .OrderBy(x => x.LineId).ToListAsync();
        if (lines.Count == 0) return "Add at least one return line.";
        var allocationIds = lines.Select(x => x.OriginalAllocationId).Distinct().ToArray();
        var requestedByAllocation = lines.GroupBy(x => x.OriginalAllocationId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var allocations = await _db.SaleBatchAllocations
            .Where(x => allocationIds.Contains(x.AllocationId) && x.SaleId == sale.DocumentId)
            .ToDictionaryAsync(x => x.AllocationId);
        if (allocations.Count != allocationIds.Length) return "Return lines must refer to allocations from the original sale.";
        var alreadyReturned = await (
            from rl in _db.SalesReturnLines
            join rh in _db.SalesReturns on rl.DocumentId equals rh.DocumentId
            join rd in _db.Documents on rh.DocumentId equals rd.DocumentId
            where rh.OriginalSaleId == sale.DocumentId && rd.Status == "Posted" &&
                  allocationIds.Contains(rl.OriginalAllocationId) && rl.DocumentId != document.DocumentId
            group rl by rl.OriginalAllocationId into g
            select new { Id = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.Id, x => x.Quantity);

        var buckets = new Dictionary<(long, string), StockBalance>();
        var products = new Dictionary<(long, long), ProductStockBalance>();
        var batchIds = allocations.Values.Select(x => x.ProductBatchId).Distinct().ToArray();
        var batches = await _db.ProductBatches.Where(x => batchIds.Contains(x.ProductBatchId)).ToDictionaryAsync(x => x.ProductBatchId);
        foreach (var line in lines)
        {
            if (line.Quantity <= 0 || !allocations.TryGetValue(line.OriginalAllocationId, out var allocation) ||
                allocation.ProductId != line.ProductId || !batches.TryGetValue(allocation.ProductBatchId, out var batch) ||
                batch.WarehouseId != sale.WarehouseId)
                return "Return must reference the original sale's batch and warehouse.";
            if (alreadyReturned.GetValueOrDefault(allocation.AllocationId) +
                requestedByAllocation.GetValueOrDefault(allocation.AllocationId) > allocation.Quantity)
                return "Return quantity exceeds the remaining quantity originally fulfilled from this batch.";
            var bucket = line.Disposition.Equals("Restock", StringComparison.OrdinalIgnoreCase) ? Available :
                line.Disposition.Equals("Damaged", StringComparison.OrdinalIgnoreCase) ? Damaged : null;
            if (bucket == null || line.RestockValue < 0) return "Choose Restock or Damaged and a valid inventory value.";
            var bb = await GetBucketAsync(buckets, batch.ProductBatchId, bucket, line.ProductId);
            var pb = await GetProductAsync(products, sale.WarehouseId, line.ProductId);
            var value = Money(line.RestockValue);
            bb.Quantity = Qty(bb.Quantity + line.Quantity);
            bb.MovementVersion++;
            bb.LastPostingId = posting.PostingId;
            pb.Quantity = Qty(pb.Quantity + line.Quantity);
            pb.InventoryValue = Money(pb.InventoryValue + value);
            pb.MovementVersion++;
            pb.LastPostingId = posting.PostingId;
            _db.StockMovements.Add(new StockMovement
            {
                PostingId = posting.PostingId,
                SourceLineId = line.LineId,
                ProductId = line.ProductId,
                ProductBatchId = batch.ProductBatchId,
                Bucket = bucket,
                MovementKind = "SalesReturn",
                QuantityDelta = line.Quantity,
                ValueDelta = value,
                Reason = $"Return from sale {sale.DocumentId}"
            });
        }
        var returnCredit = lines.Sum(x => x.CreditAmount);
        if (lines.Any(x => x.CreditAmount < 0) || returnCredit < 0)
            return "Return credit amounts cannot be negative.";

        if (returnCredit > 0)
        {
            var invoicePosting = await _db.Postings.SingleOrDefaultAsync(x => x.DocumentId == sale.DocumentId);
            if (invoicePosting == null)
                return "The original invoice has no financial posting.";

            var invoiceEntry = await _db.AccountEntries.SingleOrDefaultAsync(x =>
                x.PostingId == invoicePosting.PostingId &&
                x.CustomerId == sale.CustomerId &&
                x.EntryKind == "CustomerInvoice" && x.Side == "Debit");
            if (invoiceEntry == null)
            {
                invoiceEntry = new AccountEntry
                {
                    PostingId = invoicePosting.PostingId,
                    CustomerId = sale.CustomerId,
                    EntryKind = "CustomerInvoice",
                    Side = "Debit",
                    Amount = Money(sale.TotalAmount)
                };
                _db.AccountEntries.Add(invoiceEntry);
                await _db.SaveChangesAsync();
            }

            var alreadyAllocated = await _db.AccountAllocations
                .Where(x => x.DebitEntryId == invoiceEntry.AccountEntryId &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .SumAsync(x => (decimal?)x.Amount) ?? 0m;
            var remainingDue = Math.Max(0m, Money(invoiceEntry.Amount - alreadyAllocated));
            var appliedCredit = Math.Min(remainingDue, Money(returnCredit));
            var refundAmount = Money(returnCredit - appliedCredit);

            if (appliedCredit > 0)
            {
                var creditEntry = new AccountEntry
                {
                    PostingId = posting.PostingId,
                    CustomerId = sale.CustomerId,
                    EntryKind = "CustomerReturnCredit",
                    Side = "Credit",
                    Amount = appliedCredit
                };
                _db.AccountEntries.Add(creditEntry);
                await _db.SaveChangesAsync();

                _db.AccountAllocations.Add(new AccountAllocation
                {
                    CreditEntryId = creditEntry.AccountEntryId,
                    DebitEntryId = invoiceEntry.AccountEntryId,
                    Amount = appliedCredit,
                    AllocationKind = "SalesReturnCredit",
                    RequestId = posting.RequestId,
                    ActorUserId = posting.ActorUserId,
                    AllocatedUtc = posting.PostedUtc,
                    Reason = $"Return credit from document {document.DocumentId}"
                });
            }

            if (refundAmount > 0)
            {
                _db.RefundObligations.Add(new RefundObligation
                {
                    SourceDocumentId = document.DocumentId,
                    CustomerId = sale.CustomerId,
                    Amount = refundAmount,
                    CurrencyCode = document.CurrencyCode,
                    Reason = $"Return credit exceeds remaining invoice due for sale {sale.DocumentId}.",
                    Status = "Open",
                    CreatedByUserId = posting.ActorUserId,
                    CreatedUtc = posting.PostedUtc
                });
            }
        }

        ret.PostingId = posting.PostingId;
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> ApplyTransferAsync(Document document, Posting posting)
    {
        var change = await _db.StockChanges.SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (change?.WarehouseId is not long sourceId || change.DestinationWarehouseId is not long targetId || sourceId == targetId)
            return "Transfer requires two different source and destination warehouses.";
        if (!await _db.Warehouses.AnyAsync(x => x.WarehouseId == targetId && x.IsActive))
            return "Destination warehouse is not active.";
        var lines = await _db.StockChangeLines.Where(x => x.DocumentId == document.DocumentId)
            .OrderBy(x => x.LineId).ToListAsync();
        if (lines.Count == 0) return "Add at least one transfer line.";
        var sourceIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var sources = await _db.ProductBatches.Where(x => sourceIds.Contains(x.ProductBatchId)).ToDictionaryAsync(x => x.ProductBatchId);
        if (sources.Count != sourceIds.Length) return "A transfer source batch does not exist.";
        var destination = new Dictionary<long, ProductBatch>();
        foreach (var source in sources.Values)
        {
            if (source.WarehouseId != sourceId) return "Every source batch must belong to the transfer's source warehouse.";
            var targetBatch = await _db.ProductBatches
                .Where(x => x.WarehouseId == targetId && x.ProductId == source.ProductId &&
                            x.IsUnbatched == source.IsUnbatched && x.NormalizedBatchNumber == source.NormalizedBatchNumber &&
                            x.ExpiryDate == source.ExpiryDate)
                .OrderBy(x => x.ProductBatchId).FirstOrDefaultAsync();
            if (targetBatch == null)
            {
                targetBatch = new ProductBatch
                {
                    ProductId = source.ProductId,
                    WarehouseId = targetId,
                    IsUnbatched = source.IsUnbatched,
                    BatchNumber = source.BatchNumber,
                    NormalizedBatchNumber = source.NormalizedBatchNumber,
                    ExpiryDate = source.ExpiryDate,
                    FirstReceivedUtc = source.FirstReceivedUtc
                };
                _db.ProductBatches.Add(targetBatch);
            }
            destination[source.ProductBatchId] = targetBatch;
        }
        await _db.SaveChangesAsync();

        var buckets = new Dictionary<(long, string), StockBalance>();
        var products = new Dictionary<(long, long), ProductStockBalance>();
        foreach (var line in lines)
        {
            if (line.QuantityDelta <= 0 || string.IsNullOrWhiteSpace(line.Bucket))
                return "Transfer quantities must be positive and source buckets are required.";
            var src = sources[line.ProductBatchId];
            if (src.ProductId != line.ProductId || src.WarehouseId != sourceId)
                return "Transfer line does not match its selected source batch.";
            var dst = destination[src.ProductBatchId];
            var targetBucket = string.IsNullOrWhiteSpace(line.ToBucket) ? line.Bucket : line.ToBucket!;
            line.DestinationProductBatchId = dst.ProductBatchId;
            var sourceBucket = await GetBucketAsync(buckets, src.ProductBatchId, line.Bucket, line.ProductId);
            if (sourceBucket.Quantity < line.QuantityDelta) return "The source batch does not have enough quantity in this bucket.";
            var sourceProduct = await GetProductAsync(products, sourceId, line.ProductId);
            if (sourceProduct.Quantity < line.QuantityDelta || sourceProduct.Quantity <= 0)
                return "The source warehouse aggregate balance is insufficient.";
            var unitCost = sourceProduct.InventoryValue / sourceProduct.Quantity;
            var value = Money(line.QuantityDelta * unitCost);
            if (sourceProduct.InventoryValue < value) return "The transfer value exceeds source inventory value.";
            var targetBucketBalance = await GetBucketAsync(buckets, dst.ProductBatchId, targetBucket, line.ProductId);
            var targetProduct = await GetProductAsync(products, targetId, line.ProductId);

            sourceBucket.Quantity = Qty(sourceBucket.Quantity - line.QuantityDelta);
            sourceBucket.MovementVersion++;
            sourceBucket.LastPostingId = posting.PostingId;
            targetBucketBalance.Quantity = Qty(targetBucketBalance.Quantity + line.QuantityDelta);
            targetBucketBalance.MovementVersion++;
            targetBucketBalance.LastPostingId = posting.PostingId;
            sourceProduct.Quantity = Qty(sourceProduct.Quantity - line.QuantityDelta);
            sourceProduct.InventoryValue = Money(sourceProduct.InventoryValue - value);
            if (sourceProduct.Quantity == 0) sourceProduct.InventoryValue = 0;
            sourceProduct.MovementVersion++;
            sourceProduct.LastPostingId = posting.PostingId;
            targetProduct.Quantity = Qty(targetProduct.Quantity + line.QuantityDelta);
            targetProduct.InventoryValue = Money(targetProduct.InventoryValue + value);
            targetProduct.MovementVersion++;
            targetProduct.LastPostingId = posting.PostingId;

            _db.StockMovements.Add(new StockMovement
            {
                PostingId = posting.PostingId,
                SourceLineId = line.LineId,
                ProductId = line.ProductId,
                ProductBatchId = src.ProductBatchId,
                Bucket = line.Bucket,
                MovementKind = "TransferOut",
                QuantityDelta = -line.QuantityDelta,
                ValueDelta = -value,
                Reason = $"Transfer to warehouse {targetId}"
            });
            _db.StockMovements.Add(new StockMovement
            {
                PostingId = posting.PostingId,
                SourceLineId = line.LineId,
                ProductId = line.ProductId,
                ProductBatchId = dst.ProductBatchId,
                Bucket = targetBucket,
                MovementKind = "TransferIn",
                QuantityDelta = line.QuantityDelta,
                ValueDelta = value,
                Reason = $"Transfer from warehouse {sourceId}"
            });
        }
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<string?> ApplyAdjustmentAsync(Document document, Posting posting)
    {
        var change = await _db.StockChanges.SingleOrDefaultAsync(x => x.DocumentId == document.DocumentId);
        if (change == null || change.ChangeKind.Equals("Transfer", StringComparison.OrdinalIgnoreCase))
            return "Adjustment header missing or invalid.";

        var lines = await _db.StockChangeLines
            .Where(x => x.DocumentId == document.DocumentId)
            .OrderBy(x => x.LineId)
            .ToListAsync();
        if (lines.Count == 0)
            return "Add at least one adjustment line.";

        var batchIds = lines.Select(x => x.ProductBatchId).Distinct().ToArray();
        var batches = await _db.ProductBatches
            .Where(x => batchIds.Contains(x.ProductBatchId))
            .ToDictionaryAsync(x => x.ProductBatchId);
        if (batches.Count != batchIds.Length)
            return "An adjustment batch does not exist.";

        var warehouseIds = batches.Values.Select(x => x.WarehouseId).Distinct().ToArray();
        if (warehouseIds.Length != 1 ||
            (change.WarehouseId.HasValue && change.WarehouseId.Value != warehouseIds[0]))
            return "All adjustment lines must belong to the selected warehouse.";

        var warehouseId = warehouseIds[0];
        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var productRecords = await _db.Products
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);
        if (productRecords.Count != productIds.Length)
            return "An adjustment product no longer exists.";

        var supportedBuckets = new[] { Available, Damaged };
        if (lines.Any(x => string.IsNullOrWhiteSpace(x.Bucket) ||
                           !supportedBuckets.Contains(x.Bucket.Trim(), StringComparer.OrdinalIgnoreCase)))
            return "Stock adjustments can only affect the Available or Damaged bucket.";

        if (lines.GroupBy(x => (x.ProductBatchId, Bucket: x.Bucket.Trim().ToUpperInvariant()))
            .Any(group => group.Count() > 1))
            return "A batch and bucket can appear only once in an adjustment.";

        var buckets = new Dictionary<(long, string), StockBalance>();
        var products = new Dictionary<(long, long), ProductStockBalance>();
        var baselineBucketVersions = new Dictionary<(long, string), long>();
        var baselineProductVersions = new Dictionary<(long, long), long>();
        var isOpeningStock = change.ChangeKind.Equals("OpeningStock", StringComparison.OrdinalIgnoreCase);

        if (isOpeningStock)
        {
            if (lines.Any(x => !x.Bucket.Equals(Available, StringComparison.OrdinalIgnoreCase) ||
                               x.QuantityDelta <= 0m || x.ExpectedQuantity != 0m ||
                               x.CapturedProductMovementVersion != 0 || x.CapturedBucketMovementVersion != 0))
                return "Opening stock must add positive Available quantities to a zero-stock baseline.";

            foreach (var productId in productIds)
            {
                var productBalance = await GetProductAsync(products, warehouseId, productId);
                var hasNonZeroBucketOrVersion = await (
                    from balance in _db.StockBalances.AsNoTracking()
                    join batch in _db.ProductBatches.AsNoTracking()
                        on balance.ProductBatchId equals batch.ProductBatchId
                    where batch.WarehouseId == warehouseId && batch.ProductId == productId &&
                          (balance.Quantity != 0m || balance.MovementVersion != 0)
                    select balance.ProductBatchId
                ).AnyAsync();
                var hasMovementHistory = await (
                    from movement in _db.StockMovements.AsNoTracking()
                    join batch in _db.ProductBatches.AsNoTracking()
                        on movement.ProductBatchId equals batch.ProductBatchId
                    where batch.WarehouseId == warehouseId && movement.ProductId == productId
                    select movement.StockMovementId
                ).AnyAsync();

                if (productBalance.Quantity != 0m || productBalance.InventoryValue != 0m ||
                    productBalance.MovementVersion != 0 || hasNonZeroBucketOrVersion || hasMovementHistory)
                    return $"Opening stock for {productRecords[productId].Name} is blocked because this warehouse/product already has stock or movement history.";
            }
        }

        // Apply batch/bucket balances individually, while leaving the aggregate
        // product balance untouched until every line has been validated. This is
        // important when a document moves the same product between batches or
        // buckets: interim lines must not distort the weighted-average cost.
        foreach (var line in lines)
        {
            if (line.QuantityDelta == 0m ||
                !batches.TryGetValue(line.ProductBatchId, out var batch) ||
                batch.ProductId != line.ProductId ||
                batch.WarehouseId != warehouseId)
                return "Every adjustment line must have a valid product and batch in the selected warehouse, with a non-zero quantity.";

            var bucket = line.Bucket.Trim();
            line.Bucket = supportedBuckets.Single(x => x.Equals(bucket, StringComparison.OrdinalIgnoreCase));

            var bucketBalance = await GetBucketAsync(buckets, batch.ProductBatchId, line.Bucket, line.ProductId);
            var productBalance = await GetProductAsync(products, warehouseId, line.ProductId);

            if (!line.ExpectedQuantity.HasValue || !line.CountedQuantity.HasValue ||
                !line.CapturedBucketMovementVersion.HasValue || !line.CapturedProductMovementVersion.HasValue)
                return "The adjustment is missing its original stock-count snapshot. Recreate and resubmit the adjustment.";

            var bucketKey = (batch.ProductBatchId, line.Bucket);
            var productKey = (warehouseId, line.ProductId);
            if (!baselineBucketVersions.ContainsKey(bucketKey))
                baselineBucketVersions[bucketKey] = bucketBalance.MovementVersion;
            if (!baselineProductVersions.ContainsKey(productKey))
                baselineProductVersions[productKey] = productBalance.MovementVersion;

            if (line.CapturedBucketMovementVersion.Value != baselineBucketVersions[bucketKey] ||
                line.CapturedProductMovementVersion.Value != baselineProductVersions[productKey] ||
                line.ExpectedQuantity.Value != bucketBalance.Quantity ||
                line.CountedQuantity.Value != line.ExpectedQuantity.Value + line.QuantityDelta)
                return "Stock changed after this adjustment was prepared. Recount or recreate it before approval.";

            var newBucketQuantity = Qty(bucketBalance.Quantity + line.QuantityDelta);
            if (newBucketQuantity < 0m)
                return $"Adjustment would make batch {batch.BatchNumber ?? batch.ProductBatchId.ToString()} negative in the {line.Bucket} bucket.";

            bucketBalance.Quantity = newBucketQuantity;
            bucketBalance.MovementVersion++;
            bucketBalance.LastPostingId = posting.PostingId;
        }

        // Valuation is calculated exactly once per product for the complete
        // document. A transfer between Available and Damaged (or between two
        // batches) has a zero net quantity change and therefore preserves the
        // product's carrying value, even if one line temporarily empties a batch.
        foreach (var group in lines.GroupBy(x => x.ProductId))
        {
            var productId = group.Key;
            var productBalance = await GetProductAsync(products, warehouseId, productId);
            var valuationLines = group.Select(line => new StockAdjustmentValuationLine(
                line.QuantityDelta,
                line.ApprovedUnitCost,
                line.ExplicitValueDelta)).ToList();

            if (!StockAdjustmentValuationCalculator.TryCalculate(
                    productBalance.Quantity,
                    productBalance.InventoryValue,
                    productRecords[productId].DefaultPurchaseUnitCost,
                    valuationLines,
                    out var valuation,
                    out var valuationError) ||
                valuation == null)
                return $"{productRecords[productId].Name}: {valuationError ?? "The adjustment valuation is invalid."}";

            productBalance.Quantity = valuation.EndingQuantity;
            productBalance.InventoryValue = valuation.EndingInventoryValue;
            productBalance.MovementVersion++;
            productBalance.LastPostingId = posting.PostingId;

            var groupLines = group.ToList();
            for (var index = 0; index < groupLines.Count; index++)
            {
                var line = groupLines[index];
                line.ApprovedUnitCost = valuation.UnitCosts[index];
                line.ExplicitValueDelta = valuation.LineValueDeltas[index];

                _db.StockMovements.Add(new StockMovement
                {
                    PostingId = posting.PostingId,
                    SourceLineId = line.LineId,
                    ProductId = line.ProductId,
                    ProductBatchId = line.ProductBatchId,
                    Bucket = line.Bucket,
                    MovementKind = "StockAdjustment",
                    QuantityDelta = line.QuantityDelta,
                    ValueDelta = line.ExplicitValueDelta.Value,
                    Reason = change.Reason
                });
            }
        }

        var existingVersion = await _db.DocumentVersions.AnyAsync(x =>
            x.DocumentId == document.DocumentId && x.VersionNo == document.CurrentVersionNo);
        if (!existingVersion)
        {
            var payload = JsonSerializer.Serialize(new
            {
                document.DocumentId,
                document.CurrentVersionNo,
                change.ChangeKind,
                change.Reason,
                lines
            });
            _db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = document.DocumentId,
                VersionNo = document.CurrentVersionNo,
                PayloadHash = SHA256.HashData(Encoding.UTF8.GetBytes(payload)),
                SnapshotJson = payload,
                CapturedByUserId = posting.ActorUserId,
                CapturedUtc = posting.PostedUtc
            });
            await _db.SaveChangesAsync();
        }

        _db.Approvals.Add(new Approval
        {
            DocumentId = document.DocumentId,
            VersionNo = document.CurrentVersionNo,
            Purpose = "StockAdjustment",
            Decision = "Approved",
            Reason = change.Reason,
            ReviewedByUserId = posting.ActorUserId,
            ReviewedUtc = posting.PostedUtc
        });
        await _db.SaveChangesAsync();
        return null;
    }

    private async Task<StockBalance> GetBucketAsync(
        IDictionary<(long, string), StockBalance> cache, long batchId, string bucket, long productId)
    {
        bucket = bucket.Trim();
        var key = (batchId, bucket);
        if (cache.TryGetValue(key, out var current)) return current;
        current = await _db.StockBalances
            .FromSqlInterpolated($"SELECT * FROM [ss].[StockBalance] WITH (UPDLOCK, HOLDLOCK) WHERE [ProductBatchId] = {batchId} AND [Bucket] = {bucket}")
            .SingleOrDefaultAsync();
        if (current == null)
        {
            current = new StockBalance { ProductBatchId = batchId, ProductId = productId, Bucket = bucket, Quantity = 0, MovementVersion = 0 };
            _db.StockBalances.Add(current);
        }
        cache[key] = current;
        return current;
    }

    private async Task<ProductStockBalance> GetProductAsync(
        IDictionary<(long, long), ProductStockBalance> cache, long warehouseId, long productId)
    {
        var key = (warehouseId, productId);
        if (cache.TryGetValue(key, out var current)) return current;
        current = await _db.ProductStockBalances
            .FromSqlInterpolated($"SELECT * FROM [ss].[ProductStockBalance] WITH (UPDLOCK, HOLDLOCK) WHERE [WarehouseId] = {warehouseId} AND [ProductId] = {productId}")
            .SingleOrDefaultAsync();
        if (current == null)
        {
            current = new ProductStockBalance { WarehouseId = warehouseId, ProductId = productId, Quantity = 0, InventoryValue = 0, MovementVersion = 0 };
            _db.ProductStockBalances.Add(current);
        }
        cache[key] = current;
        return current;
    }

    private static Guid RequestKey(Guid actor, string operation, long document, int version)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{actor}|{operation}|{document}|{version}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static decimal Qty(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private async Task<InventoryPostingResult> FailAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, string message)
    {
        await tx.RollbackAsync();
        _db.ChangeTracker.Clear();
        return InventoryPostingResult.Failure(message);
    }
}
