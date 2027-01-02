using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using System.Security.Cryptography;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff")]
public class SalesController : Controller
{
    private readonly ISaleFacade _saleFacade;
    private readonly IDocumentFacade _documentFacade;
    private readonly ISaleLineFacade _saleLineFacade;
    private readonly IDocumentLineFacade _documentLineFacade;
    private readonly ICustomerFacade _customerFacade;
    private readonly IProductFacade _productFacade;
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly ManualPaymentPostingService _manualPaymentPostingService;
    private readonly UserManager<IdentityUser<Guid>> _userManager;

    public SalesController(
        ISaleFacade saleFacade,
        IDocumentFacade documentFacade,
        ISaleLineFacade saleLineFacade,
        IDocumentLineFacade documentLineFacade,
        ICustomerFacade customerFacade,
        IProductFacade productFacade,
        IBusinessSettingsFacade settingsFacade,
        ApplicationDbContext db,
        IWarehouseFacade warehouseFacade,
        ManualPaymentPostingService manualPaymentPostingService,
        UserManager<IdentityUser<Guid>> userManager)
    {
        _saleFacade = saleFacade;
        _documentFacade = documentFacade;
        _saleLineFacade = saleLineFacade;
        _documentLineFacade = documentLineFacade;
        _customerFacade = customerFacade;
        _productFacade = productFacade;
        _settingsFacade = settingsFacade;
        _db = db;
        _warehouseFacade = warehouseFacade;
        _manualPaymentPostingService = manualPaymentPostingService;
        _userManager = userManager;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var accessibleWarehouseIds = accessibleWarehouses.Select(x => x.WarehouseId).ToHashSet();
        ViewBag.WarehouseNames = accessibleWarehouses.ToDictionary(x => x.WarehouseId, x => x.Name);

        var sales = (await _saleFacade.GetSalesAsync())
            .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId))
            .ToList();
        var allDocuments = await _documentFacade.GetDocumentsAsync();
        var documents = allDocuments
            .Where(IsSaleDocument)
            .ToDictionary(x => x.DocumentId);
        var lines = await _saleLineFacade.GetSaleLinesAsync();

        sales = sales.Where(x => documents.ContainsKey(x.DocumentId)).ToList();
        if (User.IsInRole("Sales Staff"))
        {
            var actorId = CurrentUserId();
            if (actorId == Guid.Empty)
                return Forbid();

            sales = sales
                .Where(x => documents[x.DocumentId].CreatedByUserId == actorId)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            sales = sales
                .Where(x =>
                    (x.CustomerNameSnapshot ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (documents[x.DocumentId].DocumentNo ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            sales = sales
                .Where(x => documents[x.DocumentId].Status.Equals(status, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var allStatuses = documents.Values.Select(x => x.Status).Distinct().OrderBy(x => x).ToList();
        var orderedSales = sales.OrderByDescending(x => documents[x.DocumentId].CreatedUtc).ToList();
        var totalSales = orderedSales.Count;
        var totalRevenue = orderedSales
            .Where(x => !new[] { "Draft", "Cancelled", "Void" }.Contains(
                documents[x.DocumentId].Status,
                StringComparer.OrdinalIgnoreCase))
            .Sum(x => x.TotalAmount);
        const int pageSize = 15;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalSales / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        sales = orderedSales.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalSales,
            Controller = "Sales",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = status ?? "All"
            }
        };

        var saleIds = sales.Select(x => x.DocumentId).ToHashSet();
        documents = documents.Where(x => saleIds.Contains(x.Key))
            .ToDictionary(x => x.Key, x => x.Value);
        ViewBag.Documents = documents;

        // The Sales list used to show "Collect payment" for every posted invoice.
        // Compute the actual invoice due so settled POS/Walk-in invoices do not
        // send staff to a payment page that correctly rejects duplicate receipts.
        var outstandingBalances = new Dictionary<long, decimal>();
        foreach (var postedSale in sales.Where(x =>
                     documents[x.DocumentId].Status.Equals("Posted", StringComparison.OrdinalIgnoreCase)))
        {
            outstandingBalances[postedSale.DocumentId] =
                await _manualPaymentPostingService.GetCustomerInvoiceDueAsync(postedSale.DocumentId);
        }
        ViewBag.OutstandingBalances = outstandingBalances;

        var saleLines = lines.Where(x => saleIds.Contains(x.DocumentId)).ToList();
        ViewBag.LineCounts = saleLines
            .GroupBy(x => x.DocumentId)
            .ToDictionary(x => x.Key, x => x.Count());
        ViewBag.LineSummaries = saleLines
            .GroupBy(x => x.DocumentId)
            .ToDictionary(group => group.Key, group =>
            {
                var items = group.Take(8)
                    .Select(line => $"{line.ProductNameSnapshot} × {line.Quantity:N2} {line.UnitSnapshot}")
                    .ToList();
                if (group.Count() > 8)
                    items.Add($"+{group.Count() - 8} more item(s)");
                return string.Join("; ", items);
            });

        var draftSales = sales
            .Where(sale => documents[sale.DocumentId].Status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var pricingStatuses = new Dictionary<long, string>();
        var canApprovePricing = new Dictionary<long, bool>();
        if (draftSales.Count > 0)
        {
            var draftIds = draftSales.Select(x => x.DocumentId).ToArray();
            var draftLines = saleLines.Where(x => draftIds.Contains(x.DocumentId)).ToList();
            var productIds = draftLines.Select(x => x.ProductId).Distinct().ToArray();
            var productRows = await _db.Products.AsNoTracking()
                .Where(x => productIds.Contains(x.ProductId))
                .ToDictionaryAsync(x => x.ProductId);
            var balanceRows = await _db.ProductStockBalances.AsNoTracking()
                .Where(x => accessibleWarehouseIds.Contains(x.WarehouseId) && productIds.Contains(x.ProductId))
                .ToListAsync();
            var balancesByKey = balanceRows.ToDictionary(x => (x.WarehouseId, x.ProductId));
            var versionRows = await _db.DocumentVersions.AsNoTracking()
                .Where(x => draftIds.Contains(x.DocumentId))
                .ToListAsync();
            var versionsByKey = versionRows.ToDictionary(x => (x.DocumentId, x.VersionNo));
            var approvalRows = await _db.Approvals.AsNoTracking()
                .Where(x => draftIds.Contains(x.DocumentId) &&
                            (x.Purpose == "SalesDiscount" || x.Purpose == "BelowCostSale"))
                .ToListAsync();
            var owner = User.IsInRole("Owner");
            var manager = User.IsInRole("Manager");
            var actor = CurrentUserId();
            var discountApprovalPercent = await _db.BusinessSettingses.AsNoTracking()
                .Select(x => x.DiscountApprovalPercent)
                .FirstOrDefaultAsync();

            foreach (var draft in draftSales)
            {
                var currentLines = draftLines.Where(x => x.DocumentId == draft.DocumentId).ToList();
                if (currentLines.Count == 0 || currentLines.Any(line => line.Quantity <= 0m))
                {
                    pricingStatuses[draft.DocumentId] = "Cannot assess pricing — edit this draft";
                    canApprovePricing[draft.DocumentId] = false;
                    continue;
                }

                var costs = productRows.ToDictionary(
                    pair => pair.Key,
                    pair =>
                    {
                        if (balancesByKey.TryGetValue((draft.WarehouseId, pair.Key), out var balance) &&
                            balance.Quantity > 0m)
                            return Money(balance.InventoryValue / balance.Quantity);
                        return Money(pair.Value.DefaultPurchaseUnitCost);
                    });
                var assessment = SalePricingApprovalRules.Assess(
                    draft, documents[draft.DocumentId].CurrentVersionNo, currentLines, costs, discountApprovalPercent);

                if (!assessment.RequiresApproval)
                {
                    pricingStatuses[draft.DocumentId] = "Not required";
                    canApprovePricing[draft.DocumentId] = false;
                    continue;
                }

                var versionNo = documents[draft.DocumentId].CurrentVersionNo;
                var hasValidSnapshot = versionsByKey.TryGetValue((draft.DocumentId, versionNo), out var version) &&
                    CryptographicOperations.FixedTimeEquals(version.PayloadHash, assessment.PayloadHash);
                var approvedPurposes = approvalRows
                    .Where(x => x.DocumentId == draft.DocumentId && x.VersionNo == versionNo &&
                                x.Decision == "Approved")
                    .Select(x => x.Purpose)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var discountApproved = !assessment.HasDiscount || approvedPurposes.Contains("SalesDiscount");
                var belowCostApproved = !assessment.HasBelowCostLine || approvedPurposes.Contains("BelowCostSale");
                var fullyApproved = hasValidSnapshot && discountApproved && belowCostApproved;

                pricingStatuses[draft.DocumentId] = fullyApproved
                    ? "Approved"
                    : assessment.HasBelowCostLine
                        ? "Owner approval required (below cost)"
                        : "Discount approval required";
                canApprovePricing[draft.DocumentId] =
                    !fullyApproved &&
                    (owner || (manager && !assessment.HasBelowCostLine)) &&
                    (owner || documents[draft.DocumentId].CreatedByUserId != actor);
            }
        }

        ViewBag.PricingApprovalStatus = pricingStatuses;
        ViewBag.CanApprovePricing = canApprovePricing;
        ViewBag.Search = search ?? string.Empty;
        ViewBag.SelectedStatus = status ?? "All";
        ViewBag.Statuses = allStatuses;
        ViewBag.TotalSales = totalSales;
        ViewBag.TotalRevenue = totalRevenue;

        return View(sales);
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadSaleFormData();
        var warehouses = (List<Warehouse>)ViewBag.Warehouses;
        var defaultWarehouseId = await GetDefaultWarehouseIdAsync(warehouses);

        var customers = (List<Customer>)ViewBag.Customers;
        var walkInCustomerId = customers.FirstOrDefault(x => x.IsWalkIn)?.CustomerId ?? 0L;
        var products = (List<Product>)ViewBag.Products;
        var defaultProduct = products.FirstOrDefault(x => x.IsActive);
        var defaultUnitPrice = defaultProduct?.SellingUnitPrice ?? 0m;

        return View(new SaleEntryViewModel
        {
            WarehouseId = defaultWarehouseId,
            CustomerId = walkInCustomerId,
            CheckoutPaymentAmount = walkInCustomerId > 0 ? Money(defaultUnitPrice) : 0m,
            CheckoutPaymentMethod = walkInCustomerId > 0 ? "Cash" : null,
            Lines = new List<SaleEntryLineViewModel>
            {
                new()
                {
                    ProductId = defaultProduct?.ProductId ?? 0L,
                    Quantity = 1m,
                    UnitPrice = Money(defaultUnitPrice)
                }
            }
        });
    }

    /// <summary>
    /// Returns a live FEFO/FIFO batch allocation preview. This is advisory only;
    /// final stock is re-read and allocated inside the serializable posting
    /// transaction when the sale is fulfilled.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetBatchRecommendations(
        long productId,
        long warehouseId,
        decimal quantity)
    {
        if (productId <= 0 || warehouseId <= 0 ||
            quantity <= 0m || quantity > ValidationRules.MaxDecimalValue)
            return BadRequest(new { message = "Select a product, warehouse and positive quantity." });

        var warehouses = await GetAccessibleWarehousesAsync();
        if (!warehouses.Any(x => x.WarehouseId == warehouseId))
            return Forbid();

        var product = await _db.Products.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProductId == productId && x.IsActive);
        if (product == null)
            return NotFound(new { message = "The selected product is unavailable." });

        if (!ValidationRules.HasValidScale(quantity, product.QuantityScale) ||
            !ValidationRules.HasValidIncrement(quantity, product.QuantityIncrement))
            return BadRequest(new
            {
                message = product.QuantityScale == 0
                    ? $"Quantity must be a whole number ({product.BaseUnit})."
                    : $"Quantity must follow the product's configured quantity precision."
            });

        var today = BangladeshTime.Today;
        var batches = await _db.ProductBatches.AsNoTracking()
            .Where(x => x.ProductId == productId &&
                        x.WarehouseId == warehouseId &&
                        (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date >= today))
            .ToListAsync();

        var batchIds = batches.Select(x => x.ProductBatchId).ToArray();
        var availableByBatch = batchIds.Length == 0
            ? new Dictionary<long, decimal>()
            : await _db.StockBalances.AsNoTracking()
                .Where(x => batchIds.Contains(x.ProductBatchId) &&
                            x.Bucket == "Available" &&
                            x.Quantity > 0m)
                .GroupBy(x => x.ProductBatchId)
                .Select(group => new
                {
                    ProductBatchId = group.Key,
                    Quantity = group.Sum(x => x.Quantity)
                })
                .ToDictionaryAsync(x => x.ProductBatchId, x => x.Quantity);

        var candidates = batches
            .Select(batch => new BatchAllocationCandidate(
                batch,
                availableByBatch.GetValueOrDefault(batch.ProductBatchId)))
            .ToList();

        var recommendation = BatchAllocationPlanner.Recommend(
            product.ExpiryTracked,
            candidates,
            quantity,
            today);

        return Json(new
        {
            strategy = recommendation.Strategy,
            strategyLabel = product.ExpiryTracked
                ? "FEFO · Earliest expiry first"
                : "FIFO · Oldest received first",
            productName = product.Name,
            productUnit = product.BaseUnit,
            requestedQuantity = recommendation.RequestedQuantity,
            recommendedQuantity = recommendation.RecommendedQuantity,
            unallocatedQuantity = recommendation.UnallocatedQuantity,
            canFulfil = recommendation.CanFulfil,
            batches = recommendation.Lines.Select((line, index) => new
            {
                sequence = index + 1,
                line.ProductBatchId,
                line.BatchLabel,
                expiryDate = line.ExpiryDate?.ToString("dd MMM yyyy"),
                firstReceivedDate = line.FirstReceivedUtc?.ToString("dd MMM yyyy"),
                availableQuantity = line.AvailableQuantity,
                recommendedQuantity = line.RecommendedQuantity
            })
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(SaleEntryViewModel model)
    {
        model.Lines ??= new List<SaleEntryLineViewModel>();
        ValidateSaleLines(model);

        var customer = await _customerFacade.GetCustomerByIdAsync(model.CustomerId);
        if (customer == null || !customer.IsActive)
            ModelState.AddModelError(nameof(model.CustomerId), "Select an active customer.");

        var products = await _productFacade.GetProductsAsync();
        var productLookup = products.Where(x => x.IsActive).ToDictionary(x => x.ProductId);
        ValidateSelectedProducts(model, productLookup);
        ApplyServerPricesAndValidate(model, productLookup);
        var calculatedTotal = CalculateTotal(model, productLookup);
        if (customer != null)
            ValidateCheckoutPayment(model, customer, calculatedTotal);

        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var selectedWarehouse = accessibleWarehouses.FirstOrDefault(x => x.WarehouseId == model.WarehouseId);
        if (selectedWarehouse == null)
            ModelState.AddModelError(nameof(model.WarehouseId), "Select a warehouse assigned to your account.");
        else
            await ValidateAvailableStockAsync(model, selectedWarehouse.WarehouseId, productLookup);

        if (!ModelState.IsValid || customer == null || selectedWarehouse == null)
        {
            await LoadSaleFormData();
            return View(model);
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        var currency = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode;

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var document = new Document
            {
                DocumentKind = "Sale",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = currency,
                CreatedByUserId = userId,
                CreatedUtc = DateTime.UtcNow
            };
            await _documentFacade.AddDocumentAsync(document);

            var sale = new Sale
            {
                DocumentId = document.DocumentId,
                CustomerId = customer.CustomerId,
                WarehouseId = selectedWarehouse.WarehouseId,
                CustomerNameSnapshot = customer.Name,
                InvoiceDiscountAmount = 0m,
                TotalAmount = calculatedTotal,
                CheckoutPaymentAmount = model.CheckoutPaymentAmount,
                CheckoutPaymentMethod = model.CheckoutPaymentAmount > 0m ? model.CheckoutPaymentMethod : null,
                CheckoutPaymentReference = model.CheckoutPaymentAmount > 0m ? model.CheckoutPaymentReference : null,
                CheckoutCashTenderedAmount = model.CheckoutPaymentAmount > 0m && model.CheckoutPaymentMethod == "Cash"
                    ? model.CheckoutCashTenderedAmount
                    : null
            };
            await _saleFacade.AddSaleAsync(sale);

            await ReplaceSaleLines(document.DocumentId, model, productLookup);
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Sale saved as Draft. Stock has not been changed.";
            return RedirectToAction(nameof(Index));
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The sale could not be saved. No stock was posted. Please try again.");
            await LoadSaleFormData();
            return View(model);
        }
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApprovePricing(long id, string reason)
    {
        var actorId = CurrentUserId();
        if (actorId == Guid.Empty)
            return Forbid();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 || reason.Trim().Length > 1000)
        {
            TempData["ErrorMessage"] = "Enter an approval reason between 5 and 1,000 characters.";
            return RedirectToAction(nameof(Index));
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable);
        try
        {
            var document = await _db.Documents
                .FromSqlInterpolated($"SELECT * FROM [ss].[Document] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();
            var sale = await _db.Sales
                .FromSqlInterpolated($"SELECT * FROM [ss].[Sale] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id}")
                .SingleOrDefaultAsync();

            if (document == null || sale == null || !IsSaleDocument(document) || !IsDraft(document))
            {
                await transaction.RollbackAsync();
                return NotFound();
            }

            if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == sale.WarehouseId))
            {
                await transaction.RollbackAsync();
                return Forbid();
            }

            // A manager cannot approve their own sale. An Owner may act as the
            // independent approver when the business has no second Owner account.
            if (!User.IsInRole("Owner") && document.CreatedByUserId == actorId)
            {
                await transaction.RollbackAsync();
                return Forbid();
            }

            var lines = await _db.SaleLines.AsNoTracking()
                .Where(x => x.DocumentId == id)
                .OrderBy(x => x.LineId)
                .ToListAsync();
            if (lines.Count == 0)
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "A sale without lines cannot be approved.";
                return RedirectToAction(nameof(Index));
            }

            var unitCosts = await GetCurrentUnitCostsAsync(sale.WarehouseId, lines);
            var discountApprovalPercent = await _db.BusinessSettingses.AsNoTracking()
                .Select(x => x.DiscountApprovalPercent)
                .FirstOrDefaultAsync();
            var assessment = SalePricingApprovalRules.Assess(
                sale, document.CurrentVersionNo, lines, unitCosts, discountApprovalPercent);

            if (!assessment.RequiresApproval)
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "This sale does not currently require discount or below-cost approval.";
                return RedirectToAction(nameof(Index));
            }

            if (assessment.HasBelowCostLine && !User.IsInRole("Owner"))
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] = "A sale priced below inventory cost requires Owner approval.";
                return RedirectToAction(nameof(Index));
            }

            var snapshot = await _db.DocumentVersions
                .FromSqlInterpolated($"SELECT * FROM [ss].[DocumentVersion] WITH (UPDLOCK,HOLDLOCK) WHERE [DocumentId]={id} AND [VersionNo]={document.CurrentVersionNo}")
                .SingleOrDefaultAsync();

            if (snapshot != null &&
                !CryptographicOperations.FixedTimeEquals(snapshot.PayloadHash, assessment.PayloadHash))
            {
                // The inventory WAC or sale pricing changed after a previous
                // review. Start a fresh version instead of rewriting audit data.
                document.CurrentVersionNo++;
                await _db.SaveChangesAsync();
                assessment = SalePricingApprovalRules.Assess(
                    sale, document.CurrentVersionNo, lines, unitCosts, discountApprovalPercent);
                snapshot = null;
            }

            if (snapshot == null)
            {
                _db.DocumentVersions.Add(new DocumentVersion
                {
                    DocumentId = id,
                    VersionNo = document.CurrentVersionNo,
                    PayloadHash = assessment.PayloadHash,
                    SnapshotJson = assessment.SnapshotJson,
                    CapturedByUserId = actorId,
                    CapturedUtc = DateTime.UtcNow
                });
            }

            var purposes = new List<string>();
            if (assessment.HasDiscount)
                purposes.Add("SalesDiscount");
            if (assessment.HasBelowCostLine)
                purposes.Add("BelowCostSale");

            foreach (var purpose in purposes)
            {
                var alreadyApproved = await _db.Approvals.AnyAsync(x =>
                    x.DocumentId == id &&
                    x.VersionNo == document.CurrentVersionNo &&
                    x.Purpose == purpose &&
                    x.Decision == "Approved");
                if (alreadyApproved)
                    continue;

                _db.Approvals.Add(new Approval
                {
                    DocumentId = id,
                    VersionNo = document.CurrentVersionNo,
                    Purpose = purpose,
                    Decision = "Approved",
                    Reason = reason.Trim(),
                    ReviewedByUserId = actorId,
                    ReviewedUtc = DateTime.UtcNow
                });
            }

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = assessment.HasBelowCostLine
                ? "Owner pricing approval recorded. The sale can be fulfilled if stock and credit checks still pass."
                : "Discount approval recorded. The sale can be fulfilled if stock and credit checks still pass.";
        }
        catch
        {
            await transaction.RollbackAsync();
            _db.ChangeTracker.Clear();
            TempData["ErrorMessage"] = "Pricing approval could not be recorded. No approval was committed.";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Invoice(long id)
    {
        var record = await (
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on sale.DocumentId equals document.DocumentId
            where sale.DocumentId == id &&
                  document.DocumentKind == "Sale" &&
                  document.Status == "Posted"
            select new { Sale = sale, Document = document })
            .SingleOrDefaultAsync();

        if (record == null)
            return NotFound();

        if (User.IsInRole("Sales Staff") &&
            record.Document.CreatedByUserId != CurrentUserId())
            return Forbid();

        var warehouses = await GetAccessibleWarehousesAsync();
        var warehouse = warehouses.SingleOrDefault(x => x.WarehouseId == record.Sale.WarehouseId);
        if (warehouse == null)
            return Forbid();

        var posting = await _db.Postings.AsNoTracking()
            .Where(x => x.DocumentId == id && x.VersionNo == record.Document.CurrentVersionNo)
            .Select(x => new { x.PostedUtc })
            .SingleOrDefaultAsync();

        var invoiceEntryId = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join sourcePosting in _db.Postings.AsNoTracking()
                on entry.PostingId equals sourcePosting.PostingId
            where sourcePosting.DocumentId == id &&
                  sourcePosting.VersionNo == record.Document.CurrentVersionNo &&
                  entry.EntryKind == "CustomerInvoice" &&
                  entry.Side == "Debit"
            select (long?)entry.AccountEntryId)
            .SingleOrDefaultAsync();

        var appliedAmount = invoiceEntryId.HasValue
            ? await _db.AccountAllocations.AsNoTracking()
                .Where(x => x.DebitEntryId == invoiceEntryId.Value &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .SumAsync(x => (decimal?)x.Amount) ?? 0m
            : 0m;
        var dueAmount = Math.Max(0m,
            decimal.Round(record.Sale.TotalAmount - appliedAmount, 2, MidpointRounding.AwayFromZero));

        var lines = await _db.SaleLines.AsNoTracking()
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .Select(x => new SalesInvoiceLineViewModel
            {
                ProductName = x.ProductNameSnapshot,
                Quantity = x.Quantity,
                Unit = x.UnitSnapshot,
                UnitPrice = x.UnitPrice,
                DiscountAmount = x.ExplicitDiscountAmount + x.InvoiceDiscountAllocation,
                NetAmount = x.NetAmount
            })
            .ToListAsync();

        return View(new SalesInvoiceViewModel
        {
            SaleId = id,
            InvoiceNumber = record.Document.DocumentNo ?? $"INV-{id}",
            IssuedUtc = posting?.PostedUtc ?? record.Document.CreatedUtc,
            CustomerName = record.Sale.CustomerNameSnapshot,
            WarehouseName = warehouse.Name,
            CurrencyCode = record.Document.CurrencyCode,
            TotalAmount = record.Sale.TotalAmount,
            PaidAmount = Math.Max(0m, record.Sale.TotalAmount - dueAmount),
            DueAmount = dueAmount,
            Lines = lines
        });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var sale = await _saleFacade.GetSaleByIdAsync(id);
        if (document == null || sale == null || !IsSaleDocument(document) || !IsDraft(document))
            return NotFound();
        if (User.IsInRole("Sales Staff") && document.CreatedByUserId != CurrentUserId())
            return Forbid();

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == sale.WarehouseId))
            return Forbid();

        var saleLines = (await _saleLineFacade.GetSaleLinesAsync())
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .ToList();

        await LoadSaleFormData();
        return View(new SaleEntryViewModel
        {
            DocumentId = id,
            WarehouseId = sale.WarehouseId,
            CustomerId = sale.CustomerId,
            CheckoutPaymentAmount = sale.CheckoutPaymentAmount ?? 0m,
            CheckoutPaymentMethod = sale.CheckoutPaymentMethod,
            CheckoutPaymentReference = sale.CheckoutPaymentReference,
            CheckoutCashTenderedAmount = sale.CheckoutCashTenderedAmount,
            Lines = saleLines.Select(x => new SaleEntryLineViewModel
            {
                ProductId = x.ProductId,
                Quantity = x.Quantity,
                UnitPrice = x.UnitPrice,
                DiscountAmount = x.ExplicitDiscountAmount
            }).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, SaleEntryViewModel model)
    {
        if (id != model.DocumentId)
            return BadRequest();

        model.Lines ??= new List<SaleEntryLineViewModel>();

        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var sale = await _saleFacade.GetSaleByIdAsync(id);
        if (document == null || sale == null || !IsSaleDocument(document) || !IsDraft(document))
            return NotFound();

        // Match the GET action: Sales Staff may edit only drafts they created.
        // Warehouse assignment alone must not grant access to another employee's sale.
        if (User.IsInRole("Sales Staff") && document.CreatedByUserId != CurrentUserId())
            return Forbid();

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == sale.WarehouseId))
            return Forbid();

        ValidateSaleLines(model);

        var customer = await _customerFacade.GetCustomerByIdAsync(model.CustomerId);
        if (customer == null || !customer.IsActive)
            ModelState.AddModelError(nameof(model.CustomerId), "Select an active customer.");

        var products = await _productFacade.GetProductsAsync();
        var productLookup = products.Where(x => x.IsActive).ToDictionary(x => x.ProductId);
        ValidateSelectedProducts(model, productLookup);
        ApplyServerPricesAndValidate(model, productLookup);
        var calculatedTotal = CalculateTotal(model, productLookup);
        if (customer != null)
            ValidateCheckoutPayment(model, customer, calculatedTotal);

        var accessibleWarehouses = await GetAccessibleWarehousesAsync();
        var selectedWarehouse = accessibleWarehouses.FirstOrDefault(x => x.WarehouseId == model.WarehouseId);
        if (selectedWarehouse == null)
            ModelState.AddModelError(nameof(model.WarehouseId), "Select a warehouse assigned to your account.");
        else
            await ValidateAvailableStockAsync(model, selectedWarehouse.WarehouseId, productLookup);

        if (!ModelState.IsValid || customer == null || selectedWarehouse == null)
        {
            await LoadSaleFormData();
            return View(model);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            sale.CustomerId = customer.CustomerId;
            sale.WarehouseId = selectedWarehouse.WarehouseId;
            sale.CustomerNameSnapshot = customer.Name;
            sale.InvoiceDiscountAmount = 0m;
            sale.TotalAmount = calculatedTotal;
            sale.CheckoutPaymentAmount = model.CheckoutPaymentAmount;
            sale.CheckoutPaymentMethod = model.CheckoutPaymentAmount > 0m ? model.CheckoutPaymentMethod : null;
            sale.CheckoutPaymentReference = model.CheckoutPaymentAmount > 0m ? model.CheckoutPaymentReference : null;
            sale.CheckoutCashTenderedAmount = model.CheckoutPaymentAmount > 0m && model.CheckoutPaymentMethod == "Cash"
                ? model.CheckoutCashTenderedAmount
                : null;

            // Every edit starts a new approval version. Earlier discount/below-cost
            // approvals remain in the audit trail but cannot authorize changed lines.
            document.CurrentVersionNo++;
            await _saleFacade.UpdateSaleAsync(sale);
            await _db.SaveChangesAsync();

            await DeleteSaleLines(id);
            await ReplaceSaleLines(id, model, productLookup);
            await transaction.CommitAsync();

            TempData["SuccessMessage"] = "Draft sale updated successfully.";
            return RedirectToAction(nameof(Index));
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The draft sale could not be updated. Please try again.");
            await LoadSaleFormData();
            return View(model);
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id)
    {
        var document = await _documentFacade.GetDocumentByIdAsync(id);
        var sale = await _saleFacade.GetSaleByIdAsync(id);
        if (document == null || sale == null || !IsSaleDocument(document) || !IsDraft(document))
        {
            TempData["ErrorMessage"] = "Only draft sales can be deleted. Posted sales must be reversed through the return/reversal workflow.";
            return RedirectToAction(nameof(Index));
        }
        if (User.IsInRole("Sales Staff") && document.CreatedByUserId != CurrentUserId())
            return Forbid();

        if (!(await GetAccessibleWarehousesAsync()).Any(x => x.WarehouseId == sale.WarehouseId))
            return Forbid();

        // Preserve pricing-review and approval evidence. A reviewed draft must
        // be edited into a new version rather than deleted with its audit trail.
        if (await _db.Approvals.AnyAsync(x => x.DocumentId == id) ||
            await _db.DocumentVersions.AnyAsync(x => x.DocumentId == id))
        {
            TempData["ErrorMessage"] = "This sale has pricing review or document-version history and cannot be deleted. Edit it to create a new version; previous approvals remain in the audit trail.";
            return RedirectToAction(nameof(Index));
        }

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            await DeleteSaleLines(id);
            await _saleFacade.DeleteSaleAsync(id);
            await _documentFacade.DeleteDocumentAsync(id);
            await transaction.CommitAsync();
            TempData["SuccessMessage"] = "Draft sale deleted successfully.";
        }
        catch
        {
            await transaction.RollbackAsync();
            TempData["ErrorMessage"] = "The draft sale could not be deleted.";
        }

        return RedirectToAction(nameof(Index));
    }

    private static bool IsSaleDocument(Document document) =>
        document.DocumentKind.Equals("Sale", StringComparison.OrdinalIgnoreCase) ||
        document.DocumentKind.Equals("SalesInvoice", StringComparison.OrdinalIgnoreCase);

    private static bool IsDraft(Document document) =>
        document.Status.Equals("Draft", StringComparison.OrdinalIgnoreCase);

    private void ValidateCheckoutPayment(
        SaleEntryViewModel model,
        Customer customer,
        decimal saleTotal)
    {
        saleTotal = Money(saleTotal);
        if (saleTotal <= 0m)
        {
            ModelState.AddModelError(nameof(model.Lines), "A sale must have a positive amount after discounts.");
            return;
        }

        // Walk-in is a protected cash-only system account: ignore any partial
        // amount posted by the browser and settle the complete sale at the counter.
        if (!customer.IsWalkIn &&
            (model.CheckoutPaymentAmount < 0m || model.CheckoutPaymentAmount > saleTotal))
            ModelState.AddModelError(nameof(model.CheckoutPaymentAmount),
                $"Checkout payment must be between 0.00 and the invoice total ({saleTotal:N2}).");

        var paymentAmount = WalkInCheckoutRules.ResolveCheckoutPaymentAmount(
            customer, saleTotal, model.CheckoutPaymentAmount);

        if (customer.IsWalkIn)
        {
            // Keep the existing model-bound amount limit even though the
            // server supplies the full Walk-in payment amount.
            if (paymentAmount > ValidationRules.MaxDecimalValue)
            {
                ModelState.AddModelError(
                    nameof(model.CheckoutPaymentAmount),
                    "The checkout payment exceeds the allowed amount.");
                return;
            }

            // The sale amount and payment method are determined by the server.
            // Cash received is different: it must be entered by the cashier and
            // must never be fabricated when the browser submits a blank value.
            model.CheckoutPaymentAmount = paymentAmount;
            model.CheckoutPaymentMethod = "Cash";
            model.CheckoutPaymentReference = null;

            ModelState.Remove(nameof(model.CheckoutPaymentAmount));
            ModelState.Remove(nameof(model.CheckoutPaymentMethod));
            ModelState.Remove(nameof(model.CheckoutPaymentReference));

            if (!model.CheckoutCashTenderedAmount.HasValue ||
                model.CheckoutCashTenderedAmount.Value < paymentAmount)
            {
                ModelState.AddModelError(
                    nameof(model.CheckoutCashTenderedAmount),
                    $"Cash received must be at least the full Walk-in amount ({paymentAmount:N2}).");
            }

            return;
        }

        if (paymentAmount <= 0m)
        {
            model.CheckoutPaymentAmount = 0m;
            model.CheckoutPaymentMethod = null;
            model.CheckoutPaymentReference = null;
            model.CheckoutCashTenderedAmount = null;
            return;
        }

        if (!WalkInCheckoutRules.IsValidPaymentMethod(customer, model.CheckoutPaymentMethod))
        {
            ModelState.AddModelError(nameof(model.CheckoutPaymentMethod),
                customer.IsWalkIn
                    ? "Walk-in sales are cash-only and must be paid in full at the counter."
                    : "Select a valid checkout payment method.");
            return;
        }

        model.CheckoutPaymentAmount = paymentAmount;
        model.CheckoutPaymentReference = string.IsNullOrWhiteSpace(model.CheckoutPaymentReference)
            ? null
            : model.CheckoutPaymentReference.Trim();

        if (model.CheckoutPaymentMethod == "Cash")
        {
            if (!model.CheckoutCashTenderedAmount.HasValue ||
                model.CheckoutCashTenderedAmount.Value < paymentAmount)
                ModelState.AddModelError(nameof(model.CheckoutCashTenderedAmount),
                    "Cash received must be at least the checkout payment amount.");
        }
        else
        {
            model.CheckoutCashTenderedAmount = null;
            if (string.IsNullOrWhiteSpace(model.CheckoutPaymentReference))
                ModelState.AddModelError(nameof(model.CheckoutPaymentReference),
                    "A bank-transfer or cheque reference is required.");
        }

        if (model.CheckoutPaymentReference?.Length > 200)
            ModelState.AddModelError(nameof(model.CheckoutPaymentReference),
                "Payment reference cannot exceed 200 characters.");
    }

    private async Task<Dictionary<long, decimal>> GetCurrentUnitCostsAsync(
        long warehouseId,
        IReadOnlyCollection<SaleLine> lines)
    {
        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);
        var balances = await _db.ProductStockBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);

        return products.ToDictionary(
            pair => pair.Key,
            pair =>
            {
                if (balances.TryGetValue(pair.Key, out var balance) && balance.Quantity > 0m)
                    return Money(balance.InventoryValue / balance.Quantity);
                return Money(pair.Value.DefaultPurchaseUnitCost);
            });
    }

    private void ValidateSaleLines(SaleEntryViewModel model)
    {
        if (model.Lines.Count == 0)
        {
            ModelState.AddModelError(nameof(model.Lines), "Add at least one sale item.");
            return;
        }

        if (model.Lines.Any(x => x.Quantity <= 0 || x.Quantity > ValidationRules.MaxDecimalValue))
            ModelState.AddModelError(nameof(model.Lines), "Quantities must be greater than zero and within allowed limits.");

        if (model.Lines.Any(x => x.DiscountAmount < 0 || x.DiscountAmount > ValidationRules.MaxDecimalValue))
            ModelState.AddModelError(nameof(model.Lines), "Line discounts cannot be negative or exceed allowed limits.");

        if (model.Lines.Where(x => x.ProductId > 0).GroupBy(x => x.ProductId).Any(g => g.Count() > 1))
            ModelState.AddModelError(nameof(model.Lines), "Each product can only appear once in a sale. Combine quantities on one line.");
    }

    private void ValidateSelectedProducts(SaleEntryViewModel model, IReadOnlyDictionary<long, Product> products)
    {
        foreach (var line in model.Lines)
        {
            if (!products.TryGetValue(line.ProductId, out var product))
            {
                ModelState.AddModelError(nameof(model.Lines), $"Product {line.ProductId} is not active or does not exist.");
                continue;
            }

            if (!ValidationRules.HasValidScale(line.Quantity, product.QuantityScale))
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    product.QuantityScale == 0
                        ? $"Quantity for {product.Name} must be a whole number ({product.BaseUnit})."
                        : $"Quantity for {product.Name} allows at most {product.QuantityScale} decimal place(s).");
            }
            else if (!ValidationRules.HasValidIncrement(line.Quantity, product.QuantityIncrement))
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    $"Quantity for {product.Name} must be a multiple of {product.QuantityIncrement:0.####} {product.BaseUnit}.");
            }
        }
    }

    private async Task ValidateAvailableStockAsync(
        SaleEntryViewModel model,
        long warehouseId,
        IReadOnlyDictionary<long, Product> products)
    {
        var productIds = model.Lines
            .Where(x => x.ProductId > 0 && x.Quantity > 0 && products.ContainsKey(x.ProductId))
            .Select(x => x.ProductId)
            .Distinct()
            .ToArray();

        if (productIds.Length == 0)
            return;

        var today = BangladeshTime.Today;
        var productBatches = await _db.ProductBatches.AsNoTracking()
            .Where(batch => batch.WarehouseId == warehouseId &&
                            productIds.Contains(batch.ProductId))
            .Select(batch => new
            {
                batch.ProductBatchId,
                batch.ProductId,
                batch.ExpiryDate
            })
            .ToListAsync();

        // Keep draft validation identical to the final allocator: dated and
        // non-expired batches are eligible; a no-expiry batch is eligible only
        // for products that do not track expiry.
        var eligibleBatchIds = productBatches
            .Where(batch =>
                batch.ExpiryDate.HasValue
                    ? batch.ExpiryDate.Value.Date >= today
                    : !products[batch.ProductId].ExpiryTracked)
            .Select(batch => batch.ProductBatchId)
            .ToArray();

        var batchAvailableByProduct = eligibleBatchIds.Length == 0
            ? new Dictionary<long, decimal>()
            : await _db.StockBalances.AsNoTracking()
                .Where(balance => eligibleBatchIds.Contains(balance.ProductBatchId) &&
                                  balance.Bucket == "Available" &&
                                  balance.Quantity > 0m)
                .GroupBy(balance => balance.ProductId)
                .Select(group => new
                {
                    ProductId = group.Key,
                    Available = group.Sum(x => x.Quantity)
                })
                .ToDictionaryAsync(x => x.ProductId, x => x.Available);

        var productBalances = await _db.ProductStockBalances.AsNoTracking()
            .Where(x => x.WarehouseId == warehouseId && productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity);

        foreach (var group in model.Lines
            .Where(x => x.ProductId > 0 && x.Quantity > 0 && products.ContainsKey(x.ProductId))
            .GroupBy(x => x.ProductId))
        {
            var product = products[group.Key];
            var requestedQty = group.Sum(x => x.Quantity);
            var batchAvail = batchAvailableByProduct.GetValueOrDefault(group.Key, 0m);
            var totalAvail = productBalances.GetValueOrDefault(group.Key, 0m);
            var available = Math.Min(batchAvail, totalAvail);

            if (requestedQty > available)
            {
                ModelState.AddModelError(
                    nameof(model.Lines),
                    $"Insufficient Available stock for {product.Name}. Requested: {requestedQty:N2} {product.BaseUnit}, available (non-expired): {available:N2} {product.BaseUnit}.");
            }
        }
    }

    // Never trust the unit price posted by the browser. Refresh it from the
    // current product record and validate discounts against that server value.
    private void ApplyServerPricesAndValidate(
        SaleEntryViewModel model,
        IReadOnlyDictionary<long, Product> products)
    {
        foreach (var line in model.Lines)
        {
            if (!products.TryGetValue(line.ProductId, out var product))
                continue;

            if (product.SellingUnitPrice < 0)
            {
                ModelState.AddModelError(nameof(model.Lines), $"Product {product.Name} has an invalid selling price.");
                continue;
            }

            line.UnitPrice = product.SellingUnitPrice;

            if (line.DiscountAmount > line.Quantity * product.SellingUnitPrice)
                ModelState.AddModelError(nameof(model.Lines), $"The discount for {product.Name} cannot exceed the line amount.");
        }
    }

    private static decimal CalculateTotal(
        SaleEntryViewModel model,
        IReadOnlyDictionary<long, Product> products)
    {
        return model.Lines
            .Where(line => line.ProductId > 0 && products.ContainsKey(line.ProductId))
            .Sum(line =>
            {
                var gross = Money(line.Quantity * products[line.ProductId].SellingUnitPrice);
                var discount = Money(line.DiscountAmount);
                return Money(gross - discount);
            });
    }

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private async Task<List<Warehouse>> GetAccessibleWarehousesAsync()
    {
        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return warehouses;

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new List<Warehouse>();

        var assignedIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(userId)).ToHashSet();
        return warehouses.Where(x => assignedIds.Contains(x.WarehouseId)).ToList();
    }

    private async Task<long> GetDefaultWarehouseIdAsync(List<Warehouse> warehouses)
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var primary = (await _warehouseFacade.GetAssignmentsForUserAsync(userId))
                .FirstOrDefault(x => x.IsPrimary && warehouses.Any(w => w.WarehouseId == x.WarehouseId));
            if (primary != null)
                return primary.WarehouseId;
        }

        return warehouses.FirstOrDefault()?.WarehouseId ?? 0;
    }

    private async Task LoadSaleFormData()
    {
        ViewBag.Warehouses = await GetAccessibleWarehousesAsync();
        var customerRoleUserIds = (await _userManager.GetUsersInRoleAsync("Customer"))
            .Select(x => x.Id)
            .ToHashSet();
        ViewBag.Customers = (await _customerFacade.GetCustomersAsync())
            .Where(x => x.IsActive && CustomerDirectoryRules.ShouldInclude(x, customerRoleUserIds))
            .OrderByDescending(x => x.IsWalkIn)
            .ThenBy(x => x.Name)
            .ToList();
        ViewBag.Products = (await _productFacade.GetProductsAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
    }

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;

    private async Task ReplaceSaleLines(long documentId, SaleEntryViewModel model, IReadOnlyDictionary<long, Product> products)
    {
        short number = 1;
        foreach (var line in model.Lines)
        {
            var product = products[line.ProductId];
            var documentLine = new DocumentLine
            {
                DocumentId = documentId,
                LineNumber = number++,
                ProductId = product.ProductId
            };
            await _documentLineFacade.AddDocumentLineAsync(documentLine);

            var serverUnitPrice = product.SellingUnitPrice;
            var gross = Money(line.Quantity * serverUnitPrice);
            var discount = Money(line.DiscountAmount);
            var net = Money(gross - discount);

            var saleLine = new SaleLine
            {
                LineId = documentLine.LineId,
                DocumentId = documentId,
                ProductId = product.ProductId,
                ProductNameSnapshot = product.Name,
                UnitSnapshot = product.BaseUnit,
                Quantity = line.Quantity,
                UnitPrice = serverUnitPrice,
                GrossAmount = gross,
                ExplicitDiscountAmount = discount,
                InvoiceDiscountAllocation = 0m,
                NetAmount = net,
                WacAtPosting = 0m,
                CogsValue = 0m
            };
            await _saleLineFacade.AddSaleLineAsync(saleLine);
        }
    }

    private async Task DeleteSaleLines(long documentId)
    {
        var lines = (await _saleLineFacade.GetSaleLinesAsync())
            .Where(x => x.DocumentId == documentId)
            .ToList();
        foreach (var line in lines)
            await _saleLineFacade.DeleteSaleLineAsync(line.LineId);

        var documentLines = (await _documentLineFacade.GetDocumentLinesAsync())
            .Where(x => x.DocumentId == documentId)
            .ToList();
        foreach (var line in documentLines)
            await _documentLineFacade.DeleteDocumentLineAsync(line.LineId);
    }
}
