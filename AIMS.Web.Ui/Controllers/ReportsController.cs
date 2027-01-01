using System.Security.Claims;
using System.Text;
using System.Globalization;
using AIMS.DataAccess;
using AIMS.Entities;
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
    public async Task<IActionResult> CustomerDues(DateTime? asOfDate, int page = 1)
    {
        var reportDate = (asOfDate ?? BangladeshTime.Today).Date;
        var model = await BuildCustomerDuesAsync(reportDate);
        model.Rows = PaginateReportRows(model.Rows, page, nameof(CustomerDues),
            new Dictionary<string, string> { ["asOfDate"] = reportDate.ToString("yyyy-MM-dd") });
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> SupplierPayables(DateTime? asOfDate, int page = 1)
    {
        var reportDate = (asOfDate ?? BangladeshTime.Today).Date;
        var model = await BuildSupplierPayablesAsync(reportDate);
        model.Rows = PaginateReportRows(model.Rows, page, nameof(SupplierPayables),
            new Dictionary<string, string> { ["asOfDate"] = reportDate.ToString("yyyy-MM-dd") });
        return View(model);
    }






    [HttpGet]
    public async Task<IActionResult> StockSummaryReport(long? warehouseId, int page = 1)
    {
        var model = await BuildOperationalReportAsync("stock-summary", null, null, null, warehouseId);
        if (model == null) return BadRequest("Invalid warehouse.");
        model.Rows = PaginateReportRows(model.Rows, page, nameof(StockSummaryReport),
            new Dictionary<string, string> { ["warehouseId"] = warehouseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty });
        return View("Operational", model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportOperationalCsv(
        string report, DateTime? fromDate, DateTime? toDate, DateTime? asOfDate, long? warehouseId)
    {
        var model = await BuildOperationalReportAsync(report, fromDate, toDate, asOfDate, warehouseId);
        if (model == null)
            return BadRequest("Invalid report, date range or warehouse.");

        var csv = new StringBuilder("Date,Reference,Name,Details,Quantity,Amount,Currency,Cost,Profit,Status\n");
        foreach (var row in model.Rows)
        {
            csv.AppendLine(string.Join(",", Csv(row.Date?.ToString("yyyy-MM-dd")),
                Csv(row.Reference), Csv(row.Name), Csv(row.Details),
                Csv(row.Quantity.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(row.Amount.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(row.CurrencyCode),
                Csv(row.CostAmount?.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(row.ProfitAmount?.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(row.Status)));
        }

        return CsvDownload(csv, $"{model.ReportKey}-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    private async Task<OperationalReportViewModel?> BuildOperationalReportAsync(
        string report, DateTime? fromDate, DateTime? toDate, DateTime? asOfDate, long? warehouseId)
    {
        var key = (report ?? string.Empty).Trim().ToLowerInvariant();
        var allowed = await GetAccessibleWarehouseIdsAsync();
        if (warehouseId.HasValue && !allowed.Contains(warehouseId.Value))
            return null;

        var selectedWarehouseIds = warehouseId.HasValue
            ? new HashSet<long> { warehouseId.Value }
            : allowed;

        var model = new OperationalReportViewModel
        {
            ReportKey = key,
            CurrencyCode = "BDT",
            FromDate = (fromDate ?? BangladeshTime.Today.AddDays(-30)).Date,
            ToDate = (toDate ?? BangladeshTime.Today).Date,
            AsOfDate = (asOfDate ?? BangladeshTime.Today).Date
        };
        if (model.FromDate > model.ToDate)
            return null;

        switch (key)
        {
            case "stock-summary":
            {
                model.Title = "Stock summary by warehouse";
                model.DateLabel = "As of";
                model.ReferenceLabel = "Product ID";
                model.NameLabel = "Product";
                model.DetailsLabel = "Warehouse";
                model.QuantityLabel = "On hand";
                model.AmountLabel = "Inventory value";
                var rows = await (
                    from balance in _db.ProductStockBalances.AsNoTracking()
                    join product in _db.Products.AsNoTracking() on balance.ProductId equals product.ProductId
                    join warehouse in _db.Warehouses.AsNoTracking() on balance.WarehouseId equals warehouse.WarehouseId
                    where selectedWarehouseIds.Contains(balance.WarehouseId)
                    orderby product.Name, warehouse.Name
                    select new
                    {
                        balance.ProductId, ProductName = product.Name, product.Sku, WarehouseName = warehouse.Name,
                        balance.WarehouseId, balance.Quantity, balance.InventoryValue
                    }).Take(5000).ToListAsync();
                model.Rows = rows.Select(x => new OperationalReportRowViewModel
                {
                    Reference = x.ProductId.ToString(CultureInfo.InvariantCulture),
                    Name = x.ProductName,
                    Details = $"{x.Sku} · {x.WarehouseName}",
                    Quantity = x.Quantity,
                    Amount = x.InventoryValue,
                    CurrencyCode = model.CurrencyCode,
                    Status = x.Quantity <= 0 ? "Out of stock" : "On hand"
                }).ToList();
                break;
            }
            default:
                return null;
        }

        model.WarehouseId = warehouseId;
        model.TotalQuantity = model.Rows.Sum(x => x.Quantity);
        model.TotalAmount = model.Rows.Sum(x => x.Amount);
        model.TotalCost = model.Rows.Sum(x => x.CostAmount ?? 0m);
        model.TotalProfit = model.Rows.Sum(x => x.ProfitAmount ?? 0m);
        ViewBag.Warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(x => allowed.Contains(x.WarehouseId))
            .OrderBy(x => x.Name).ToList();
        return model;
    }

    [HttpGet]
    public async Task<IActionResult> StockLedger(DateTime? fromDate, DateTime? toDate, long? productId, long? warehouseId, int page = 1)
    {
        var startDate = (fromDate ?? BangladeshTime.Today.AddDays(-30)).Date;
        var endDate = (toDate ?? BangladeshTime.Today).Date;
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

        const int pageSize = 25;
        var totalRows = await query.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var model = new StockLedgerReportViewModel
        {
            FromDate = startDate,
            ToDate = endDate,
            ProductId = productId,
            WarehouseId = warehouseId,
            Rows = await query.OrderByDescending(x => x.BusinessDate)
                .ThenByDescending(x => x.StockMovementId)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync()
        };
        ViewBag.TotalRows = totalRows;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "Reports",
            Action = nameof(StockLedger),
            RouteValues = new Dictionary<string, string>
            {
                ["fromDate"] = startDate.ToString("yyyy-MM-dd"),
                ["toDate"] = endDate.ToString("yyyy-MM-dd"),
                ["productId"] = productId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ["warehouseId"] = warehouseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            }
        };

        ViewBag.Products = await _productFacade.GetProductsAsync();
        ViewBag.Warehouses = (await _warehouseFacade.GetWarehousesAsync())
            .Where(x => accessible.Contains(x.WarehouseId)).OrderBy(x => x.Name).ToList();
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCustomerDuesCsv(DateTime? asOfDate)
    {
        var model = await BuildCustomerDuesAsync((asOfDate ?? BangladeshTime.Today).Date);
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
        var model = await BuildSupplierPayablesAsync((asOfDate ?? BangladeshTime.Today).Date);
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
        var startDate = (fromDate ?? BangladeshTime.Today.AddDays(-30)).Date;
        var endDate = (toDate ?? BangladeshTime.Today).Date;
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

    [HttpGet]
    public async Task<IActionResult> Sales(DateTime? fromDate, DateTime? toDate, long? warehouseId, int page = 1)
    {
        var model = await BuildSalesReportAsync(fromDate, toDate, warehouseId);
        if (model == null)
            return BadRequest("From date must be on or before to date, and the selected warehouse must be assigned.");
        ViewBag.Warehouses = await GetAccessibleWarehousesAsync();
        model.Rows = PaginateReportRows(model.Rows, page, nameof(Sales),
            new Dictionary<string, string>
            {
                ["fromDate"] = model.FromDate.ToString("yyyy-MM-dd"),
                ["toDate"] = model.ToDate.ToString("yyyy-MM-dd"),
                ["warehouseId"] = warehouseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            });
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> PurchaseReceipts(DateTime? fromDate, DateTime? toDate, long? warehouseId, int page = 1)
    {
        var model = await BuildPurchaseReceiptReportAsync(fromDate, toDate, warehouseId);
        if (model == null)
            return BadRequest("From date must be on or before to date, and the selected warehouse must be assigned.");
        ViewBag.Warehouses = await GetAccessibleWarehousesAsync();
        model.Rows = PaginateReportRows(model.Rows, page, nameof(PurchaseReceipts),
            new Dictionary<string, string>
            {
                ["fromDate"] = model.FromDate.ToString("yyyy-MM-dd"),
                ["toDate"] = model.ToDate.ToString("yyyy-MM-dd"),
                ["warehouseId"] = warehouseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            });
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExpiringStock(int page = 1)
    {
        var model = await BuildExpiringStockReportAsync();
        model.Rows = PaginateReportRows(model.Rows, page, nameof(ExpiringStock));
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> DeadStock(int page = 1)
    {
        var model = await BuildDeadStockReportAsync();
        model.Rows = PaginateReportRows(model.Rows, page, nameof(DeadStock));
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportSalesCsv(DateTime? fromDate, DateTime? toDate, long? warehouseId)
    {
        var model = await BuildSalesReportAsync(fromDate, toDate, warehouseId);
        if (model == null)
            return BadRequest("Invalid date range or warehouse.");
        var csv = new StringBuilder("Invoice,Date,Customer,Warehouse,Currency,NetSales,COGS,GrossMargin,MarginPercent\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.InvoiceNumber), Csv(x.BusinessDate.ToString("yyyy-MM-dd")),
                Csv(x.CustomerName), Csv(x.WarehouseName), Csv(x.CurrencyCode),
                Csv(x.NetSales.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.CostOfGoodsSold.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.GrossMargin.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.MarginPercent.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Sales-Gross-Margin-{model.FromDate:yyyyMMdd}-{model.ToDate:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportPurchaseReceiptsCsv(DateTime? fromDate, DateTime? toDate, long? warehouseId)
    {
        var model = await BuildPurchaseReceiptReportAsync(fromDate, toDate, warehouseId);
        if (model == null)
            return BadRequest("Invalid date range or warehouse.");
        var csv = new StringBuilder("Receipt,Date,Supplier,Warehouse,Currency,ReceivedQuantity,InventoryValue,PayableAmount\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.ReceiptNumber), Csv(x.BusinessDate.ToString("yyyy-MM-dd")),
                Csv(x.SupplierName), Csv(x.WarehouseName), Csv(x.CurrencyCode),
                Csv(x.ReceivedQuantity.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.InventoryValue.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.PayableAmount.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Purchase-Receipts-{model.FromDate:yyyyMMdd}-{model.ToDate:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportExpiringStockCsv()
    {
        var model = await BuildExpiringStockReportAsync();
        var csv = new StringBuilder("SKU,Product,Batch,Warehouse,ExpiryDate,DaysUntilExpiry,AvailableQuantity\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.Sku), Csv(x.ProductName), Csv(x.BatchNumber),
                Csv(x.WarehouseName), Csv(x.ExpiryDate.ToString("yyyy-MM-dd")),
                Csv(x.DaysUntilExpiry.ToString(CultureInfo.InvariantCulture)),
                Csv(x.AvailableQuantity.ToString("0.00", CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Expiring-Stock-{model.AsOfDate:yyyyMMdd}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportDeadStockCsv()
    {
        var model = await BuildDeadStockReportAsync();
        var csv = new StringBuilder("SKU,Product,Batch,Warehouse,AvailableQuantity,LastMovementUtc,DaysWithoutMovement\n");
        foreach (var x in model.Rows)
            csv.AppendLine(string.Join(",", Csv(x.Sku), Csv(x.ProductName), Csv(x.BatchNumber),
                Csv(x.WarehouseName), Csv(x.AvailableQuantity.ToString("0.00", CultureInfo.InvariantCulture)),
                Csv(x.LastMovementUtc?.ToString("O")),
                Csv(x.DaysWithoutMovement.ToString(CultureInfo.InvariantCulture))));
        return CsvDownload(csv, $"Dead-Stock-{model.AsOfDate:yyyyMMdd}.csv");
    }

    private async Task<SalesReportViewModel?> BuildSalesReportAsync(DateTime? fromDate, DateTime? toDate, long? warehouseId)
    {
        var startDate = (fromDate ?? BangladeshTime.Today.AddDays(-30)).Date;
        var endDate = (toDate ?? BangladeshTime.Today).Date;
        if (startDate > endDate)
            return null;

        var accessible = await GetAccessibleWarehouseIdsAsync();
        if (warehouseId.HasValue && !accessible.Contains(warehouseId.Value))
            return null;

        var query =
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
            join posting in _db.Postings.AsNoTracking()
                on new { sale.DocumentId, VersionNo = document.CurrentVersionNo }
                equals new { posting.DocumentId, posting.VersionNo }
            join warehouse in _db.Warehouses.AsNoTracking() on sale.WarehouseId equals warehouse.WarehouseId
            where document.Status == "Posted" && posting.BusinessDate >= startDate &&
                  posting.BusinessDate < endDate.AddDays(1) && accessible.Contains(sale.WarehouseId)
            select new
            {
                Sale = sale,
                Document = document,
                Posting = posting,
                WarehouseName = warehouse.Name,
                Cogs = _db.SaleLines.Where(x => x.DocumentId == sale.DocumentId)
                    .Sum(x => (decimal?)x.CogsValue) ?? 0m
            };

        if (warehouseId.HasValue)
            query = query.Where(x => x.Sale.WarehouseId == warehouseId.Value);

        var rows = await query.OrderByDescending(x => x.Posting.BusinessDate)
            .ThenByDescending(x => x.Sale.DocumentId).Take(5000)
            .Select(x => new SalesReportRowViewModel
            {
                SaleId = x.Sale.DocumentId,
                InvoiceNumber = x.Document.DocumentNo ?? ("INV-" + x.Sale.DocumentId),
                BusinessDate = x.Posting.BusinessDate,
                CustomerName = x.Sale.CustomerNameSnapshot,
                WarehouseName = x.WarehouseName,
                CurrencyCode = x.Document.CurrencyCode,
                NetSales = x.Sale.TotalAmount,
                CostOfGoodsSold = x.Cogs,
                GrossMargin = x.Sale.TotalAmount - x.Cogs,
                MarginPercent = x.Sale.TotalAmount > 0m
                    ? decimal.Round((x.Sale.TotalAmount - x.Cogs) / x.Sale.TotalAmount * 100m, 2)
                    : 0m
            }).ToListAsync();

        // Net gross margin using posted sales returns up to the report end date.
        // A return reduces net sales by its credit and reduces COGS by the
        // inventory value actually restored to stock (Available or Damaged).
        var saleIds = rows.Select(x => x.SaleId).ToArray();
        if (saleIds.Length > 0)
        {
            var returnTotals = await (
                from line in _db.SalesReturnLines.AsNoTracking()
                join header in _db.SalesReturns.AsNoTracking()
                    on line.DocumentId equals header.DocumentId
                join document in _db.Documents.AsNoTracking()
                    on header.DocumentId equals document.DocumentId
                join posting in _db.Postings.AsNoTracking()
                    on new { document.DocumentId, VersionNo = document.CurrentVersionNo }
                    equals new { posting.DocumentId, posting.VersionNo }
                where saleIds.Contains(header.OriginalSaleId) &&
                      document.DocumentKind == "SalesReturn" &&
                      document.Status == "Posted" &&
                      posting.BusinessDate < endDate.AddDays(1)
                group line by header.OriginalSaleId into grouped
                select new
                {
                    SaleId = grouped.Key,
                    CreditAmount = grouped.Sum(x => x.CreditAmount),
                    RecoveredInventoryValue = grouped.Sum(x => x.RestockValue)
                }).ToDictionaryAsync(x => x.SaleId);

            foreach (var row in rows)
            {
                if (!returnTotals.TryGetValue(row.SaleId, out var returned))
                    continue;

                row.NetSales = Math.Max(0m, row.NetSales - returned.CreditAmount);
                row.CostOfGoodsSold = Math.Max(0m,
                    row.CostOfGoodsSold - returned.RecoveredInventoryValue);
                row.GrossMargin = row.NetSales - row.CostOfGoodsSold;
                row.MarginPercent = row.NetSales > 0m
                    ? decimal.Round(row.GrossMargin / row.NetSales * 100m, 2)
                    : 0m;
            }
        }

        return new SalesReportViewModel
        {
            FromDate = startDate,
            ToDate = endDate,
            WarehouseId = warehouseId,
            Rows = rows,
            TotalNetSales = rows.Sum(x => x.NetSales),
            TotalCogs = rows.Sum(x => x.CostOfGoodsSold),
            TotalGrossMargin = rows.Sum(x => x.GrossMargin)
        };
    }

    private async Task<PurchaseReceiptReportViewModel?> BuildPurchaseReceiptReportAsync(DateTime? fromDate, DateTime? toDate, long? warehouseId)
    {
        var startDate = (fromDate ?? BangladeshTime.Today.AddDays(-30)).Date;
        var endDate = (toDate ?? BangladeshTime.Today).Date;
        if (startDate > endDate)
            return null;

        var accessible = await GetAccessibleWarehouseIdsAsync();
        if (warehouseId.HasValue && !accessible.Contains(warehouseId.Value))
            return null;

        var query =
            from receipt in _db.GoodsReceipts.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on receipt.DocumentId equals document.DocumentId
            join posting in _db.Postings.AsNoTracking()
                on new { receipt.DocumentId, VersionNo = document.CurrentVersionNo }
                equals new { posting.DocumentId, posting.VersionNo }
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            join warehouse in _db.Warehouses.AsNoTracking() on order.WarehouseId equals warehouse.WarehouseId
            where document.Status == "Posted" && posting.BusinessDate >= startDate &&
                  posting.BusinessDate < endDate.AddDays(1) && accessible.Contains(order.WarehouseId)
            select new
            {
                Receipt = receipt,
                Document = document,
                Posting = posting,
                Order = order,
                WarehouseName = warehouse.Name,
                ReceivedQuantity = _db.GoodsReceiptLines.Where(x => x.DocumentId == receipt.DocumentId)
                    .Sum(x => (decimal?)x.Quantity) ?? 0m,
                InventoryValue = _db.GoodsReceiptLines.Where(x => x.DocumentId == receipt.DocumentId)
                    .Sum(x => (decimal?)x.InventoryValue) ?? 0m,
                PayableAmount = _db.GoodsReceiptLines.Where(x => x.DocumentId == receipt.DocumentId)
                    .Sum(x => (decimal?)x.PayableAmount) ?? 0m
            };

        if (warehouseId.HasValue)
            query = query.Where(x => x.Order.WarehouseId == warehouseId.Value);

        var rows = await query.OrderByDescending(x => x.Posting.BusinessDate)
            .ThenByDescending(x => x.Receipt.DocumentId).Take(5000)
            .Select(x => new PurchaseReceiptReportRowViewModel
            {
                ReceiptId = x.Receipt.DocumentId,
                ReceiptNumber = x.Document.DocumentNo ?? ("GRN-" + x.Receipt.DocumentId),
                BusinessDate = x.Posting.BusinessDate,
                SupplierName = x.Order.SupplierNameSnapshot,
                WarehouseName = x.WarehouseName,
                CurrencyCode = x.Document.CurrencyCode,
                ReceivedQuantity = x.ReceivedQuantity,
                InventoryValue = x.InventoryValue,
                PayableAmount = x.PayableAmount
            }).ToListAsync();

        return new PurchaseReceiptReportViewModel
        {
            FromDate = startDate,
            ToDate = endDate,
            WarehouseId = warehouseId,
            Rows = rows,
            TotalInventoryValue = rows.Sum(x => x.InventoryValue),
            TotalPayable = rows.Sum(x => x.PayableAmount)
        };
    }

    private async Task<ExpiringStockReportViewModel> BuildExpiringStockReportAsync()
    {
        var asOf = BangladeshTime.Today;
        var settings = await _db.BusinessSettingses.AsNoTracking().FirstOrDefaultAsync();
        var warningDays = Math.Max(0, Convert.ToInt32(settings?.ExpiryWarningDays ?? (short)30));
        var through = asOf.AddDays(warningDays);
        var accessible = await GetAccessibleWarehouseIdsAsync();

        var rows = await (
            from batch in _db.ProductBatches.AsNoTracking()
            join product in _db.Products.AsNoTracking() on batch.ProductId equals product.ProductId
            join warehouse in _db.Warehouses.AsNoTracking() on batch.WarehouseId equals warehouse.WarehouseId
            where product.IsActive && product.ExpiryTracked && batch.ExpiryDate != null &&
                  batch.ExpiryDate.Value.Date <= through && accessible.Contains(batch.WarehouseId)
            select new
            {
                Batch = batch,
                Product = product,
                WarehouseName = warehouse.Name,
                Available = _db.StockBalances.Where(x => x.ProductBatchId == batch.ProductBatchId && x.Bucket == "Available")
                    .Sum(x => (decimal?)x.Quantity) ?? 0m
            }).ToListAsync();

        return new ExpiringStockReportViewModel
        {
            AsOfDate = asOf,
            ThroughDate = through,
            Rows = rows.Where(x => x.Available > 0m)
                .Select(x => new ExpiringStockReportRowViewModel
                {
                    ProductId = x.Product.ProductId,
                    Sku = x.Product.Sku,
                    ProductName = x.Product.Name,
                    ProductBatchId = x.Batch.ProductBatchId,
                    BatchNumber = x.Batch.BatchNumber ?? (x.Batch.IsUnbatched ? "Unbatched" : "—"),
                    WarehouseName = x.WarehouseName,
                    ExpiryDate = x.Batch.ExpiryDate!.Value.Date,
                    DaysUntilExpiry = (int)(x.Batch.ExpiryDate!.Value.Date - asOf).TotalDays,
                    AvailableQuantity = x.Available
                })
                .OrderBy(x => x.ExpiryDate)
                .ThenBy(x => x.ProductName)
                .ToList()
        };
    }

    private async Task<DeadStockReportViewModel> BuildDeadStockReportAsync()
    {
        var asOf = BangladeshTime.Today;
        var settings = await _db.BusinessSettingses.AsNoTracking().FirstOrDefaultAsync();
        var thresholdDays = Math.Clamp(Convert.ToInt32(settings?.DeadStockDays ?? (short)90), 1, 3650);
        var cutoff = asOf.AddDays(-thresholdDays);
        var accessible = await GetAccessibleWarehouseIdsAsync();

        var batchBalances = await _db.StockBalances.AsNoTracking()
            .Where(x => x.Bucket == "Available")
            .GroupBy(x => new { x.ProductBatchId, x.ProductId })
            .Select(g => new { g.Key.ProductBatchId, g.Key.ProductId, Quantity = g.Sum(x => x.Quantity) })
            .Where(x => x.Quantity > 0m)
            .ToListAsync();

        var batchIds = batchBalances.Select(x => x.ProductBatchId).ToArray();
        if (batchIds.Length == 0)
            return new DeadStockReportViewModel { AsOfDate = asOf, ThresholdDays = thresholdDays };

        var latestMovements = await (
            from movement in _db.StockMovements.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on movement.PostingId equals posting.PostingId
            where batchIds.Contains(movement.ProductBatchId)
            group posting by movement.ProductBatchId into g
            select new { ProductBatchId = g.Key, LastMovementUtc = g.Max(x => x.PostedUtc) }
        ).ToDictionaryAsync(x => x.ProductBatchId, x => x.LastMovementUtc);

        var batches = await _db.ProductBatches.AsNoTracking()
            .Where(x => batchIds.Contains(x.ProductBatchId) && accessible.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.ProductBatchId);
        var productIds = batchBalances.Select(x => x.ProductId).Distinct().ToArray();
        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);
        var warehouseIds = batches.Values.Select(x => x.WarehouseId).Distinct().ToArray();
        var warehouses = await _db.Warehouses.AsNoTracking()
            .Where(x => warehouseIds.Contains(x.WarehouseId))
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Name);

        var batchRows = batchBalances
            .Where(x => batches.ContainsKey(x.ProductBatchId) && products.ContainsKey(x.ProductId))
            .Select(balance =>
            {
                var batch = batches[balance.ProductBatchId];
                return new
                {
                    Balance = balance,
                    Batch = batch,
                    Product = products[balance.ProductId],
                    Warehouse = warehouses.GetValueOrDefault(batch.WarehouseId, "Unknown")
                };
            }).ToList();

        var resultRows = batchRows.Select(x =>
        {
            DateTime? last = latestMovements.TryGetValue(x.Batch.ProductBatchId, out var lastMovementUtc)
                ? lastMovementUtc
                : x.Batch.FirstReceivedUtc;
            return new DeadStockReportRowViewModel
            {
                ProductId = x.Product.ProductId,
                Sku = x.Product.Sku,
                ProductName = x.Product.Name,
                ProductBatchId = x.Batch.ProductBatchId,
                BatchNumber = x.Batch.BatchNumber ?? (x.Batch.IsUnbatched ? "Unbatched" : "—"),
                WarehouseName = x.Warehouse,
                AvailableQuantity = x.Balance.Quantity,
                LastMovementUtc = last,
                DaysWithoutMovement = last.HasValue ? Math.Max(0, (int)(asOf - last.Value.Date).TotalDays) : thresholdDays + 1
            };
        })
        .Where(x => !x.LastMovementUtc.HasValue || x.LastMovementUtc.Value.Date <= cutoff)
        .OrderByDescending(x => x.DaysWithoutMovement)
        .ThenBy(x => x.ProductName)
        .ToList();

        return new DeadStockReportViewModel { AsOfDate = asOf, ThresholdDays = thresholdDays, Rows = resultRows };
    }

    private async Task<List<AIMS.Entities.Warehouse>> GetAccessibleWarehousesAsync()
    {
        var allowedIds = await GetAccessibleWarehouseIdsAsync();
        return (await _warehouseFacade.GetWarehousesAsync())
            .Where(x => allowedIds.Contains(x.WarehouseId))
            .OrderBy(x => x.Name)
            .ToList();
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

    private async Task<CustomerDueReportViewModel> BuildCustomerDuesAsync(DateTime asOfDate)
    {
        var accessible = await GetAccessibleWarehouseIdsAsync();
        var customerEntryQuery =
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join sale in _db.Sales.AsNoTracking() on document.DocumentId equals sale.DocumentId
            where entry.CustomerId != null && entry.EntryKind == "CustomerInvoice" &&
                  entry.Side == "Debit" && document.Status == "Posted" &&
                  posting.BusinessDate < asOfDate.AddDays(1) && accessible.Contains(sale.WarehouseId)
            select new
            {
                entry.AccountEntryId,
                CustomerId = entry.CustomerId!.Value,
                InvoiceId = document.DocumentId,
                InvoiceNumber = document.DocumentNo ?? ("INV-" + document.DocumentId),
                posting.BusinessDate,
                document.CurrencyCode,
                entry.Amount
            };

        // Opening balances have no warehouse assignment. They are visible in this
        // cross-warehouse finance report only to the Owner, not Managers.
        if (User.IsInRole("Owner"))
        {
            var openingCustomerEntries =
                from entry in _db.AccountEntries.AsNoTracking()
                join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
                join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
                join opening in _db.OpeningAccountBalances.AsNoTracking() on document.DocumentId equals opening.DocumentId
                where entry.CustomerId != null && entry.EntryKind == "CustomerOpeningBalance" &&
                      entry.Side == "Debit" && opening.CustomerId == entry.CustomerId &&
                      document.DocumentKind == "OpeningAccountBalance" && document.Status == "Posted" &&
                      posting.BusinessDate < asOfDate.AddDays(1)
                select new
                {
                    entry.AccountEntryId,
                    CustomerId = entry.CustomerId!.Value,
                    InvoiceId = document.DocumentId,
                    InvoiceNumber = "Opening balance · " + opening.SourceReference,
                    posting.BusinessDate,
                    document.CurrencyCode,
                    entry.Amount
                };
            customerEntryQuery = customerEntryQuery.Concat(openingCustomerEntries);
        }

        var entries = await customerEntryQuery
            .OrderByDescending(x => x.BusinessDate)
            .ThenByDescending(x => x.AccountEntryId)
            .ToListAsync();

        var ids = entries.Select(x => x.AccountEntryId).ToArray();
        var allocations = ids.Length == 0 ? new Dictionary<long, decimal>() :
            await _db.AccountAllocations.AsNoTracking()
                .Where(x => ids.Contains(x.DebitEntryId) &&
                            x.AllocatedUtc < asOfDate.AddDays(1) &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal =>
                                reversal.ReversesAllocationId == x.AllocationId &&
                                reversal.AllocatedUtc < asOfDate.AddDays(1)))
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
        var supplierEntryQuery =
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join receipt in _db.GoodsReceipts.AsNoTracking() on document.DocumentId equals receipt.DocumentId
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            join supplier in _db.Suppliers.AsNoTracking() on entry.SupplierId equals supplier.SupplierId
            where entry.SupplierId != null && entry.EntryKind == "SupplierReceipt" &&
                  entry.Side == "Credit" &&
                  (document.Status == "Posted" || document.Status == "Reversed") &&
                  posting.BusinessDate < asOfDate.AddDays(1) && accessible.Contains(order.WarehouseId)
            select new
            {
                entry.AccountEntryId, SupplierId = supplier.SupplierId, SupplierName = supplier.Name,
                ReceiptId = document.DocumentId, ReceiptNumber = document.DocumentNo ?? ("GRN-" + document.DocumentId),
                posting.BusinessDate, document.CurrencyCode, entry.Amount
            };

        // Opening payables are business-wide and have no warehouse association.
        // Only the Owner may see them in this cross-warehouse statement.
        if (User.IsInRole("Owner"))
        {
            var openingSupplierEntries =
                from entry in _db.AccountEntries.AsNoTracking()
                join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
                join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
                join opening in _db.OpeningAccountBalances.AsNoTracking() on document.DocumentId equals opening.DocumentId
                join supplier in _db.Suppliers.AsNoTracking() on entry.SupplierId equals supplier.SupplierId
                where entry.SupplierId != null && entry.EntryKind == "SupplierOpeningBalance" &&
                      entry.Side == "Credit" && opening.SupplierId == entry.SupplierId &&
                      document.DocumentKind == "OpeningAccountBalance" && document.Status == "Posted" &&
                      posting.BusinessDate < asOfDate.AddDays(1)
                select new
                {
                    entry.AccountEntryId, SupplierId = supplier.SupplierId, SupplierName = supplier.Name,
                    ReceiptId = document.DocumentId, ReceiptNumber = "Opening payable · " + opening.SourceReference,
                    posting.BusinessDate, document.CurrencyCode, entry.Amount
                };
            supplierEntryQuery = supplierEntryQuery.Concat(openingSupplierEntries);
        }

        var entries = await supplierEntryQuery
            .OrderByDescending(x => x.BusinessDate)
            .ThenByDescending(x => x.AccountEntryId)
            .ToListAsync();

        var ids = entries.Select(x => x.AccountEntryId).ToArray();
        var allocations = ids.Length == 0 ? new Dictionary<long, decimal>() :
            await _db.AccountAllocations.AsNoTracking()
                .Where(x => ids.Contains(x.CreditEntryId) &&
                            x.AllocatedUtc < asOfDate.AddDays(1) &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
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

    [HttpGet]
    public Task<IActionResult> ExportOperationalExcel(string report, DateTime? fromDate, DateTime? toDate, DateTime? asOfDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportOperationalCsv(report, fromDate, toDate, asOfDate, warehouseId), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportOperationalPdf(string report, DateTime? fromDate, DateTime? toDate, DateTime? asOfDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportOperationalCsv(report, fromDate, toDate, asOfDate, warehouseId), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportCustomerDuesExcel(DateTime? asOfDate) =>
        ConvertCsvExportAsync(ExportCustomerDuesCsv(asOfDate), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportCustomerDuesPdf(DateTime? asOfDate) =>
        ConvertCsvExportAsync(ExportCustomerDuesCsv(asOfDate), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportSupplierPayablesExcel(DateTime? asOfDate) =>
        ConvertCsvExportAsync(ExportSupplierPayablesCsv(asOfDate), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportSupplierPayablesPdf(DateTime? asOfDate) =>
        ConvertCsvExportAsync(ExportSupplierPayablesCsv(asOfDate), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportStockLedgerExcel(DateTime? fromDate, DateTime? toDate, long? productId, long? warehouseId) =>
        ConvertCsvExportAsync(ExportStockLedgerCsv(fromDate, toDate, productId, warehouseId), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportStockLedgerPdf(DateTime? fromDate, DateTime? toDate, long? productId, long? warehouseId) =>
        ConvertCsvExportAsync(ExportStockLedgerCsv(fromDate, toDate, productId, warehouseId), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportSalesExcel(DateTime? fromDate, DateTime? toDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportSalesCsv(fromDate, toDate, warehouseId), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportSalesPdf(DateTime? fromDate, DateTime? toDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportSalesCsv(fromDate, toDate, warehouseId), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportPurchaseReceiptsExcel(DateTime? fromDate, DateTime? toDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportPurchaseReceiptsCsv(fromDate, toDate, warehouseId), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportPurchaseReceiptsPdf(DateTime? fromDate, DateTime? toDate, long? warehouseId) =>
        ConvertCsvExportAsync(ExportPurchaseReceiptsCsv(fromDate, toDate, warehouseId), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportExpiringStockExcel() =>
        ConvertCsvExportAsync(ExportExpiringStockCsv(), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportExpiringStockPdf() =>
        ConvertCsvExportAsync(ExportExpiringStockCsv(), "pdf");

    [HttpGet]
    public Task<IActionResult> ExportDeadStockExcel() =>
        ConvertCsvExportAsync(ExportDeadStockCsv(), "xlsx");

    [HttpGet]
    public Task<IActionResult> ExportDeadStockPdf() =>
        ConvertCsvExportAsync(ExportDeadStockCsv(), "pdf");

    private async Task<IActionResult> ConvertCsvExportAsync(Task<IActionResult> csvTask, string format)
    {
        var result = await csvTask;
        if (result is not FileContentResult csvFile)
            return result;

        if (format is not ("xlsx" or "pdf"))
            return BadRequest("Unsupported report export format.");

        var csvText = Encoding.UTF8.GetString(csvFile.FileContents).TrimStart('\uFEFF');
        var rows = ParseReportCsv(csvText);
        var title = Path.GetFileNameWithoutExtension(csvFile.FileDownloadName ?? "Report");
        var extension = format == "xlsx" ? ".xlsx" : ".pdf";
        var fileName = Path.ChangeExtension(csvFile.FileDownloadName ?? "Report.csv", extension);

        if (format == "xlsx")
        {
            var bytes = AIMS.Web.Ui.Services.ReportFileExporter.ToXlsx(title, rows);
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        var pdf = AIMS.Web.Ui.Services.ReportFileExporter.ToPdf(title, rows);
        return File(pdf, "application/pdf", fileName);
    }

    private static List<IReadOnlyList<string>> ParseReportCsv(string input)
    {
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < input.Length && input[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (ch == '"')
                    quoted = false;
                else
                    field.Append(ch);
            }
            else if (ch == '"' && field.Length == 0)
                quoted = true;
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n')
                    i++;
                row.Add(field.ToString());
                field.Clear();
                if (row.Count > 1 || row.Any(x => x.Length > 0))
                    rows.Add(row.ToArray());
                row.Clear();
            }
            else
                field.Append(ch);
        }

        if (quoted)
            throw new InvalidDataException("The generated report CSV contains an invalid quoted field.");
        row.Add(field.ToString());
        if (row.Count > 1 || row.Any(x => x.Length > 0))
            rows.Add(row.ToArray());
        return rows;
    }

    private List<T> PaginateReportRows<T>(
        List<T> rows,
        int page,
        string action,
        Dictionary<string, string>? routeValues = null)
    {
        const int pageSize = 25;
        var totalRows = rows.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRows / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        ViewBag.TotalRows = totalRows;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRows,
            Controller = "Reports",
            Action = action,
            RouteValues = routeValues ?? new Dictionary<string, string>()
        };

        return rows.Skip((page - 1) * pageSize).Take(pageSize).ToList();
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
