using System.Globalization;
using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Options;
using AIMS.Web.Ui.Services;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff")]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("GatewayPayments")]
public class PaymentController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IPaymentFacade _paymentFacade;
    private readonly ICustomerFacade _customerFacade;
    private readonly ISupplierFacade _supplierFacade;
    private readonly IWarehouseFacade _warehouseFacade;
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly ISslCommerzService _sslCommerz;
    private readonly SslCommerzOptions _sslOptions;
    private readonly ILogger<PaymentController> _logger;
    private readonly CustomerPaymentPostingService _customerPaymentPostingService;
    private readonly SslCommerzReconciliationService _reconciliationService;
    private readonly ManualPaymentPostingService _manualPaymentPostingService;
    private readonly PaymentReversalService _paymentReversalService;
    private readonly CustomerCheckoutReservationService _checkoutReservations;

    public PaymentController(
        ApplicationDbContext db,
        IPaymentFacade paymentFacade,
        ICustomerFacade customerFacade,
        ISupplierFacade supplierFacade,
        IWarehouseFacade warehouseFacade,
        IBusinessSettingsFacade settingsFacade,
        ISslCommerzService sslCommerz,
        IOptions<SslCommerzOptions> sslOptions,
        ILogger<PaymentController> logger,
        CustomerPaymentPostingService customerPaymentPostingService,
        SslCommerzReconciliationService reconciliationService,
        ManualPaymentPostingService manualPaymentPostingService,
        PaymentReversalService paymentReversalService,
        CustomerCheckoutReservationService checkoutReservations)
    {
        _db = db;
        _paymentFacade = paymentFacade;
        _customerFacade = customerFacade;
        _supplierFacade = supplierFacade;
        _warehouseFacade = warehouseFacade;
        _settingsFacade = settingsFacade;
        _sslCommerz = sslCommerz;
        _sslOptions = sslOptions.Value;
        _logger = logger;
        _customerPaymentPostingService = customerPaymentPostingService;
        _reconciliationService = reconciliationService;
        _manualPaymentPostingService = manualPaymentPostingService;
        _paymentReversalService = paymentReversalService;
        _checkoutReservations = checkoutReservations;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        var payments = await _db.Payments.AsNoTracking()
            .OrderByDescending(x => x.DocumentId)
            .ToListAsync();
        var docIds = payments.Select(x => x.DocumentId).ToArray();
        var docs = await _db.Documents.AsNoTracking()
            .Where(x => docIds.Contains(x.DocumentId))
            .ToDictionaryAsync(x => x.DocumentId);

        var latestEvents = (await _db.PaymentSettlementEvents.AsNoTracking()
            .Where(x => docIds.Contains(x.PaymentId))
            .ToListAsync())
            .GroupBy(x => x.PaymentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.EventNo).First().SettlementStatus);

        var customers = (await _customerFacade.GetCustomersAsync())
            .ToDictionary(x => x.CustomerId, x => x.Name);
        var suppliers = (await _supplierFacade.GetSuppliersAsync())
            .ToDictionary(x => x.SupplierId, x => x.Name);

        var rows = new List<PaymentRowViewModel>();
        foreach (var payment in payments)
        {
            if (!docs.TryGetValue(payment.DocumentId, out var doc))
                continue;

            var counterparty = payment.CustomerId.HasValue
                ? customers.GetValueOrDefault(payment.CustomerId.Value, $"Customer #{payment.CustomerId}")
                : payment.SupplierId.HasValue
                    ? suppliers.GetValueOrDefault(payment.SupplierId.Value, $"Supplier #{payment.SupplierId}")
                    : "General";

            var latestStatus = latestEvents.GetValueOrDefault(payment.DocumentId, doc.Status);
            rows.Add(new PaymentRowViewModel
            {
                Payment = payment,
                Document = doc,
                CounterpartyName = counterparty,
                LatestStatus = latestStatus
            });
        }

        if (User.IsInRole("Sales Staff"))
        {
            var actor = CurrentUserId();
            if (actor == Guid.Empty)
                return Forbid();

            rows = rows.Where(row =>
                row.Payment.PaymentKind == "CustomerReceipt" &&
                row.Payment.CustomerId.HasValue &&
                row.Document.CreatedByUserId == actor).ToList();
        }
        else if (User.IsInRole("Manager"))
        {
            var actor = CurrentUserId();
            if (actor == Guid.Empty)
                return Forbid();
            var allowedWarehouseIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
            var scopedRows = new List<PaymentRowViewModel>();
            foreach (var row in rows)
            {
                if (await CanManagerViewPaymentAsync(row.Payment, row.Document, allowedWarehouseIds))
                    scopedRows.Add(row);
            }
            rows = scopedRows;
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rows = rows.Where(r =>
                r.CounterpartyName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (r.Payment.ExternalReference ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (r.Document.DocumentNo ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.Payment.Method.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            rows = rows.Where(r => r.LatestStatus.Equals(status, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        var currency = string.IsNullOrWhiteSpace(settings?.CurrencyCode) ? "BDT" : settings.CurrencyCode;

        var totalPayments = rows.Count;
        var allPaid = rows.Where(r =>
            r.LatestStatus.Equals("Paid", StringComparison.OrdinalIgnoreCase) ||
            r.LatestStatus.Equals("Validated", StringComparison.OrdinalIgnoreCase)).ToList();
        const int pageSize = 15;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalPayments / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        var pageRows = rows.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalPayments,
            Controller = "Payment",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = status ?? "All"
            }
        };

        return View(new PaymentIndexViewModel
        {
            Rows = pageRows,
            Search = search ?? string.Empty,
            SelectedStatus = status ?? "All",
            TotalPayments = totalPayments,
            PaidPayments = allPaid.Count,
            PendingPayments = rows.Count(r =>
                r.LatestStatus.Equals("Initiated", StringComparison.OrdinalIgnoreCase) ||
                r.LatestStatus.Equals("Pending", StringComparison.OrdinalIgnoreCase)),
            PaidAmountTotal = allPaid.Sum(r => r.Payment.Amount),
            CurrencyCode = currency,
            GatewayConfigured = _sslCommerz.IsConfigured,
            IsSandbox = _sslOptions.IsSandbox
        });
    }

    [HttpGet]
    public async Task<IActionResult> Create(long? saleId, long? purchaseOrderId)
    {
        if (purchaseOrderId.HasValue)
        {
            if (!(User.IsInRole("Owner") || User.IsInRole("Manager")))
                return Forbid();

            var purchaseOrder = await _db.PurchaseOrders.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == purchaseOrderId.Value);
            if (purchaseOrder == null)
                return NotFound();

            // Supplier disbursements are recorded and allocated internally; they
            // are not initiated as SSLCommerz hosted customer checkouts.
            return RedirectToAction(nameof(RecordSupplierPayment), new { supplierId = purchaseOrder.SupplierId });
        }

        // Every hosted staff payment must settle a specific posted invoice.
        // General counter/opening receipts use their dedicated manual posting workflows.
        if (!saleId.HasValue)
            return RedirectToAction("Index", "Sales");

        var model = new InitiatePaymentViewModel
        {
            PaymentKind = "CustomerReceipt",
            GatewayConfigured = _sslCommerz.IsConfigured,
            IsSandbox = _sslOptions.IsSandbox
        };

        if (saleId.HasValue)
        {
            var sale = await _db.Sales.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == saleId.Value);
            if (sale == null)
                return NotFound();

            var saleDocument = await _db.Documents.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == sale.DocumentId);
            if (saleDocument == null)
                return NotFound();
            if (saleDocument.Status != "Posted")
                return BadRequest("Online payment is available only for posted invoices.");
            if (User.IsInRole("Sales Staff") && saleDocument.CreatedByUserId != CurrentUserId())
                return Forbid();

            if (User.IsInRole("Manager"))
            {
                var actor = CurrentUserId();
                var allowed = actor == Guid.Empty
                    ? new HashSet<long>()
                    : (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
                if (!allowed.Contains(sale.WarehouseId))
                    return Forbid();
            }

            var customer = await _customerFacade.GetCustomerByIdAsync(sale.CustomerId);
            var due = await _manualPaymentPostingService.GetCustomerInvoiceDueAsync(sale.DocumentId);
            if (due <= 0m)
                return Conflict("This invoice has no outstanding balance.");
            if (due < 10m)
                return BadRequest("SSLCommerz requires a minimum payment of BDT 10.00. Use a manual receipt for smaller balances.");

            model.SaleId = sale.DocumentId;
            model.CustomerId = sale.CustomerId;
            model.Amount = Math.Min(due, 500000m);
            model.ProductName = $"SmartStock invoice {saleDocument.DocumentNo ?? sale.DocumentId.ToString()}";
            model.PayerName = customer?.Name ?? sale.CustomerNameSnapshot;
            model.PayerEmail = customer?.Email ?? string.Empty;
            model.PayerPhone = customer?.Phone ?? string.Empty;
            model.PayerAddress = customer?.Address;
        }

        await LoadFormOptionsAsync();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(InitiatePaymentViewModel model)
    {
        model.GatewayConfigured = _sslCommerz.IsConfigured;
        model.IsSandbox = _sslOptions.IsSandbox;

        if (model.PaymentKind != "CustomerReceipt")
            return Forbid();

        // Sales Staff may record a receipt only against a sale they created.
        // General customer-ledger receipts remain an Owner/Manager operation.
        if (User.IsInRole("Sales Staff") &&
            (model.PaymentKind != "CustomerReceipt" || !model.SaleId.HasValue))
            return Forbid();

        if (!model.SaleId.HasValue)
            return Forbid();

        if (model.PaymentKind == "CustomerReceipt" && model.SaleId.HasValue)
        {
            var sale = await _db.Sales.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == model.SaleId.Value);
            var saleDocument = sale == null ? null : await _db.Documents.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == sale.DocumentId);
            if (sale == null || saleDocument == null || saleDocument.Status != "Posted" ||
                sale.CustomerId != model.CustomerId)
                return Forbid();
            if (User.IsInRole("Sales Staff") && saleDocument.CreatedByUserId != CurrentUserId())
                return Forbid();
            if (User.IsInRole("Manager"))
            {
                var actor = CurrentUserId();
                var assigned = actor == Guid.Empty
                    ? new HashSet<long>()
                    : (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
                if (!assigned.Contains(sale.WarehouseId))
                    return Forbid();
            }

            // Never trust a posted form amount. Derive the current invoice due on the server.
            var due = await _manualPaymentPostingService.GetCustomerInvoiceDueAsync(sale.DocumentId);
            if (due <= 0m)
                return Conflict("This invoice has no outstanding balance.");
            if (model.Amount > due || due > 500000m && model.Amount > 500000m)
                ModelState.AddModelError(nameof(model.Amount), $"Payment cannot exceed the current invoice due of BDT {due:N2}.");
            if (model.Amount > 500000m)
                ModelState.AddModelError(nameof(model.Amount), "SSLCommerz supports a maximum payment of BDT 500,000.00 per transaction.");

            var customer = await _customerFacade.GetCustomerByIdAsync(sale.CustomerId);
            if (customer == null)
                return Forbid();
            // The customer and transaction description are authoritative invoice data.
            model.CustomerId = sale.CustomerId;
            model.PayerName = customer.Name;
            model.PayerEmail = customer.Email ?? string.Empty;
            model.PayerPhone = customer.Phone ?? string.Empty;
            model.PayerAddress = customer.Address;
            model.ProductName = $"SmartStock invoice {saleDocument.DocumentNo ?? sale.DocumentId.ToString()}";
        }

        if (!ValidationRules.IsValidEmail(model.PayerEmail))
            ModelState.AddModelError(nameof(model.PayerEmail), ValidationRules.EmailErrorMessage);

        if (!ValidationRules.IsValidPhone(model.PayerPhone))
            ModelState.AddModelError(nameof(model.PayerPhone), ValidationRules.PhoneErrorMessage);

        if (model.Amount < 10m || model.Amount > 500000m)
            ModelState.AddModelError(nameof(model.Amount), "SSLCommerz amounts must be between 10.00 and 500,000.00 BDT.");

        if (model.PaymentKind == "CustomerReceipt" && model.CustomerId.HasValue)
        {
            var customer = await _customerFacade.GetCustomerByIdAsync(model.CustomerId.Value);
            if (customer == null)
                ModelState.AddModelError(nameof(model.CustomerId), "Select an existing customer. Archived customers may settle existing dues.");
        }
        if (!_sslCommerz.IsConfigured)
        {
            ModelState.AddModelError(
                string.Empty,
                "SSLCommerz is not configured yet. Set SslCommerz:StoreId and SslCommerz:StorePassword in appsettings.json (or user secrets).");
        }

        if (!ModelState.IsValid)
        {
            await LoadFormOptionsAsync();
            return View(model);
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var currency = "BDT";
        var tranId = $"SS{Guid.NewGuid():N}"[..30];

        // Save the attempt before hosted checkout. The gateway can return an IPN
        // almost immediately after initiation, so callbacks must always find a row.
        var doc = new Document
        {
            DocumentKind = "Payment",
            DocumentNo = tranId,
            Status = "Pending",
            CurrentVersionNo = 1,
            CurrencyCode = currency,
            CreatedByUserId = userId,
            CreatedUtc = DateTime.UtcNow
        };
        _db.Documents.Add(doc);
        await _db.SaveChangesAsync();

        var payment = new Payment
        {
            DocumentId = doc.DocumentId,
            PaymentKind = "CustomerReceipt",
            CustomerId = model.CustomerId,
            SupplierId = null,
            PurchaseOrderId = null,
            AppliedToSaleId = model.SaleId,
            Amount = decimal.Round(model.Amount, 2, MidpointRounding.AwayFromZero),
            Method = "SSLCommerz",
            ExternalReference = tranId
        };
        _db.Payments.Add(payment);
        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
        {
            PaymentId = doc.DocumentId,
            EventNo = 1,
            SettlementStatus = "Initiated",
            ExternalReference = tranId,
            RecordedByUserId = userId,
            RecordedUtc = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var callbackBase = $"{Request.Scheme}://{Request.Host}";
        var initResult = await _sslCommerz.InitiatePaymentAsync(new SslCommerzInitRequest
        {
            TransactionId = tranId,
            TotalAmount = payment.Amount,
            Currency = currency,
            SuccessUrl = $"{callbackBase}{Url.Action(nameof(Success))}",
            FailUrl = $"{callbackBase}{Url.Action(nameof(Fail))}",
            CancelUrl = $"{callbackBase}{Url.Action(nameof(Cancel))}",
            IpnUrl = $"{callbackBase}{Url.Action(nameof(Ipn))}",
            CustomerName = model.PayerName.Trim(),
            CustomerEmail = model.PayerEmail.Trim(),
            CustomerPhone = model.PayerPhone.Trim(),
            CustomerAddress = string.IsNullOrWhiteSpace(model.PayerAddress) ? "N/A" : model.PayerAddress.Trim(),
            ProductName = string.IsNullOrWhiteSpace(model.ProductName) ? "SmartStock Payment" : model.ProductName.Trim(),
            ValueA = model.SaleId?.ToString(CultureInfo.InvariantCulture)
        });

        if (!initResult.Succeeded || string.IsNullOrWhiteSpace(initResult.GatewayPageUrl))
        {
            doc.Status = "Failed";
            await AppendSettlementEventAsync(doc, payment, "GatewayInitFailed", tranId,
                initResult.FailedReason ?? "SSLCommerz did not return a hosted checkout URL.");
            await _db.SaveChangesAsync();
            ModelState.AddModelError(string.Empty, initResult.FailedReason ?? "Failed to initiate SSLCommerz payment session.");
            await LoadFormOptionsAsync();
            return View(model);
        }

        var initialEvent = await _db.PaymentSettlementEvents.SingleAsync(x =>
            x.PaymentId == doc.DocumentId && x.EventNo == 1);
        initialEvent.EvidenceReference = initResult.SessionKey;
        await _db.SaveChangesAsync();
        return Redirect(initResult.GatewayPageUrl);
    }

    [HttpGet]
    public async Task<IActionResult> RecordCustomerReceipt(long? saleId)
    {
        var model = new ManualPaymentEntryViewModel
        {
            SaleId = saleId,
            PaymentDate = BangladeshTime.Today
        };
        await LoadCustomerReceiptSourcesAsync(model.SaleId);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordCustomerReceipt(ManualPaymentEntryViewModel model)
    {
        if (!model.SaleId.HasValue)
            ModelState.AddModelError(nameof(model.SaleId), "Select a posted customer invoice.");

        if (User.IsInRole("Sales Staff") && !model.SaleId.HasValue)
            return Forbid();

        if (model.SaleId.HasValue)
        {
            var sale = await _db.Sales.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == model.SaleId.Value);
            var document = sale == null ? null : await _db.Documents.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == sale.DocumentId);
            if (sale == null || document == null || document.Status != "Posted")
                return NotFound();
            if (User.IsInRole("Sales Staff") && document.CreatedByUserId != CurrentUserId())
                return Forbid();

            if (User.IsInRole("Manager"))
            {
                var managerId = CurrentUserId();
                if (managerId == Guid.Empty ||
                    !(await _warehouseFacade.GetAssignedWarehouseIdsAsync(managerId)).Contains(sale.WarehouseId))
                    return Forbid();
            }
        }

        if (model.Method != "Cash")
            model.CashTenderedAmount = null;
        else if (!model.CashTenderedAmount.HasValue || model.CashTenderedAmount.Value < model.Amount)
            ModelState.AddModelError(nameof(model.CashTenderedAmount), "Cash tendered must be at least the receipt amount.");

        if (!ModelState.IsValid)
        {
            await LoadCustomerReceiptSourcesAsync(model.SaleId);
            return View(model);
        }

        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        var result = await _manualPaymentPostingService.PostCustomerReceiptAsync(
            model.SaleId!.Value, model.Amount, model.Method, model.PaymentDate,
            model.Reference, model.CashTenderedAmount, actor, model.RequestKey);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            await LoadCustomerReceiptSourcesAsync(model.SaleId);
            return View(model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id = result.PaymentDocumentId });
    }

    [Authorize(Roles = "Owner")]
    [HttpGet]
    public async Task<IActionResult> RecordCustomerOpeningReceipt(long? customerId)
    {
        var model = new ManualPaymentEntryViewModel
        {
            CustomerId = customerId,
            PaymentDate = BangladeshTime.Today
        };
        await LoadCustomerOpeningReceiptSourcesAsync(model.CustomerId);
        return View(model);
    }

    [Authorize(Roles = "Owner")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordCustomerOpeningReceipt(ManualPaymentEntryViewModel model)
    {
        if (!model.CustomerId.HasValue)
            ModelState.AddModelError(nameof(model.CustomerId), "Select a customer with an approved opening balance.");

        if (model.Method != "Cash")
            model.CashTenderedAmount = null;
        else if (!model.CashTenderedAmount.HasValue || model.CashTenderedAmount.Value < model.Amount)
            ModelState.AddModelError(nameof(model.CashTenderedAmount), "Cash tendered must be at least the receipt amount.");

        if (!ModelState.IsValid)
        {
            await LoadCustomerOpeningReceiptSourcesAsync(model.CustomerId);
            return View(model);
        }

        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        var result = await _manualPaymentPostingService.PostCustomerOpeningReceiptAsync(
            model.CustomerId!.Value, model.Amount, model.Method, model.PaymentDate,
            model.Reference, model.CashTenderedAmount, actor, model.RequestKey);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            await LoadCustomerOpeningReceiptSourcesAsync(model.CustomerId);
            return View(model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id = result.PaymentDocumentId });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet]
    public async Task<IActionResult> RecordSupplierPayment(long? supplierId)
    {
        var model = new ManualPaymentEntryViewModel
        {
            SupplierId = supplierId,
            PaymentDate = BangladeshTime.Today
        };
        await LoadSupplierPaymentSourcesAsync(model.SupplierId);
        return View(model);
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordSupplierPayment(ManualPaymentEntryViewModel model)
    {
        if (!model.SupplierId.HasValue)
            ModelState.AddModelError(nameof(model.SupplierId), "Select a supplier with an outstanding payable.");

        if (!ModelState.IsValid)
        {
            await LoadSupplierPaymentSourcesAsync(model.SupplierId);
            return View(model);
        }

        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        var warehouseScope = await GetSupplierPaymentWarehouseIdsAsync();
        if (warehouseScope != null && warehouseScope.Count == 0)
            return Forbid();

        var result = await _manualPaymentPostingService.PostSupplierPaymentAsync(
            model.SupplierId!.Value, model.Amount, model.Method, model.PaymentDate,
            model.Reference, actor, model.RequestKey, warehouseScope);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            await LoadSupplierPaymentSourcesAsync(model.SupplierId);
            return View(model);
        }

        TempData["SuccessMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id = result.PaymentDocumentId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(long id)
    {
        var payment = await _paymentFacade.GetPaymentByIdAsync(id);
        var doc = await _db.Documents.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == id);
        if (payment == null || doc == null)
            return NotFound();

        if (User.IsInRole("Sales Staff") &&
            (payment.PaymentKind != "CustomerReceipt" || !payment.CustomerId.HasValue || doc.CreatedByUserId != CurrentUserId()))
            return Forbid();

        if (User.IsInRole("Manager"))
        {
            var actor = CurrentUserId();
            if (actor == Guid.Empty)
                return Forbid();
            var allowedWarehouseIds = (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
            if (!await CanManagerViewPaymentAsync(payment, doc, allowedWarehouseIds))
                return Forbid();
        }

        var events = await _db.PaymentSettlementEvents.AsNoTracking()
            .Where(x => x.PaymentId == id)
            .OrderBy(x => x.EventNo)
            .ToListAsync();

        string counterparty = "General";
        if (payment.CustomerId.HasValue)
            counterparty = (await _customerFacade.GetCustomerByIdAsync(payment.CustomerId.Value))?.Name ?? $"Customer #{payment.CustomerId}";
        else if (payment.SupplierId.HasValue)
            counterparty = (await _supplierFacade.GetSupplierByIdAsync(payment.SupplierId.Value))?.Name ?? $"Supplier #{payment.SupplierId}";

        var allocations = new List<PaymentAllocationRowViewModel>();
        var paymentPostingId = await _db.Postings.AsNoTracking()
            .Where(x => x.DocumentId == id && x.VersionNo == doc.CurrentVersionNo)
            .Select(x => (long?)x.PostingId)
            .SingleOrDefaultAsync();
        if (paymentPostingId.HasValue)
        {
            var isCustomerReceipt = payment.PaymentKind == "CustomerReceipt";
            var settlementEntry = await _db.AccountEntries.AsNoTracking().SingleOrDefaultAsync(x =>
                x.PostingId == paymentPostingId.Value &&
                x.EntryKind == payment.PaymentKind &&
                x.Side == (isCustomerReceipt ? "Credit" : "Debit"));
            if (settlementEntry != null && isCustomerReceipt)
            {
                allocations = await (
                    from allocation in _db.AccountAllocations.AsNoTracking()
                    join sourceEntry in _db.AccountEntries.AsNoTracking()
                        on allocation.DebitEntryId equals sourceEntry.AccountEntryId
                    join sourcePosting in _db.Postings.AsNoTracking()
                        on sourceEntry.PostingId equals sourcePosting.PostingId
                    join sourceDocument in _db.Documents.AsNoTracking()
                        on sourcePosting.DocumentId equals sourceDocument.DocumentId
                    where allocation.CreditEntryId == settlementEntry.AccountEntryId
                    orderby sourcePosting.PostedUtc
                    select new PaymentAllocationRowViewModel
                    {
                        SourceDocumentId = sourceDocument.DocumentId,
                        SourceDocumentNo = sourceDocument.DocumentNo ?? $"DOC-{sourceDocument.DocumentId}",
                        SourceDocumentKind = sourceDocument.DocumentKind,
                        Amount = allocation.Amount,
                        PostedUtc = sourcePosting.PostedUtc,
                        AllocationKind = allocation.AllocationKind,
                        IsReversed = _db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == allocation.AllocationId)
                    }).ToListAsync();
            }
            else if (settlementEntry != null && payment.PaymentKind == "SupplierPayment")
            {
                allocations = await (
                    from allocation in _db.AccountAllocations.AsNoTracking()
                    join sourceEntry in _db.AccountEntries.AsNoTracking()
                        on allocation.CreditEntryId equals sourceEntry.AccountEntryId
                    join sourcePosting in _db.Postings.AsNoTracking()
                        on sourceEntry.PostingId equals sourcePosting.PostingId
                    join sourceDocument in _db.Documents.AsNoTracking()
                        on sourcePosting.DocumentId equals sourceDocument.DocumentId
                    where allocation.DebitEntryId == settlementEntry.AccountEntryId
                    orderby sourcePosting.PostedUtc
                    select new PaymentAllocationRowViewModel
                    {
                        SourceDocumentId = sourceDocument.DocumentId,
                        SourceDocumentNo = sourceDocument.DocumentNo ?? $"DOC-{sourceDocument.DocumentId}",
                        SourceDocumentKind = sourceDocument.DocumentKind,
                        Amount = allocation.Amount,
                        PostedUtc = sourcePosting.PostedUtc,
                        AllocationKind = allocation.AllocationKind,
                        IsReversed = _db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == allocation.AllocationId)
                    }).ToListAsync();
            }
        }

        var reversal = await _db.PaymentReversals.AsNoTracking()
            .SingleOrDefaultAsync(x => x.OriginalPaymentId == id);
        var reversalDocument = reversal == null
            ? null
            : await _db.Documents.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == reversal.DocumentId);

        return View(new PaymentDetailsViewModel
        {
            Payment = payment,
            Document = doc,
            CounterpartyName = counterparty,
            Events = events,
            Allocations = allocations,
            Reversal = reversal,
            ReversalDocument = reversalDocument
        });
    }

    [Authorize(Roles = "Owner")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReversePayment(long id, string reason)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();

        var result = await _paymentReversalService.ReverseAsync(id, actor, reason);
        TempData[result.Succeeded ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [HttpPost]
    public async Task<IActionResult> Success()
    {
        var tranId = Request.Form["tran_id"].ToString();
        var valId = Request.Form["val_id"].ToString();

        if (string.IsNullOrWhiteSpace(tranId))
        {
            return View("Result", new PaymentResultViewModel
            {
                Succeeded = false,
                Status = "Invalid",
                Title = "Invalid Payment Callback",
                Message = "Missing transaction ID from SSLCommerz."
            });
        }

        var payment = await _db.Payments.SingleOrDefaultAsync(x => x.ExternalReference == tranId);
        var doc = payment == null ? null : await _db.Documents.SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);
        if (payment == null || doc == null)
        {
            return View("Result", new PaymentResultViewModel
            {
                Succeeded = false,
                Status = "NotFound",
                Title = "Payment Not Found",
                Message = $"No payment record matched transaction {tranId}.",
                TransactionId = tranId
            });
        }

        var isCustomerPortalPayment = await IsCustomerPortalPaymentAsync(payment, doc);
        var isGuestCheckout = await IsGuestCheckoutPaymentAsync(payment);
        var guestInvoiceNumber = isGuestCheckout
            ? await GetInvoiceNumberAsync(payment?.AppliedToSaleId)
            : null;

        var validation = await _sslCommerz.ValidatePaymentAsync(valId);
        var amountMatches = Math.Abs(validation.Amount - payment.Amount) <= 0.01m;
        var tranMatches = string.Equals(validation.TransactionId, tranId, StringComparison.OrdinalIgnoreCase);
        var currencyMatches = string.Equals(validation.Currency, doc.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(doc.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase);

        if (validation.IsValid && amountMatches && tranMatches && currencyMatches)
        {
            if (payment.PaymentKind == "CustomerReceipt")
            {
                var posted = await _customerPaymentPostingService.PostValidatedPaymentAsync(
                    payment.DocumentId, validation.Amount, validation.Currency, tranId,
                    validation.RiskLevel, validation.ValId ?? validation.BankTransactionId ?? validation.CardType);
                var invoiceNumberAfterPosting = isGuestCheckout
                    ? await GetInvoiceNumberAsync(payment.AppliedToSaleId)
                    : null;

                return View("Result", new PaymentResultViewModel
                {
                    Succeeded = posted.Succeeded && posted.Status == "Paid",
                    Status = posted.Status,
                    Title = posted.Status == "HeldForReview" ? "Payment Under Review" :
                            posted.Succeeded ? "Payment Successful" : "Payment Not Posted",
                    Message = posted.Message,
                    TransactionId = tranId,
                    Amount = payment.Amount,
                    Currency = doc.CurrencyCode,
                    PaymentDocumentId = doc.DocumentId,
                    SaleId = payment.AppliedToSaleId,
                    IsCustomerPortalPayment = isCustomerPortalPayment,
                    IsGuestCheckout = isGuestCheckout,
                    InvoiceNumber = invoiceNumberAfterPosting
                });
            }

            // Legacy supplier-payment attempts were incorrectly exposed through
            // hosted checkout. Keep verified callbacks out of the supplier ledger
            // until an Owner has reviewed and corrected the legacy transaction.
            await AppendSettlementEventAsync(doc, payment, "HeldForReview", validation.ValId,
                "Legacy supplier-payment gateway attempt requires manual reconciliation.");
            doc.Status = "HeldForReview";
            payment.ExternalEffectiveDate = BangladeshTime.Today;
            await _db.SaveChangesAsync();
            return View("Result", new PaymentResultViewModel
            {
                Succeeded = false,
                Status = "HeldForReview",
                Title = "Payment Held for Review",
                Message = "This legacy supplier gateway attempt was verified but was not treated as a supplier settlement. Contact the Owner for reconciliation.",
                TransactionId = tranId,
                Amount = payment.Amount,
                Currency = doc.CurrencyCode,
                PaymentDocumentId = doc.DocumentId,
                SaleId = payment.AppliedToSaleId,
                IsCustomerPortalPayment = isCustomerPortalPayment,
                IsGuestCheckout = isGuestCheckout,
                InvoiceNumber = guestInvoiceNumber
            });
        }

        var failureReason = validation.ErrorMessage ??
            (!amountMatches ? "Paid amount does not match expected amount." :
             !currencyMatches ? "Paid currency does not match the saved BDT payment attempt." :
             !tranMatches ? "Transaction ID does not match the saved attempt." : "Transaction validation failed.");

        var isCheckoutPayment = payment.AppliedToSaleId.HasValue &&
            await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value);

        if (isCheckoutPayment)
        {
            if (validation.IsValid &&
                !string.Equals(doc.Status, "Paid", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(doc.Status, "RefundDue", StringComparison.OrdinalIgnoreCase))
            {
                // A valid gateway transaction with a mismatched amount, currency,
                // or transaction reference may still represent captured funds.
                // Never issue stock automatically; hold for Owner review. The
                // reservation cleanup worker releases the stock after 30 minutes.
                await AppendSettlementEventAsync(doc, payment, "HeldForReview", valId,
                    $"SSLCommerz reported a valid transaction, but checkout validation did not match: {failureReason}");
                doc.Status = "HeldForReview";
                await _db.SaveChangesAsync();
            }
            else if (!validation.IsValid &&
                     (doc.Status == "Pending" || doc.Status == "Initiated"))
            {
                // Validation API failures can be transient. Keep the attempt
                // pending so the Transaction Query reconciliation worker can retry.
                await AppendSettlementEventAsync(doc, payment, "Pending", valId,
                    $"SSLCommerz validation could not confirm this attempt yet: {failureReason}");
                await _db.SaveChangesAsync();
            }
        }
        else if (doc.Status == "Pending" || doc.Status == "Initiated")
        {
            await AppendSettlementEventAsync(doc, payment, "ValidationFailed", valId, failureReason);
            doc.Status = "Failed";
            await _db.SaveChangesAsync();
        }

        var resultStatus = doc.Status;
        var resultTitle = resultStatus == "HeldForReview" ? "Payment Under Review" :
            resultStatus == "Pending" || resultStatus == "Initiated"
                ? "Payment Verification Pending"
                : resultStatus == "Paid" ? "Payment Successful" : "Payment Verification Failed";
        _logger.LogWarning("SSLCommerz validation failed for {TranId}: {Reason}", tranId, failureReason);
        return View("Result", new PaymentResultViewModel
        {
            Succeeded = resultStatus == "Paid",
            Status = resultStatus,
            Title = resultTitle,
            Message = resultStatus == "HeldForReview"
                ? $"Payment requires Owner review. No stock was issued. {failureReason}"
                : resultStatus == "Pending" || resultStatus == "Initiated"
                    ? $"Payment verification is still pending. SmartStock will retry gateway reconciliation. {failureReason}"
                    : failureReason,
            TransactionId = tranId,
            Amount = payment.Amount,
            Currency = doc.CurrencyCode,
            PaymentDocumentId = doc.DocumentId,
            SaleId = payment.AppliedToSaleId,
            IsCustomerPortalPayment = isCustomerPortalPayment,
            IsGuestCheckout = isGuestCheckout,
            InvoiceNumber = guestInvoiceNumber
        });
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [HttpPost]
    public async Task<IActionResult> Fail()
    {
        var tranId = Request.Form["tran_id"].ToString();
        var error = Request.Form["error"].ToString();

        var payment = string.IsNullOrWhiteSpace(tranId)
            ? null
            : await _db.Payments.SingleOrDefaultAsync(x => x.ExternalReference == tranId);
        var doc = payment == null ? null : await _db.Documents.SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);

        var isCustomerPortalPayment = await IsCustomerPortalPaymentAsync(payment, doc);
        var isGuestCheckout = await IsGuestCheckoutPaymentAsync(payment);
        var guestInvoiceNumber = isGuestCheckout
            ? await GetInvoiceNumberAsync(payment?.AppliedToSaleId)
            : null;

        if (payment != null && doc != null &&
            (doc.Status == "Pending" || doc.Status == "Initiated"))
        {
            var reason = string.IsNullOrWhiteSpace(error) ? "Payment failed at gateway." : error;
            if (payment.AppliedToSaleId.HasValue &&
                await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value))
            {
                await _checkoutReservations.ReleaseForSaleAsync(
                    payment.AppliedToSaleId.Value,
                    $"SSLCommerz checkout failed: {reason}",
                    "Failed");
                doc = await _db.Documents.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);
            }
            else
            {
                await AppendSettlementEventAsync(doc, payment, "Failed", tranId, reason);
                doc.Status = "Failed";
                await _db.SaveChangesAsync();
            }
        }

        return View("Result", new PaymentResultViewModel
        {
            Succeeded = false,
            Status = "Failed",
            Title = "Payment Failed",
            Message = string.IsNullOrWhiteSpace(error)
                ? "The payment could not be completed. Please try again."
                : error,
            TransactionId = tranId,
            Amount = payment?.Amount,
            Currency = doc?.CurrencyCode ?? "BDT",
            PaymentDocumentId = doc?.DocumentId,
            SaleId = payment?.AppliedToSaleId,
            IsCustomerPortalPayment = isCustomerPortalPayment,
            IsGuestCheckout = isGuestCheckout,
            InvoiceNumber = guestInvoiceNumber
        });
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [HttpPost]
    public async Task<IActionResult> Cancel()
    {
        var tranId = Request.Form["tran_id"].ToString();

        var payment = string.IsNullOrWhiteSpace(tranId)
            ? null
            : await _db.Payments.SingleOrDefaultAsync(x => x.ExternalReference == tranId);
        var doc = payment == null ? null : await _db.Documents.SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);

        var isCustomerPortalPayment = await IsCustomerPortalPaymentAsync(payment, doc);
        var isGuestCheckout = await IsGuestCheckoutPaymentAsync(payment);
        var guestInvoiceNumber = isGuestCheckout
            ? await GetInvoiceNumberAsync(payment?.AppliedToSaleId)
            : null;

        if (payment != null && doc != null &&
            (doc.Status == "Pending" || doc.Status == "Initiated"))
        {
            if (payment.AppliedToSaleId.HasValue &&
                await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value))
            {
                await _checkoutReservations.ReleaseForSaleAsync(
                    payment.AppliedToSaleId.Value,
                    "Customer cancelled SSLCommerz checkout; reserved stock was released.",
                    "Cancelled");
                doc = await _db.Documents.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);
            }
            else
            {
                await AppendSettlementEventAsync(doc, payment, "Cancelled", tranId, "Payment cancelled by user.");
                doc.Status = "Cancelled";
                await _db.SaveChangesAsync();
            }
        }

        return View("Result", new PaymentResultViewModel
        {
            Succeeded = false,
            Status = "Cancelled",
            Title = "Payment Cancelled",
            Message = "You cancelled the SSLCommerz checkout. No amount was recorded as paid.",
            TransactionId = tranId,
            Amount = payment?.Amount,
            Currency = doc?.CurrencyCode ?? "BDT",
            PaymentDocumentId = doc?.DocumentId,
            SaleId = payment?.AppliedToSaleId,
            IsCustomerPortalPayment = isCustomerPortalPayment,
            IsGuestCheckout = isGuestCheckout,
            InvoiceNumber = guestInvoiceNumber
        });
    }

    [AllowAnonymous]
    [IgnoreAntiforgeryToken]
    [HttpPost]
    public async Task<IActionResult> Ipn()
    {
        var tranId = Request.Form["tran_id"].ToString();
        var valId = Request.Form["val_id"].ToString();
        var status = Request.Form["status"].ToString();

        if (string.IsNullOrWhiteSpace(tranId))
            return BadRequest("Missing tran_id");

        var payment = await _db.Payments.SingleOrDefaultAsync(x => x.ExternalReference == tranId);
        var doc = payment == null ? null : await _db.Documents.SingleOrDefaultAsync(x => x.DocumentId == payment.DocumentId);
        if (payment == null || doc == null)
            return NotFound();

        if (string.Equals(status, "VALID", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "VALIDATED", StringComparison.OrdinalIgnoreCase))
        {
            var validation = await _sslCommerz.ValidatePaymentAsync(valId);
            if (validation.IsValid &&
                Math.Abs(validation.Amount - payment.Amount) <= 0.01m &&
                string.Equals(validation.TransactionId, tranId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(validation.Currency, doc.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(doc.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase))
            {
                if (payment.PaymentKind == "CustomerReceipt")
                {
                    await _customerPaymentPostingService.PostValidatedPaymentAsync(
                        payment.DocumentId, validation.Amount, validation.Currency, tranId,
                        validation.RiskLevel, validation.ValId ?? validation.BankTransactionId ?? "IPN verified");
                }
                else if (!doc.Status.Equals("Paid", StringComparison.OrdinalIgnoreCase) &&
                         !doc.Status.Equals("HeldForReview", StringComparison.OrdinalIgnoreCase))
                {
                    await AppendSettlementEventAsync(doc, payment, "HeldForReview", valId,
                        "Legacy supplier-payment gateway attempt requires manual reconciliation.");
                    doc.Status = "HeldForReview";
                    payment.ExternalEffectiveDate = BangladeshTime.Today;
                    await _db.SaveChangesAsync();
                }
            }
        }
        else if (string.Equals(status, "FAILED", StringComparison.OrdinalIgnoreCase) &&
                 (doc.Status == "Pending" || doc.Status == "Initiated"))
        {
            if (payment.AppliedToSaleId.HasValue &&
                await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value))
            {
                await _checkoutReservations.ReleaseForSaleAsync(
                    payment.AppliedToSaleId.Value,
                    "SSLCommerz IPN reported failure; reserved stock was released.",
                    "Failed");
            }
            else
            {
                await AppendSettlementEventAsync(doc, payment, "Failed", tranId, "IPN reported failure");
                doc.Status = "Failed";
                await _db.SaveChangesAsync();
            }
        }
        else if (string.Equals(status, "CANCELLED", StringComparison.OrdinalIgnoreCase) &&
                 (doc.Status == "Pending" || doc.Status == "Initiated"))
        {
            if (payment.AppliedToSaleId.HasValue &&
                await _checkoutReservations.IsCheckoutSaleAsync(payment.AppliedToSaleId.Value))
            {
                await _checkoutReservations.ReleaseForSaleAsync(
                    payment.AppliedToSaleId.Value,
                    "SSLCommerz IPN reported cancellation; reserved stock was released.",
                    "Cancelled");
            }
            else
            {
                await AppendSettlementEventAsync(doc, payment, "Cancelled", tranId, "IPN reported cancellation");
                doc.Status = "Cancelled";
                await _db.SaveChangesAsync();
            }
        }

        return Ok(new { received = true, tran_id = tranId });
    }

    private async Task<bool> IsCustomerPortalPaymentAsync(Payment? payment, Document? document)
    {
        if (payment?.CustomerId is not long customerId || document == null)
            return false;

        return await _db.Customers.AsNoTracking().AnyAsync(x =>
            x.CustomerId == customerId && x.UserId == document.CreatedByUserId);
    }

    private async Task<bool> IsGuestCheckoutPaymentAsync(Payment? payment)
    {
        if (payment?.CustomerId is not long customerId ||
            payment.AppliedToSaleId is not long saleId ||
            !await _checkoutReservations.IsCheckoutSaleAsync(saleId))
            return false;

        // Guest orders use an ordinary customer record with no linked Identity login.
        return await _db.Customers.AsNoTracking().AnyAsync(x =>
            x.CustomerId == customerId && x.UserId == null);
    }

    private async Task<string?> GetInvoiceNumberAsync(long? saleId)
    {
        if (!saleId.HasValue)
            return null;

        var document = await _db.Documents.AsNoTracking()
            .SingleOrDefaultAsync(x => x.DocumentId == saleId.Value);
        return document == null
            ? $"INV-{saleId.Value}"
            : string.IsNullOrWhiteSpace(document.DocumentNo)
                ? $"INV-{saleId.Value}"
                : document.DocumentNo;
    }

    private async Task AppendSettlementEventAsync(
        Document doc,
        Payment payment,
        string status,
        string? externalReference,
        string? evidenceReference)
    {
        var lastEventNo = await _db.PaymentSettlementEvents
            .Where(x => x.PaymentId == payment.DocumentId)
            .Select(x => (int?)x.EventNo)
            .MaxAsync() ?? 0;

        _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
        {
            PaymentId = payment.DocumentId,
            EventNo = lastEventNo + 1,
            SettlementStatus = status,
            ExternalReference = externalReference,
            EvidenceReference = evidenceReference,
            RecordedByUserId = doc.CreatedByUserId,
            RecordedUtc = DateTime.UtcNow
        });
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpGet]
    public async Task<IActionResult> Refunds(string? search, string? status, int page = 1)
    {
        var query =
            from refund in _db.RefundObligations.AsNoTracking()
            join source in _db.Documents.AsNoTracking() on refund.SourceDocumentId equals source.DocumentId
            join customer in _db.Customers.AsNoTracking() on refund.CustomerId equals customer.CustomerId
            select new RefundObligationRowViewModel
            {
                RefundObligationId = refund.RefundObligationId,
                SourceDocumentId = refund.SourceDocumentId,
                SourceReference = source.DocumentNo ?? ("DOC-" + source.DocumentId),
                CustomerName = customer.Name,
                Amount = refund.Amount,
                CurrencyCode = refund.CurrencyCode,
                Reason = refund.Reason,
                Status = refund.Status,
                CreatedUtc = refund.CreatedUtc,
                ResolvedUtc = refund.ResolvedUtc,
                ResolutionReference = refund.ResolutionReference
            };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.CustomerName.Contains(term) ||
                                     x.SourceReference.Contains(term) ||
                                     x.Reason.Contains(term));
        }
        var selectedRefundStatus = string.IsNullOrWhiteSpace(status) ? "Open" : status.Trim();
        if (!selectedRefundStatus.Equals("All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.Status == selectedRefundStatus);

        var totalRefunds = await query.CountAsync();
        const int refundPageSize = 15;
        var refundTotalPages = Math.Max(1, (int)Math.Ceiling(totalRefunds / (double)refundPageSize));
        page = Math.Clamp(page, 1, refundTotalPages);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.SelectedStatus = selectedRefundStatus;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = refundPageSize,
            TotalItems = totalRefunds,
            Controller = "Payment",
            Action = nameof(Refunds),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = selectedRefundStatus
            }
        };
        return View(await query.OrderByDescending(x => x.CreatedUtc)
            .Skip((page - 1) * refundPageSize)
            .Take(refundPageSize)
            .ToListAsync());
    }

    [Authorize(Roles = "Owner")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResolveRefund(long id, string resolutionReference)
    {
        if (string.IsNullOrWhiteSpace(resolutionReference) || resolutionReference.Trim().Length > 200)
        {
            TempData["ErrorMessage"] = "Enter the bank, cash, or gateway refund reference (maximum 200 characters).";
            return RedirectToAction(nameof(Refunds));
        }

        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var refund = await _db.RefundObligations
            .FromSqlInterpolated($"SELECT * FROM [ss].[RefundObligation] WITH (UPDLOCK, HOLDLOCK) WHERE [RefundObligationId] = {id}")
            .SingleOrDefaultAsync();
        if (refund == null)
        {
            await tx.RollbackAsync();
            return NotFound();
        }
        if (!string.Equals(refund.Status, "Open", StringComparison.OrdinalIgnoreCase))
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "Only an open refund obligation can be marked settled.";
            return RedirectToAction(nameof(Refunds));
        }

        refund.Status = "Settled";
        refund.ResolvedUtc = DateTime.UtcNow;
        refund.ResolutionReference = resolutionReference.Trim();
        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        TempData["SuccessMessage"] = "Refund settlement reference recorded.";
        return RedirectToAction(nameof(Refunds));
    }

    [Authorize(Roles = "Owner,Manager")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReconcilePending()
    {
        var count = await _reconciliationService.ReconcilePendingAsync(HttpContext.RequestAborted);
        TempData["SuccessMessage"] = $"Reconciliation checked pending SSLCommerz attempts. {count} record(s) were updated.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = "Owner")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveRisk(long id, string? reason)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();
        var result = await _customerPaymentPostingService.ApproveHeldPaymentAsync(id, actor, reason);
        TempData[result.Succeeded ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    [Authorize(Roles = "Owner")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectRisk(long id, string reason)
    {
        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Forbid();
        var result = await _customerPaymentPostingService.RejectHeldPaymentAsync(id, actor, reason);
        if (result.Succeeded && result.Status == "RefundDue")
        {
            var payment = await _db.Payments.AsNoTracking()
                .SingleOrDefaultAsync(x => x.DocumentId == id);
            if (payment?.AppliedToSaleId is long saleId &&
                await _checkoutReservations.IsCheckoutSaleAsync(saleId))
            {
                await _checkoutReservations.ReleaseForSaleAsync(
                    saleId,
                    $"Owner rejected the validated checkout payment: {reason.Trim()}",
                    "RefundDue");
            }
        }
        TempData[result.Succeeded ? "SuccessMessage" : "ErrorMessage"] = result.Message;
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<IReadOnlyCollection<long>?> GetSupplierPaymentWarehouseIdsAsync()
    {
        if (User.IsInRole("Owner"))
            return null;
        if (!User.IsInRole("Manager"))
            return Array.Empty<long>();

        var actor = CurrentUserId();
        if (actor == Guid.Empty)
            return Array.Empty<long>();

        return await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor);
    }

    private async Task<bool> CanManagerViewPaymentAsync(
        Payment payment,
        Document document,
        HashSet<long> allowedWarehouseIds)
    {
        if (allowedWarehouseIds.Count == 0)
            return false;

        if (payment.PaymentKind == "CustomerReceipt")
        {
            if (!payment.AppliedToSaleId.HasValue)
                return false;

            var warehouseId = await _db.Sales.AsNoTracking()
                .Where(x => x.DocumentId == payment.AppliedToSaleId.Value)
                .Select(x => (long?)x.WarehouseId)
                .SingleOrDefaultAsync();
            return warehouseId.HasValue && allowedWarehouseIds.Contains(warehouseId.Value);
        }

        if (payment.PaymentKind != "SupplierPayment")
            return false;

        var postingId = await _db.Postings.AsNoTracking()
            .Where(x => x.DocumentId == document.DocumentId && x.VersionNo == document.CurrentVersionNo)
            .Select(x => (long?)x.PostingId)
            .SingleOrDefaultAsync();
        if (!postingId.HasValue)
            return false;

        var settlementEntryId = await _db.AccountEntries.AsNoTracking()
            .Where(x => x.PostingId == postingId.Value &&
                        x.SupplierId == payment.SupplierId &&
                        x.EntryKind == "SupplierPayment" &&
                        x.Side == "Debit")
            .Select(x => (long?)x.AccountEntryId)
            .SingleOrDefaultAsync();
        if (!settlementEntryId.HasValue)
            return false;

        var allocations = await _db.AccountAllocations.AsNoTracking()
            .Where(x => x.DebitEntryId == settlementEntryId.Value)
            .Select(x => x.CreditEntryId)
            .ToListAsync();
        if (allocations.Count == 0)
            return false;

        var warehouseIds = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join sourcePosting in _db.Postings.AsNoTracking() on entry.PostingId equals sourcePosting.PostingId
            join sourceDocument in _db.Documents.AsNoTracking() on sourcePosting.DocumentId equals sourceDocument.DocumentId
            join receipt in _db.GoodsReceipts.AsNoTracking() on sourceDocument.DocumentId equals receipt.DocumentId
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            where allocations.Contains(entry.AccountEntryId) &&
                  entry.SupplierId == payment.SupplierId &&
                  entry.EntryKind == "SupplierReceipt" &&
                  (sourceDocument.Status == "Posted" || sourceDocument.Status == "Reversed")
            select new { entry.AccountEntryId, order.WarehouseId })
            .ToListAsync();

        return warehouseIds.Count == allocations.Distinct().Count() &&
               warehouseIds.All(x => allowedWarehouseIds.Contains(x.WarehouseId));
    }

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;

    private async Task LoadCustomerReceiptSourcesAsync(long? selectedSaleId)
    {
        var rows = await (
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
            where document.Status == "Posted"
            orderby document.CreatedUtc descending
            select new { Sale = sale, Document = document })
            .ToListAsync();

        if (User.IsInRole("Sales Staff"))
        {
            var actor = CurrentUserId();
            rows = rows.Where(x => x.Document.CreatedByUserId == actor).ToList();
        }
        else if (User.IsInRole("Manager"))
        {
            var actor = CurrentUserId();
            var allowedWarehouseIds = actor == Guid.Empty
                ? new HashSet<long>()
                : (await _warehouseFacade.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
            rows = rows.Where(x => allowedWarehouseIds.Contains(x.Sale.WarehouseId)).ToList();
        }

        var options = new List<PaymentSourceOptionViewModel>();
        foreach (var row in rows)
        {
            var due = await _manualPaymentPostingService.GetCustomerInvoiceDueAsync(row.Sale.DocumentId);
            var isAvailable = due > 0m;
            var invoiceNo = row.Document.DocumentNo ?? $"INV-{row.Sale.DocumentId}";
            var balanceLabel = isAvailable ? $"Outstanding BDT {due:N2}" : "Paid in full";

            options.Add(new PaymentSourceOptionViewModel
            {
                Id = row.Sale.DocumentId,
                Outstanding = due,
                IsAvailable = isAvailable,
                Label = $"{invoiceNo} · {row.Sale.CustomerNameSnapshot} · {balanceLabel}"
            });
        }

        ViewBag.PaymentSources = options;
        ViewBag.SelectedSaleId = selectedSaleId;
    }

    private async Task LoadCustomerOpeningReceiptSourcesAsync(long? selectedCustomerId)
    {
        var customers = (await _customerFacade.GetCustomersAsync())
            .Where(x => !x.IsWalkIn)
            .OrderBy(x => x.Name)
            .ToList();
        var options = new List<PaymentSourceOptionViewModel>();
        foreach (var customer in customers)
        {
            var due = await _manualPaymentPostingService.GetCustomerOpeningDueAsync(customer.CustomerId);
            var isAvailable = due > 0m;
            var balanceLabel = isAvailable ? $"Opening balance due BDT {due:N2}" : "No unsettled opening balance";

            options.Add(new PaymentSourceOptionViewModel
            {
                Id = customer.CustomerId,
                Outstanding = due,
                IsAvailable = isAvailable,
                Label = $"{customer.Name} · {balanceLabel}"
            });
        }

        ViewBag.PaymentSources = options;
        ViewBag.SelectedCustomerId = selectedCustomerId;
    }

    private async Task LoadSupplierPaymentSourcesAsync(long? selectedSupplierId)
    {
        var suppliers = await _supplierFacade.GetSuppliersAsync();
        var warehouseScope = await GetSupplierPaymentWarehouseIdsAsync();
        var options = new List<PaymentSourceOptionViewModel>();
        foreach (var supplier in suppliers.OrderBy(x => x.Name))
        {
            var payable = await _manualPaymentPostingService.GetSupplierPayableAsync(
                supplier.SupplierId, warehouseScope);
            var isAvailable = payable > 0m;
            // Owners can inspect suppliers with no payable. Managers only see
            // suppliers that have a payable within their assigned warehouses.
            if (!isAvailable && !User.IsInRole("Owner"))
                continue;

            var balanceLabel = isAvailable ? $"Outstanding payable BDT {payable:N2}" : "No outstanding payable";
            options.Add(new PaymentSourceOptionViewModel
            {
                Id = supplier.SupplierId,
                Outstanding = payable,
                IsAvailable = isAvailable,
                Label = $"{supplier.Name} · {balanceLabel}"
            });
        }

        ViewBag.PaymentSources = options;
        ViewBag.SelectedSupplierId = selectedSupplierId;
    }

    private async Task LoadFormOptionsAsync()
    {
        // Archived customers may still settle their existing posted invoices.
        ViewBag.Customers = (await _customerFacade.GetCustomersAsync())
            .OrderBy(x => x.Name)
            .ToList();
        ViewBag.Suppliers = (await _supplierFacade.GetSuppliersAsync())
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .ToList();
    }
}
