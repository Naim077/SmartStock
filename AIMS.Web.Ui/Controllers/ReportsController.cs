using System.Security.Claims;
using System.Text;
using System.Globalization;
using AIMS.DataAccess;
using AIMS.Web.Ui.Models;
using Microsoft.EntityFrameworkCore;
using AIMS.Facade.Interface;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class ReportsController : Controller
{
    private readonly IProductFacade _productFacade;
    private readonly IProductStockBalanceFacade _stockFacade;
    private readonly ISaleFacade _saleFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly IPurchaseOrderFacade _purchaseFacade;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly ApplicationDbContext _db;

    public ReportsController(
        IProductFacade productFacade,
        IProductStockBalanceFacade stockFacade,
        ISaleFacade saleFacade,
        IDocumentFacade documentFacade,
        IPurchaseOrderFacade purchaseFacade,
        IWarehouseFacade warehouseFacade,
        ApplicationDbContext db)
    {
        _productFacade = productFacade;
        _stockFacade = stockFacade;
        _saleFacade = saleFacade;
        _documentFacade = documentFacade;
        _purchaseFacade = purchaseFacade;
        _warehouseFacade = warehouseFacade;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        var accessibleWarehouseIds = warehouses.Select(x => x.WarehouseId).ToHashSet();

        if (!User.IsInRole("Owner"))
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return Forbid();

            var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
            accessibleWarehouseIds.IntersectWith(assignedIds);
        }

        var products = await _productFacade.GetProductsAsync();
        var balances = (await _stockFacade.GetProductStockBalancesAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var sales = (await _saleFacade.GetSalesAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var purchases = (await _purchaseFacade.GetPurchaseOrdersAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var documents = await _documentFacade.GetDocumentsAsync();

        var saleDocuments = documents
            .Where(d =>
                d.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
                d.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(d => d.DocumentId);

        var postedSales = sales
            .Where(s =>
                saleDocuments.TryGetValue(s.DocumentId, out var doc) &&
                !new[] { "Draft", "Cancelled", "Void" }.Contains(doc.Status, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var quantityByProduct = balances
            .GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        ViewBag.ProductCount = products.Count(p => p.IsActive);
        ViewBag.StockUnits = balances.Sum(x => x.Quantity);
        ViewBag.InventoryValue = balances.Sum(x => x.InventoryValue);
        ViewBag.SalesCount = postedSales.Count;
        ViewBag.SalesRevenue = postedSales.Sum(s => s.TotalAmount);
        ViewBag.PurchaseOrders = purchases.Count;
        ViewBag.GeneratedUtc = DateTime.UtcNow;
        ViewBag.LowStockCount = products.Count(p =>
        {
            var quantity = quantityByProduct.TryGetValue(p.ProductId, out var total) ? total : 0m;
            return p.IsActive && quantity <= p.ManualReorderPoint;
        });

        return View();
    }
    [HttpGet]
    public async Task<IActionResult> CustomerDues(DateTime? asOfDate)
    {
        return View(await BuildCustomerDuesAsync((asOfDate ?? DateTime.UtcNow.Date).Date));
    }

    [HttpGet]
    public async Task<IActionResult> SupplierPayables(DateTime? asOfDate)
    {
        return View(await BuildSupplierPayablesAsync((asOfDate ?? DateTime.UtcNow.Date).Date));
    }

    [HttpGet]
    public async Task<IActionResult> StockLedger(DateTime? fromDate, DateTime? toDate, long? productId, long? warehouseId)
    {
        var startDate = (fromDate ?? DateTime.UtcNow.Date.AddDays(-30)).Date;
        var endDate = (toDate ?? DateTime.UtcNow.Date).Date;
        if (startDate > endDate)
            return BadRequest("From date must be on or before to date.");

        var accessible = await GetAccessibleWarehouseIdsAsync();
        if (warehouseId.HasValue && !accessible.Contains(warehouseId.Value))
            return Forbid();

        var query =
            from movement in _db.StockMovements.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on movement.PostingId equals posting.PostingId
            join batch in _db.ProductBatches.AsNoTracking() on movement.ProductBatchId equals batch.ProductBatchId
            join product in _db.Products.AsNoTracking() on movement.ProductId equals product.ProductId
            join warehouse in _db.Warehouses.AsNoTracking() on batch.WarehouseId equals warehouse.WarehouseId
            where posting.BusinessDate >= startDate && posting.BusinessDate < endDate.AddDays(1) &&
                  accessible.Contains(batch.WarehouseId)
            select new StockLedgerReportRowViewModel
            {
                StockMovementId = movement.StockMovementId,
                PostingId = movement.PostingId,
                BusinessDate = posting.BusinessDate,
                ProductId = movement.ProductId,
                ProductSku = product.Sku,
                ProductName = product.Name,
                WarehouseId = batch.WarehouseId,
                WarehouseName = warehouse.Name,
                ProductBatchId = batch.ProductBatchId,
                BatchNumber = batch.BatchNumber ?? (batch.IsUnbatched ? "Unbatched" : "—"),
                Bucket = movement.Bucket,
                MovementKind = movement.MovementKind,
                QuantityDelta = movement.QuantityDelta,
                ValueDelta = movement.ValueDelta
            };

        if (productId.HasValue)
            query = query.Where(x => x.ProductId == productId.Value);
        if (warehouseId.HasValue)
            query = query.Where(x => x.WarehouseId == warehouseId.Value);

        var model = new StockLedgerReportViewModel
        {
            FromDate = startDate,
            ToDate = endDate,
            ProductId = productId,
            WarehouseId = warehouseId,
            Rows = await query.OrderByDescending(x => x.BusinessDate)
                .ThenByDescending(x => x.StockMovementId).Take(5000).ToListAsync()
        };

        ViewBag.Products = await _productFacade.GetProductsAsync();
        ViewBag.Warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(x => accessible.Contains(x.WarehouseId)).OrderBy(x => x.Name).ToList();
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCustomerDuesCsv(DateTime? asOfDate)
    {
        var model = await BuildCustomerDuesAsync((asOfDate ?? DateTime.UtcNow.Date).Date);
        var csv = new StringBuilder("CustomerId,Customer,Invoice,InvoiceDate,Currency,InvoiceAmount,AppliedAmount,DueAmount\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.CustomerId.ToString()), Csv(x.CustomerName), Csv(x.InvoiceNumber),
                Csv(x.BusinessDate.ToString("yyyy-MM-dd")), Csv(x.CurrencyCode),
                Csv(x.InvoiceAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.AppliedAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.DueAmount.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Customer-Dues-{model.AsOfDate:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportSupplierPayablesCsv(DateTime? asOfDate)
    {
        var model = await BuildSupplierPayablesAsync((asOfDate ?? DateTime.UtcNow.Date).Date);
        var csv = new StringBuilder("SupplierId,Supplier,GoodsReceipt,ReceiptDate,Currency,ReceiptAmount,AppliedAmount,OutstandingAmount\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.SupplierId.ToString()), Csv(x.SupplierName), Csv(x.ReceiptNumber),
                Csv(x.BusinessDate.ToString("yyyy-MM-dd")), Csv(x.CurrencyCode),
                Csv(x.ReceiptAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.AppliedAmount.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.OutstandingAmount.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Supplier-Payables-{model.AsOfDate:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportStockLedgerCsv(DateTime? fromDate, DateTime? toDate, long? productId, long? warehouseId)
    {
        var startDate = (fromDate ?? DateTime.UtcNow.Date.AddDays(-30)).Date;
        var endDate = (toDate ?? DateTime.UtcNow.Date).Date;
        if (startDate > endDate)
            return BadRequest("From date must be on or before to date.");

        var accessible = await GetAccessibleWarehouseIdsAsync();
        if (warehouseId.HasValue && !accessible.Contains(warehouseId.Value))
            return Forbid();

        var query =
            from movement in _db.StockMovements.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on movement.PostingId equals posting.PostingId
            join batch in _db.ProductBatches.AsNoTracking() on movement.ProductBatchId equals batch.ProductBatchId
            join product in _db.Products.AsNoTracking() on movement.ProductId equals product.ProductId
            join warehouse in _db.Warehouses.AsNoTracking() on batch.WarehouseId equals warehouse.WarehouseId
            where posting.BusinessDate >= startDate && posting.BusinessDate < endDate.AddDays(1) &&
                  accessible.Contains(batch.WarehouseId)
            select new
            {
                posting.BusinessDate, movement.StockMovementId, movement.PostingId,
                movement.ProductId, product.Sku, product.Name, batch.WarehouseId,
                WarehouseName = warehouse.Name, batch.ProductBatchId,
                BatchNumber = batch.BatchNumber ?? (batch.IsUnbatched ? "Unbatched" : "—"),
                movement.Bucket, movement.MovementKind, movement.QuantityDelta, movement.ValueDelta
            };

        if (productId.HasValue)
            query = query.Where(x => x.ProductId == productId.Value);
        if (warehouseId.HasValue)
            query = query.Where(x => x.WarehouseId == warehouseId.Value);

        var rows = await query.OrderByDescending(x => x.BusinessDate)
            .ThenByDescending(x => x.StockMovementId).Take(5000).ToListAsync();
        var csv = new StringBuilder("BusinessDate,MovementId,PostingId,ProductId,SKU,Product,WarehouseId,Warehouse,BatchId,Batch,Bucket,MovementKind,QuantityDelta,ValueDelta\n");
        foreach (var x in rows)
            csv.AppendLine(string.Join(",", Csv(x.BusinessDate.ToString("yyyy-MM-dd")),
                Csv(x.StockMovementId.ToString()), Csv(x.PostingId.ToString()), Csv(x.ProductId.ToString()),
                Csv(x.Sku), Csv(x.Name), Csv(x.WarehouseId.ToString()), Csv(x.WarehouseName),
                Csv(x.ProductBatchId.ToString()), Csv(x.BatchNumber), Csv(x.Bucket), Csv(x.MovementKind),
                Csv(x.QuantityDelta.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.ValueDelta.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Stock-Ledger-{startDate:yyyyMMdd}-{endDate:yyyyMMdd}.csv");
    }

    private async Task<CustomerDueReportViewModel> BuildCustomerDuesAsync(DateTime asOfDate)
    {
        var accessible = await GetAccessibleWarehouseIdsAsync();
        var entries = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join sale in _db.Sales.AsNoTracking() on document.DocumentId equals sale.DocumentId
            where entry.CustomerId != null && entry.EntryKind == "CustomerInvoice" &&
                  entry.Side == "Debit" && document.Status == "Posted" &&
                  posting.BusinessDate < asOfDate.AddDays(1) && accessible.Contains(sale.WarehouseId)
            orderby posting.BusinessDate descending
            select new
            {
                entry.AccountEntryId,
                CustomerId = entry.CustomerId!.Value,
                InvoiceId = document.DocumentId,
                InvoiceNumber = document.DocumentNo ?? ("INV-" + document.DocumentId),
                posting.BusinessDate,
                document.CurrencyCode,
                entry.Amount
            }).ToListAsync();

        var ids = entries.Select(x => x.AccountEntryId).ToArray();
        var allocations = ids.Length == 0 ? new Dictionary<long, decimal>() :
            await _db.AccountAllocations.AsNoTracking()
                .Where(x => ids.Contains(x.DebitEntryId) && x.AllocatedUtc < asOfDate.AddDays(1))
                .GroupBy(x => x.DebitEntryId)
                .Select(g => new { Id = g.Key, Amount = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Id, x => x.Amount);
        var customerIds = entries.Select(x => x.CustomerId).Distinct().ToArray();
        var names = await _db.Customers.AsNoTracking()
            .Where(x => customerIds.Contains(x.CustomerId))
            .ToDictionaryAsync(x => x.CustomerId, x => x.Name);

        var rows = entries.Select(x =>
        {
            var applied = allocations.GetValueOrDefault(x.AccountEntryId);
            var due = Math.Max(0m, decimal.Round(x.Amount - applied, 2, MidpointRounding.AwayFromZero));
            return new CustomerDueReportRowViewModel
            {
                CustomerId = x.CustomerId,
                CustomerName = names.GetValueOrDefault(x.CustomerId, $"Customer #{x.CustomerId}"),
                InvoiceId = x.InvoiceId,
                InvoiceNumber = x.InvoiceNumber,
                BusinessDate = x.BusinessDate,
                CurrencyCode = x.CurrencyCode,
                InvoiceAmount = x.Amount,
                AppliedAmount = applied,
                DueAmount = due
            };
        }).Where(x => x.DueAmount > 0m).ToList();

        return new CustomerDueReportViewModel { AsOfDate = asOfDate, Rows = rows, TotalDue = rows.Sum(x => x.DueAmount) };
    }

    private async Task<SupplierPayableReportViewModel> BuildSupplierPayablesAsync(DateTime asOfDate)
    {
        var accessible = await GetAccessibleWarehouseIdsAsync();
        var entries = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join receipt in _db.GoodsReceipts.AsNoTracking() on document.DocumentId equals receipt.DocumentId
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            join supplier in _db.Suppliers.AsNoTracking() on entry.SupplierId equals supplier.SupplierId
            where entry.SupplierId != null && entry.EntryKind == "SupplierReceipt" &&
                  entry.Side == "Credit" && document.Status == "Posted" &&
                  posting.BusinessDate < asOfDate.AddDays(1) && accessible.Contains(order.WarehouseId)
            orderby posting.BusinessDate descending
            select new
            {
                entry.AccountEntryId, SupplierId = supplier.SupplierId, SupplierName = supplier.Name,
                ReceiptId = document.DocumentId, ReceiptNumber = document.DocumentNo ?? ("GRN-" + document.DocumentId),
                posting.BusinessDate, document.CurrencyCode, entry.Amount
            }).ToListAsync();

        var ids = entries.Select(x => x.AccountEntryId).ToArray();
        var allocations = ids.Length == 0 ? new Dictionary<long, decimal>() :
            await _db.AccountAllocations.AsNoTracking()
                .Where(x => ids.Contains(x.CreditEntryId) && x.AllocatedUtc < asOfDate.AddDays(1))
                .GroupBy(x => x.CreditEntryId)
                .Select(g => new { Id = g.Key, Amount = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Id, x => x.Amount);

        var rows = entries.Select(x =>
        {
            var applied = allocations.GetValueOrDefault(x.AccountEntryId);
            var due = Math.Max(0m, decimal.Round(x.Amount - applied, 2, MidpointRounding.AwayFromZero));
            return new SupplierPayableReportRowViewModel
            {
                SupplierId = x.SupplierId,
                SupplierName = x.SupplierName,
                ReceiptId = x.ReceiptId,
                ReceiptNumber = x.ReceiptNumber,
                BusinessDate = x.BusinessDate,
                CurrencyCode = x.CurrencyCode,
                ReceiptAmount = x.Amount,
                AppliedAmount = applied,
                OutstandingAmount = due
            };
        }).Where(x => x.OutstandingAmount > 0m).ToList();

        return new SupplierPayableReportViewModel { AsOfDate = asOfDate, Rows = rows, TotalOutstanding = rows.Sum(x => x.OutstandingAmount) };
    }

    private async Task<HashSet<long>> GetAccessibleWarehouseIdsAsync()
    {
        var ids = (await _warehouseFacade.GetWarehousesAsync()).Select(x => x.WarehouseId).ToHashSet();
        if (User.IsInRole("Owner"))
            return ids;
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new HashSet<long>();
        ids.IntersectWith(await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId));
        return ids;
    }

    private static string Csv(string? value)
    {
        var safe = value ?? string.Empty;
        if (safe.Length > 0 && safe[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            safe = "'" + safe;
        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private FileContentResult CsvDownload(StringBuilder csv, string fileName)
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

}
