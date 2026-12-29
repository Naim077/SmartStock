using System.Data;
using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Services;
using AIMS.Web.Ui.Validation;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("CustomerPortal")]

[Authorize(Roles = "Customer")]
public sealed class CustomerPortalController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<IdentityUser<Guid>> _userManager;
    private readonly SignInManager<IdentityUser<Guid>> _signInManager;
    private readonly ISslCommerzService _sslCommerz;

    public CustomerPortalController(
        ApplicationDbContext db,
        UserManager<IdentityUser<Guid>> userManager,
        SignInManager<IdentityUser<Guid>> signInManager,
        ISslCommerzService sslCommerz)
    {
        _db = db;
        _userManager = userManager;
        _signInManager = signInManager;
        _sslCommerz = sslCommerz;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        var pendingOrders = await _db.CustomerOrderRequests.AsNoTracking()
            .CountAsync(x => x.CustomerId == customer.CustomerId && x.Status == "Submitted");

        var pendingReturns = await _db.CustomerReturnRequests.AsNoTracking()
            .CountAsync(x => x.CustomerId == customer.CustomerId && x.Status == "Submitted");

        var invoiceQuery =
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on sale.DocumentId equals document.DocumentId
            where sale.CustomerId == customer.CustomerId &&
                  document.DocumentKind == "Sale" &&
                  document.Status == "Posted"
            select new { Sale = sale, Document = document };

        var postedInvoiceCount = await invoiceQuery.CountAsync();
        var recentInvoices = await invoiceQuery
            .OrderByDescending(x => x.Document.CreatedUtc)
            .Take(5)
            .Select(x => new CustomerPortalInvoiceRowViewModel
            {
                SaleId = x.Sale.DocumentId,
                InvoiceNumber = string.IsNullOrWhiteSpace(x.Document.DocumentNo)
                    ? "INV-" + x.Sale.DocumentId
                    : x.Document.DocumentNo,
                InvoiceUtc = x.Document.CreatedUtc,
                Status = x.Document.Status,
                CurrencyCode = x.Document.CurrencyCode,
                TotalAmount = x.Sale.TotalAmount
            })
            .ToListAsync();

        var ledgerEntries = await _db.AccountEntries.AsNoTracking()
            .Where(x => x.CustomerId == customer.CustomerId)
            .Select(x => new { x.Side, x.Amount })
            .ToListAsync();

        var dueBalance = ledgerEntries.Sum(entry =>
            entry.Side.Equals("Debit", StringComparison.OrdinalIgnoreCase) ? entry.Amount :
            entry.Side.Equals("Credit", StringComparison.OrdinalIgnoreCase) ? -entry.Amount : 0m);

        return View(new CustomerPortalDashboardViewModel
        {
            CustomerName = customer.Name,
            PendingOrderRequests = pendingOrders,
            PendingReturnRequests = pendingReturns,
            PostedInvoices = postedInvoiceCount,
            DueBalance = dueBalance,
            RecentInvoices = recentInvoices,
            IsReadOnly = !customer.IsActive
        });
    }

    [HttpGet]
    public async Task<IActionResult> Products(string? search, long? categoryId, int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        ViewBag.IsReadOnly = !customer.IsActive;
        ViewBag.SearchTerm = search?.Trim();
        ViewBag.SelectedCategoryId = categoryId;

        const int pageSize = 12;
        var productQuery = _db.Products.AsNoTracking().Where(x => x.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            search = search.Trim();
            productQuery = productQuery.Where(x =>
                x.Name.Contains(search) || x.Sku.Contains(search) ||
                (x.Barcode != null && x.Barcode.Contains(search)));
        }

        if (categoryId.HasValue && categoryId.Value > 0)
        {
            productQuery = productQuery.Where(x => x.CategoryId == categoryId.Value);
        }

        var totalProducts = await productQuery.CountAsync();
        ViewBag.ResultCount = totalProducts;
        ViewBag.CategoryOptions = await _db.Categories.AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(x => new { x.CategoryId, x.Name })
            .ToListAsync();

        page = NormalizePage(page, totalProducts, pageSize);
        SetPagination(page, pageSize, totalProducts, nameof(Products),
            new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["categoryId"] = categoryId?.ToString() ?? string.Empty
            });

        var products = await productQuery
            .OrderBy(x => x.Name)
            .ThenBy(x => x.ProductId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var productIds = products.Select(x => x.ProductId).ToArray();
        var today = DateTime.UtcNow.Date;
        var availableProductIds = await (
            from batch in _db.ProductBatches.AsNoTracking()
            join balance in _db.StockBalances.AsNoTracking()
                on batch.ProductBatchId equals balance.ProductBatchId
            where productIds.Contains(batch.ProductId) &&
                  balance.Bucket == "Available" &&
                  balance.Quantity > 0 &&
                  (!batch.ExpiryDate.HasValue || batch.ExpiryDate.Value >= today)
            select batch.ProductId)
            .Distinct()
            .ToListAsync();

        var categories = await _db.Categories.AsNoTracking()
            .ToDictionaryAsync(x => x.CategoryId, x => x.Name);

        return View(products.Select(product => new CustomerPortalProductViewModel
        {
            ProductId = product.ProductId,
            Name = product.Name,
            CategoryName = categories.GetValueOrDefault(product.CategoryId, "Unassigned"),
            Unit = product.BaseUnit,
            SellingPrice = product.SellingUnitPrice,
            ImageAssetReference = product.ImageAssetReference,
            IsInStock = availableProductIds.Contains(product.ProductId)
        }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> OrderRequests(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        ViewBag.IsReadOnly = !customer.IsActive;

        const int pageSize = 10;
        var requestQuery = _db.CustomerOrderRequests.AsNoTracking()
            .Where(x => x.CustomerId == customer.CustomerId);
        var totalRequests = await requestQuery.CountAsync();
        page = NormalizePage(page, totalRequests, pageSize);
        SetPagination(page, pageSize, totalRequests, nameof(OrderRequests));

        var requests = await requestQuery
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.CustomerOrderRequestId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var ids = requests.Select(x => x.CustomerOrderRequestId).ToArray();
        var lines = await _db.CustomerOrderRequestLines.AsNoTracking()
            .Where(x => ids.Contains(x.CustomerOrderRequestId))
            .OrderBy(x => x.LineNumber)
            .ToListAsync();

        return View(requests.Select(request =>
        {
            var requestLines = lines.Where(x => x.CustomerOrderRequestId == request.CustomerOrderRequestId)
                .Select(x => new CustomerOrderRequestLineViewModel
                {
                    ProductId = x.ProductId,
                    ProductName = x.ProductNameSnapshot,
                    Unit = x.UnitSnapshot,
                    Quantity = x.Quantity,
                    UnitPriceAtSubmission = x.UnitPriceAtSubmission
                }).ToList();

            return new CustomerOrderRequestRowViewModel
            {
                RequestId = request.CustomerOrderRequestId,
                CreatedUtc = request.CreatedUtc,
                Status = request.Status,
                RejectionReason = request.RejectionReason,
                ConvertedSaleId = request.ConvertedSaleId,
                CurrencyCode = request.CurrencyCode,
                RequestedTotal = requestLines.Sum(x => decimal.Round(
                    x.Quantity * x.UnitPriceAtSubmission, 2, MidpointRounding.AwayFromZero)),
                Lines = requestLines
            };
        }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> NewOrderRequest(long? productId)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        await LoadOrderRequestProductsAsync();

        var selectedProductId = productId.HasValue &&
            await _db.Products.AsNoTracking().AnyAsync(x =>
                x.ProductId == productId.Value && x.IsActive)
                    ? productId.Value
                    : 0L;

        return View(new CustomerOrderRequestEntryViewModel
        {
            RequestKey = Guid.NewGuid(),
            Lines = new List<CustomerOrderRequestLineInputViewModel>
            {
                new() { ProductId = selectedProductId, Quantity = 1m }
            }
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateOrderRequest(CustomerOrderRequestEntryViewModel model)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        model.Lines ??= new List<CustomerOrderRequestLineInputViewModel>();
        model.Lines = model.Lines.Where(x => x.ProductId > 0 || x.Quantity > 0).ToList();

        if (model.RequestKey == Guid.Empty)
            ModelState.AddModelError(nameof(model.RequestKey), "Refresh the form and submit again.");
        if (model.Lines.Count == 0 || model.Lines.Count > 100)
            ModelState.AddModelError(nameof(model.Lines), "An order request must contain 1 to 100 product lines.");
        if (model.Lines.GroupBy(x => x.ProductId).Any(g => g.Count() > 1))
            ModelState.AddModelError(nameof(model.Lines), "Select each product only once and combine its quantity.");

        var productIds = model.Lines.Select(x => x.ProductId).Distinct().ToArray();
        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId) && x.IsActive)
            .ToDictionaryAsync(x => x.ProductId);

        foreach (var line in model.Lines)
        {
            if (!products.TryGetValue(line.ProductId, out var product))
            {
                ModelState.AddModelError(nameof(model.Lines), "One or more selected products are no longer available.");
                continue;
            }
            if (line.Quantity <= 0 || line.Quantity > 999999999m ||
                !ValidationRules.HasValidScale(line.Quantity, product.QuantityScale) ||
                !ValidationRules.HasValidIncrement(line.Quantity, product.QuantityIncrement))
                ModelState.AddModelError(nameof(model.Lines),
                    $"Enter a valid quantity for {product.Name} using the allowed unit precision and increment.");
            if (product.SellingUnitPrice < 0)
                ModelState.AddModelError(nameof(model.Lines), $"The selling price for {product.Name} is invalid.");
        }

        if (!ModelState.IsValid)
        {
            await LoadOrderRequestProductsAsync();
            return View("NewOrderRequest", model);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var existing = await _db.CustomerOrderRequests.SingleOrDefaultAsync(x =>
                x.CustomerId == customer.CustomerId && x.RequestKey == model.RequestKey);
            if (existing != null)
            {
                await tx.CommitAsync();
                TempData["SuccessMessage"] = $"Order request #{existing.CustomerOrderRequestId} was already submitted.";
                return RedirectToAction(nameof(OrderRequests));
            }

            var currency = await _db.BusinessSettingses.AsNoTracking()
                .Select(x => x.CurrencyCode).FirstOrDefaultAsync();
            var now = DateTime.UtcNow;
            var request = new CustomerOrderRequest
            {
                CustomerId = customer.CustomerId,
                RequestKey = model.RequestKey,
                Status = "Submitted",
                CurrencyCode = string.IsNullOrWhiteSpace(currency) ? "BDT" : currency,
                CreatedUtc = now,
                UpdatedUtc = now
            };
            _db.CustomerOrderRequests.Add(request);
            await _db.SaveChangesAsync();

            short lineNumber = 1;
            foreach (var line in model.Lines)
            {
                var product = products[line.ProductId];
                _db.CustomerOrderRequestLines.Add(new CustomerOrderRequestLine
                {
                    CustomerOrderRequestId = request.CustomerOrderRequestId,
                    LineNumber = lineNumber++,
                    ProductId = product.ProductId,
                    ProductNameSnapshot = product.Name,
                    UnitSnapshot = product.BaseUnit,
                    Quantity = line.Quantity,
                    UnitPriceAtSubmission = decimal.Round(product.SellingUnitPrice, 2, MidpointRounding.AwayFromZero)
                });
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            TempData["SuccessMessage"] = "Your order request was submitted. No stock has been reserved and no sale has been posted.";
            return RedirectToAction(nameof(OrderRequests));
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync();
            var duplicate = await _db.CustomerOrderRequests.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CustomerId == customer.CustomerId && x.RequestKey == model.RequestKey);
            if (duplicate != null)
            {
                TempData["SuccessMessage"] = $"Order request #{duplicate.CustomerOrderRequestId} was already submitted.";
                return RedirectToAction(nameof(OrderRequests));
            }
            ModelState.AddModelError(string.Empty, "The order request could not be saved. Please submit again.");
        }
        catch
        {
            await tx.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The order request could not be saved. Please try again.");
        }

        await LoadOrderRequestProductsAsync();
        return View("NewOrderRequest", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelOrderRequest(long id)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var request = await _db.CustomerOrderRequests.FromSqlInterpolated(
            $"SELECT * FROM [ss].[CustomerOrderRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerOrderRequestId] = {id} AND [CustomerId] = {customer.CustomerId}")
            .SingleOrDefaultAsync();
        if (request == null)
        {
            await tx.RollbackAsync();
            return NotFound();
        }
        if (request.Status != "Submitted")
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "Only a Submitted order request can be cancelled.";
            return RedirectToAction(nameof(OrderRequests));
        }

        request.Status = "Cancelled";
        request.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        TempData["SuccessMessage"] = "Order request cancelled.";
        return RedirectToAction(nameof(OrderRequests));
    }

    [HttpGet]
    public async Task<IActionResult> Invoices(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        const int pageSize = 10;
        var invoiceQuery =
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on sale.DocumentId equals document.DocumentId
            where sale.CustomerId == customer.CustomerId &&
                  document.DocumentKind == "Sale" &&
                  document.Status == "Posted"
            select new { Sale = sale, Document = document };

        var totalInvoices = await invoiceQuery.CountAsync();
        page = NormalizePage(page, totalInvoices, pageSize);
        SetPagination(page, pageSize, totalInvoices, nameof(Invoices));

        var rows = await invoiceQuery
            .OrderByDescending(x => x.Document.CreatedUtc)
            .ThenByDescending(x => x.Sale.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CustomerPortalInvoiceRowViewModel
            {
                SaleId = x.Sale.DocumentId,
                InvoiceNumber = string.IsNullOrWhiteSpace(x.Document.DocumentNo)
                    ? "INV-" + x.Sale.DocumentId
                    : x.Document.DocumentNo,
                InvoiceUtc = x.Document.CreatedUtc,
                Status = x.Document.Status,
                CurrencyCode = x.Document.CurrencyCode,
                TotalAmount = x.Sale.TotalAmount
            })
            .ToListAsync();

        return View(rows);
    }

    [HttpGet]
    public async Task<IActionResult> Invoice(long id)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        var record = await (
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on sale.DocumentId equals document.DocumentId
            where sale.DocumentId == id &&
                  sale.CustomerId == customer.CustomerId &&
                  document.DocumentKind == "Sale" &&
                  document.Status == "Posted"
            select new { Sale = sale, Document = document })
            .SingleOrDefaultAsync();

        if (record == null)
            return NotFound();

        var lines = await _db.SaleLines.AsNoTracking()
            .Where(x => x.DocumentId == id)
            .OrderBy(x => x.LineId)
            .Select(x => new CustomerPortalInvoiceLineViewModel
            {
                ProductName = x.ProductNameSnapshot,
                Quantity = x.Quantity,
                Unit = x.UnitSnapshot,
                UnitPrice = x.UnitPrice,
                DiscountAmount = x.ExplicitDiscountAmount,
                NetAmount = x.NetAmount
            })
            .ToListAsync();

        var dueAmount = await GetInvoiceDueAsync(record.Sale, record.Document);
        return View(new CustomerPortalInvoiceViewModel
        {
            SaleId = id,
            InvoiceNumber = string.IsNullOrWhiteSpace(record.Document.DocumentNo)
                ? "INV-" + id
                : record.Document.DocumentNo,
            InvoiceUtc = record.Document.CreatedUtc,
            CurrencyCode = record.Document.CurrencyCode,
            TotalAmount = record.Sale.TotalAmount,
            DueAmount = dueAmount,
            IsReadOnly = !customer.IsActive,
            OnlinePaymentConfigured = _sslCommerz.IsConfigured,
            Lines = lines
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayInvoice(long id, decimal amount)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        if (!_sslCommerz.IsConfigured)
        {
            TempData["ErrorMessage"] = "Online payment is not configured yet. Please contact the business.";
            return RedirectToAction(nameof(Invoice), new { id });
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userId, out var actorId))
            return Forbid();

        decimal paymentAmount;
        long paymentDocumentId;
        string transactionId;
        await using (var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            // Lock the invoice row while checking due and open checkout attempts.
            var sale = await _db.Sales.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {id} AND [CustomerId] = {customer.CustomerId}")
                .SingleOrDefaultAsync();
            var saleDocument = sale == null ? null : await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {id}")
                .SingleOrDefaultAsync();
            if (sale == null || saleDocument == null ||
                saleDocument.DocumentKind != "Sale" || saleDocument.Status != "Posted")
                return NotFound();

            if (!string.Equals(saleDocument.CurrencyCode, "BDT", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Online customer payments are available only for BDT invoices.";
                return RedirectToAction(nameof(Invoice), new { id });
            }

            var due = await GetInvoiceDueAsync(sale, saleDocument);
            if (amount < 10m || amount > 500000m || amount > due)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = $"Enter an amount between BDT 10.00 and BDT 500,000.00, not exceeding the current invoice due of BDT {due:N2}.";
                return RedirectToAction(nameof(Invoice), new { id });
            }

            if (!ValidationRules.IsValidEmail(customer.Email))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Update your customer email with the business before paying online.";
                return RedirectToAction(nameof(Invoice), new { id });
            }
            if (!ValidationRules.IsValidPhone(customer.Phone))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "Update your customer phone number with the business before paying online.";
                return RedirectToAction(nameof(Invoice), new { id });
            }
            if (string.IsNullOrWhiteSpace(customer.Address))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "A billing address is required before starting online payment.";
                return RedirectToAction(nameof(Invoice), new { id });
            }

            var now = DateTime.UtcNow;
            var staleAttempts = await (
                from payment in _db.Payments
                join document in _db.Documents on payment.DocumentId equals document.DocumentId
                where payment.AppliedToSaleId == id && payment.Method == "SSLCommerz" &&
                      (document.Status == "Pending" || document.Status == "Initiated") &&
                      document.CreatedUtc <= now.AddMinutes(-30)
                select new { Payment = payment, Document = document })
                .ToListAsync();

            foreach (var stale in staleAttempts)
            {
                stale.Document.Status = "Expired";
                var lastNo = (await _db.PaymentSettlementEvents
                    .Where(x => x.PaymentId == stale.Payment.DocumentId)
                    .Select(x => (int?)x.EventNo).MaxAsync()) ?? 0;
                _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
                {
                    PaymentId = stale.Payment.DocumentId,
                    EventNo = lastNo + 1,
                    SettlementStatus = "Expired",
                    ExternalReference = stale.Payment.ExternalReference,
                    EvidenceReference = "Customer checkout exceeded the 30-minute attempt window.",
                    RecordedByUserId = stale.Document.CreatedByUserId,
                    RecordedUtc = now
                });
            }

            var openAttempt = await (
                from payment in _db.Payments.AsNoTracking()
                join document in _db.Documents.AsNoTracking() on payment.DocumentId equals document.DocumentId
                where payment.AppliedToSaleId == id && payment.Method == "SSLCommerz" &&
                      (document.Status == "Pending" || document.Status == "Initiated") &&
                      document.CreatedUtc > now.AddMinutes(-30)
                select payment.DocumentId)
                .AnyAsync();
            if (openAttempt)
            {
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
                TempData["ErrorMessage"] = "A payment attempt is already open for this invoice. Complete it or wait for it to expire before retrying.";
                return RedirectToAction(nameof(Invoice), new { id });
            }

            transactionId = $"SS{Guid.NewGuid():N}"[..30];
            var documentRecord = new Document
            {
                DocumentKind = "Payment",
                DocumentNo = transactionId,
                Status = "Pending",
                CurrentVersionNo = 1,
                CurrencyCode = "BDT",
                CreatedByUserId = actorId,
                CreatedUtc = now
            };
            _db.Documents.Add(documentRecord);
            await _db.SaveChangesAsync();

            paymentAmount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
            var paymentRecord = new Payment
            {
                DocumentId = documentRecord.DocumentId,
                PaymentKind = "CustomerReceipt",
                CustomerId = customer.CustomerId,
                AppliedToSaleId = sale.DocumentId,
                Amount = paymentAmount,
                Method = "SSLCommerz",
                ExternalReference = transactionId
            };
            _db.Payments.Add(paymentRecord);
            _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
            {
                PaymentId = documentRecord.DocumentId,
                EventNo = 1,
                SettlementStatus = "Initiated",
                ExternalReference = transactionId,
                RecordedByUserId = actorId,
                RecordedUtc = now
            });
            await _db.SaveChangesAsync();
            paymentDocumentId = documentRecord.DocumentId;
            await tx.CommitAsync();
        }

        var callbackBase = $"{Request.Scheme}://{Request.Host}";
        var init = await _sslCommerz.InitiatePaymentAsync(new SslCommerzInitRequest
        {
            TransactionId = transactionId,
            TotalAmount = paymentAmount,
            Currency = "BDT",
            SuccessUrl = $"{callbackBase}{Url.Action("Success", "Payment")}",
            FailUrl = $"{callbackBase}{Url.Action("Fail", "Payment")}",
            CancelUrl = $"{callbackBase}{Url.Action("Cancel", "Payment")}",
            IpnUrl = $"{callbackBase}{Url.Action("Ipn", "Payment")}",
            CustomerName = customer.Name,
            CustomerEmail = customer.Email!,
            CustomerPhone = customer.Phone!,
            CustomerAddress = customer.Address!,
            ProductName = $"SmartStock invoice {id}",
            ValueA = id.ToString()
        });

        if (!init.Succeeded || string.IsNullOrWhiteSpace(init.GatewayPageUrl))
        {
            var failedDocument = await _db.Documents.SingleAsync(x => x.DocumentId == paymentDocumentId);
            var failedPayment = await _db.Payments.SingleAsync(x => x.DocumentId == paymentDocumentId);
            if (failedDocument.Status == "Pending" || failedDocument.Status == "Initiated")
            {
                failedDocument.Status = "Failed";
                var eventNo = (await _db.PaymentSettlementEvents
                    .Where(x => x.PaymentId == paymentDocumentId).Select(x => (int?)x.EventNo).MaxAsync()) ?? 0;
                _db.PaymentSettlementEvents.Add(new PaymentSettlementEvent
                {
                    PaymentId = paymentDocumentId,
                    EventNo = eventNo + 1,
                    SettlementStatus = "GatewayInitFailed",
                    ExternalReference = transactionId,
                    EvidenceReference = init.FailedReason,
                    RecordedByUserId = actorId,
                    RecordedUtc = DateTime.UtcNow
                });
                await _db.SaveChangesAsync();
            }
            TempData["ErrorMessage"] = init.FailedReason ?? "Could not start the secure payment page.";
            return RedirectToAction(nameof(Invoice), new { id });
        }

        var initialEvent = await _db.PaymentSettlementEvents.SingleAsync(x =>
            x.PaymentId == paymentDocumentId && x.EventNo == 1);
        initialEvent.EvidenceReference = init.SessionKey;
        await _db.SaveChangesAsync();
        return Redirect(init.GatewayPageUrl);
    }

    [HttpGet]
    public async Task<IActionResult> Payments(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        const int pageSize = 10;
        var paymentQuery =
            from payment in _db.Payments.AsNoTracking()
            join document in _db.Documents.AsNoTracking()
                on payment.DocumentId equals document.DocumentId
            where payment.CustomerId == customer.CustomerId &&
                  payment.PaymentKind == "CustomerReceipt"
            select new { Payment = payment, Document = document };

        var totalPayments = await paymentQuery.CountAsync();
        page = NormalizePage(page, totalPayments, pageSize);
        SetPagination(page, pageSize, totalPayments, nameof(Payments));

        var rows = await paymentQuery
            .OrderByDescending(x => x.Document.CreatedUtc)
            .ThenByDescending(x => x.Payment.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CustomerPortalPaymentViewModel
            {
                PaymentId = x.Payment.DocumentId,
                Reference = string.IsNullOrWhiteSpace(x.Document.DocumentNo)
                    ? "PAY-" + x.Payment.DocumentId
                    : x.Document.DocumentNo,
                CreatedUtc = x.Document.CreatedUtc,
                Amount = x.Payment.Amount,
                CurrencyCode = x.Document.CurrencyCode,
                Method = x.Payment.Method,
                Status = x.Document.Status
            })
            .ToListAsync();

        return View(rows);
    }

    [HttpGet]
    public async Task<IActionResult> Refunds(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        const int pageSize = 10;
        var refundQuery =
            from refund in _db.RefundObligations.AsNoTracking()
            join source in _db.Documents.AsNoTracking()
                on refund.SourceDocumentId equals source.DocumentId
            where refund.CustomerId == customer.CustomerId
            select new { Refund = refund, Source = source };

        var totalRefunds = await refundQuery.CountAsync();
        page = NormalizePage(page, totalRefunds, pageSize);
        SetPagination(page, pageSize, totalRefunds, nameof(Refunds));

        var rows = await refundQuery
            .OrderByDescending(x => x.Refund.CreatedUtc)
            .ThenByDescending(x => x.Refund.SourceDocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new CustomerPortalRefundViewModel
            {
                SourceDocumentId = x.Refund.SourceDocumentId,
                Reference = string.IsNullOrWhiteSpace(x.Source.DocumentNo)
                    ? "DOC-" + x.Refund.SourceDocumentId
                    : x.Source.DocumentNo,
                CreatedUtc = x.Refund.CreatedUtc,
                Amount = x.Refund.Amount,
                CurrencyCode = x.Refund.CurrencyCode,
                Reason = x.Refund.Reason,
                Status = x.Refund.Status
            })
            .ToListAsync();

        return View(rows);
    }

    [HttpGet]
    public async Task<IActionResult> ReturnRequests(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        ViewBag.IsReadOnly = !customer.IsActive;

        const int pageSize = 10;
        var requestQuery =
            from request in _db.CustomerReturnRequests.AsNoTracking()
            join sale in _db.Sales.AsNoTracking() on request.OriginalSaleId equals sale.DocumentId
            join invoice in _db.Documents.AsNoTracking() on sale.DocumentId equals invoice.DocumentId
            where request.CustomerId == customer.CustomerId
            select new { Request = request, InvoiceNumber = invoice.DocumentNo };

        var totalRequests = await requestQuery.CountAsync();
        page = NormalizePage(page, totalRequests, pageSize);
        SetPagination(page, pageSize, totalRequests, nameof(ReturnRequests));

        var requests = await requestQuery
            .OrderByDescending(x => x.Request.CreatedUtc)
            .ThenByDescending(x => x.Request.CustomerReturnRequestId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var ids = requests.Select(x => x.Request.CustomerReturnRequestId).ToArray();
        var lines = await _db.CustomerReturnRequestLines.AsNoTracking()
            .Where(x => ids.Contains(x.CustomerReturnRequestId))
            .OrderBy(x => x.CustomerReturnRequestLineId)
            .ToListAsync();

        return View(requests.Select(row => new CustomerReturnRequestRowViewModel
        {
            RequestId = row.Request.CustomerReturnRequestId,
            SaleId = row.Request.OriginalSaleId,
            InvoiceNumber = string.IsNullOrWhiteSpace(row.InvoiceNumber)
                ? "INV-" + row.Request.OriginalSaleId : row.InvoiceNumber,
            CreatedUtc = row.Request.CreatedUtc,
            Status = row.Request.Status,
            Reason = row.Request.Reason,
            RejectionReason = row.Request.RejectionReason,
            ReturnDocumentId = row.Request.ReturnDocumentId,
            Lines = lines.Where(x => x.CustomerReturnRequestId == row.Request.CustomerReturnRequestId)
                .Select(x => new CustomerReturnRequestLineViewModel
                {
                    SaleLineId = x.OriginalSaleLineId,
                    ProductName = x.ProductNameSnapshot,
                    Unit = x.UnitSnapshot,
                    RequestedQuantity = x.Quantity
                }).ToList()
        }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> NewReturnRequest(long saleId)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        var invoice = await (
            from sale in _db.Sales.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on sale.DocumentId equals document.DocumentId
            where sale.DocumentId == saleId && sale.CustomerId == customer.CustomerId &&
                  document.DocumentKind == "Sale" && document.Status == "Posted"
            select new { Sale = sale, Document = document })
            .SingleOrDefaultAsync();
        if (invoice == null)
            return NotFound();

        var options = await LoadReturnableLinesAsync(saleId);
        return View(new CustomerReturnRequestEntryViewModel
        {
            SaleId = saleId,
            RequestKey = Guid.NewGuid(),
            AvailableLines = options
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateReturnRequest(CustomerReturnRequestEntryViewModel model)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        if (model.RequestKey == Guid.Empty)
            ModelState.AddModelError(nameof(model.RequestKey), "Refresh the form and submit again.");
        if (string.IsNullOrWhiteSpace(model.Reason) || model.Reason.Trim().Length < 3 || model.Reason.Trim().Length > 1000)
            ModelState.AddModelError(nameof(model.Reason), "Enter a return reason between 3 and 1,000 characters.");

        model.Lines ??= new List<CustomerReturnRequestLineInputViewModel>();
        if (model.Lines.Any(x => x.Quantity < 0))
            ModelState.AddModelError(nameof(model.Lines), "Return quantities cannot be negative.");
        var inputs = model.Lines.Where(x => x.Quantity > 0).ToList();
        if (inputs.Count == 0 || inputs.Count > 100)
            ModelState.AddModelError(nameof(model.Lines), "Choose 1 to 100 invoice lines to return.");
        if (inputs.GroupBy(x => x.SaleLineId).Any(g => g.Count() > 1))
            ModelState.AddModelError(nameof(model.Lines), "Choose each invoice line only once.");

        if (!ModelState.IsValid)
        {
            model.AvailableLines = await LoadReturnableLinesAsync(model.SaleId);
            return View("NewReturnRequest", model);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var sale = await _db.Sales.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Sale] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {model.SaleId} AND [CustomerId] = {customer.CustomerId}")
                .SingleOrDefaultAsync();
            var saleDocument = sale == null ? null : await _db.Documents.FromSqlInterpolated(
                $"SELECT * FROM [ss].[Document] WITH (UPDLOCK, HOLDLOCK) WHERE [DocumentId] = {model.SaleId}")
                .SingleOrDefaultAsync();
            if (sale == null || saleDocument == null || saleDocument.Status != "Posted")
            {
                await tx.RollbackAsync();
                return NotFound();
            }

            var existing = await _db.CustomerReturnRequests.SingleOrDefaultAsync(x =>
                x.CustomerId == customer.CustomerId && x.RequestKey == model.RequestKey);
            if (existing != null)
            {
                await tx.CommitAsync();
                TempData["SuccessMessage"] = $"Return request #{existing.CustomerReturnRequestId} was already submitted.";
                return RedirectToAction(nameof(ReturnRequests));
            }

            var returnable = await GetReturnableQuantitiesAsync(model.SaleId);
            var saleLines = await _db.SaleLines
                .Where(x => x.DocumentId == model.SaleId)
                .ToDictionaryAsync(x => x.LineId);
            var productIds = saleLines.Values.Select(x => x.ProductId).Distinct().ToArray();
            var products = await _db.Products
                .Where(x => productIds.Contains(x.ProductId))
                .ToDictionaryAsync(x => x.ProductId);

            foreach (var input in inputs)
            {
                if (!saleLines.TryGetValue(input.SaleLineId, out var saleLine) ||
                    !returnable.TryGetValue(input.SaleLineId, out var remaining) ||
                    input.Quantity <= 0 || input.Quantity > remaining ||
                    !products.TryGetValue(saleLine.ProductId, out var product) ||
                    !ValidReturnQuantity(input.Quantity, product))
                {
                    ModelState.AddModelError(nameof(model.Lines),
                        "A requested quantity exceeds the remaining returnable quantity or does not match the item's quantity rules.");
                }
            }
            if (!ModelState.IsValid)
            {
                await tx.RollbackAsync();
                model.AvailableLines = await LoadReturnableLinesAsync(model.SaleId);
                return View("NewReturnRequest", model);
            }

            var now = DateTime.UtcNow;
            var request = new CustomerReturnRequest
            {
                CustomerId = customer.CustomerId,
                OriginalSaleId = sale.DocumentId,
                RequestKey = model.RequestKey,
                Status = "Submitted",
                Reason = model.Reason.Trim(),
                CreatedUtc = now,
                UpdatedUtc = now
            };
            _db.CustomerReturnRequests.Add(request);
            await _db.SaveChangesAsync();

            foreach (var input in inputs)
            {
                var saleLine = saleLines[input.SaleLineId];
                _db.CustomerReturnRequestLines.Add(new CustomerReturnRequestLine
                {
                    CustomerReturnRequestId = request.CustomerReturnRequestId,
                    OriginalSaleLineId = saleLine.LineId,
                    ProductId = saleLine.ProductId,
                    ProductNameSnapshot = saleLine.ProductNameSnapshot,
                    UnitSnapshot = saleLine.UnitSnapshot,
                    Quantity = input.Quantity
                });
            }
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            TempData["SuccessMessage"] = "Return request submitted. Stock and invoice balances are unchanged until staff approval and posting.";
            return RedirectToAction(nameof(ReturnRequests));
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync();
            var duplicate = await _db.CustomerReturnRequests.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CustomerId == customer.CustomerId && x.RequestKey == model.RequestKey);
            if (duplicate != null)
            {
                TempData["SuccessMessage"] = $"Return request #{duplicate.CustomerReturnRequestId} was already submitted.";
                return RedirectToAction(nameof(ReturnRequests));
            }
            ModelState.AddModelError(string.Empty, "The return request could not be saved. Please try again.");
        }
        catch
        {
            await tx.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The return request could not be saved. Please try again.");
        }

        model.AvailableLines = await LoadReturnableLinesAsync(model.SaleId);
        return View("NewReturnRequest", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelReturnRequest(long id)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null || !customer.IsActive)
            return Forbid();

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var request = await _db.CustomerReturnRequests.FromSqlInterpolated(
            $"SELECT * FROM [ss].[CustomerReturnRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerReturnRequestId] = {id} AND [CustomerId] = {customer.CustomerId}")
            .SingleOrDefaultAsync();
        if (request == null)
        {
            await tx.RollbackAsync();
            return NotFound();
        }
        if (request.Status != "Submitted")
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "Only a Submitted return request can be cancelled.";
            return RedirectToAction(nameof(ReturnRequests));
        }

        request.Status = "Cancelled";
        request.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        TempData["SuccessMessage"] = "Return request cancelled.";
        return RedirectToAction(nameof(ReturnRequests));
    }

    [HttpGet]
    public async Task<IActionResult> Returns(int page = 1)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        const int pageSize = 10;
        var returnQuery =
            from salesReturn in _db.SalesReturns.AsNoTracking()
            join sale in _db.Sales.AsNoTracking()
                on salesReturn.OriginalSaleId equals sale.DocumentId
            join document in _db.Documents.AsNoTracking()
                on salesReturn.DocumentId equals document.DocumentId
            join originalDocument in _db.Documents.AsNoTracking()
                on sale.DocumentId equals originalDocument.DocumentId
            where sale.CustomerId == customer.CustomerId
            select new
            {
                salesReturn.DocumentId,
                salesReturn.Reason,
                document.DocumentNo,
                document.CreatedUtc,
                document.Status,
                document.CurrencyCode,
                OriginalDocumentNo = originalDocument.DocumentNo,
                OriginalSaleId = sale.DocumentId
            };

        var totalReturns = await returnQuery.CountAsync();
        page = NormalizePage(page, totalReturns, pageSize);
        SetPagination(page, pageSize, totalReturns, nameof(Returns));

        var rows = await returnQuery
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.DocumentId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var returnIds = rows.Select(x => x.DocumentId).ToArray();
        var creditByReturn = await _db.SalesReturnLines.AsNoTracking()
            .Where(x => returnIds.Contains(x.DocumentId))
            .GroupBy(x => x.DocumentId)
            .Select(group => new { Id = group.Key, Credit = group.Sum(x => x.CreditAmount) })
            .ToDictionaryAsync(x => x.Id, x => x.Credit);

        return View(rows.Select(row => new CustomerPortalReturnViewModel
        {
            ReturnId = row.DocumentId,
            InvoiceNumber = string.IsNullOrWhiteSpace(row.OriginalDocumentNo)
                ? "INV-" + row.OriginalSaleId
                : row.OriginalDocumentNo,
            CreatedUtc = row.CreatedUtc,
            Reason = row.Reason,
            Status = row.Status,
            CreditAmount = creditByReturn.GetValueOrDefault(row.DocumentId),
            CurrencyCode = row.CurrencyCode
        }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Profile()
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        return View(await BuildProfileViewModelAsync(customer));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(CustomerPortalProfileViewModel model)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        if (!customer.IsActive)
            return Forbid();

        ModelState.Remove(nameof(model.Email));
        ModelState.Remove(nameof(model.CreditLimit));
        ModelState.Remove(nameof(model.DueBalance));
        ModelState.Remove(nameof(model.IsReadOnly));

        if (!string.IsNullOrWhiteSpace(model.Phone) && !ValidationRules.IsValidPhone(model.Phone))
            ModelState.AddModelError(nameof(model.Phone), ValidationRules.PhoneErrorMessage);

        if (string.IsNullOrWhiteSpace(model.Name))
            ModelState.AddModelError(nameof(model.Name), "Name is required.");

        if (!ModelState.IsValid)
        {
            var current = await BuildProfileViewModelAsync(customer);
            model.Email = current.Email;
            model.CreditLimit = current.CreditLimit;
            model.DueBalance = current.DueBalance;
            return View(model);
        }

        customer.Name = model.Name.Trim();
        customer.Phone = string.IsNullOrWhiteSpace(model.Phone) ? null : model.Phone.Trim();
        customer.Address = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim();
        await _db.SaveChangesAsync();

        var user = await _userManager.GetUserAsync(User);
        if (user != null)
        {
            var profile = await _db.UserProfiles.SingleOrDefaultAsync(x => x.UserId == user.Id);
            if (profile != null)
            {
                profile.DisplayName = customer.Name;
                await _db.SaveChangesAsync();
            }
        }

        TempData["SuccessMessage"] = "Your contact details were updated.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpGet]
    public IActionResult ChangePassword() => View(new CustomerChangePasswordViewModel());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(CustomerChangePasswordViewModel model)
    {
        var customer = await GetLinkedCustomerAsync();
        if (customer == null)
            return Forbid();

        if (!ModelState.IsValid)
            return View(model);

        var user = await _userManager.GetUserAsync(User);
        if (user == null)
            return Challenge();

        var result = await _userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View(model);
        }

        var profile = await _db.UserProfiles.SingleOrDefaultAsync(x => x.UserId == user.Id);
        if (profile != null)
        {
            profile.MustChangePassword = false;
            await _db.SaveChangesAsync();
        }

        await _signInManager.RefreshSignInAsync(user);
        TempData["SuccessMessage"] = "Your password was changed successfully.";
        return RedirectToAction(nameof(Profile));
    }

    private async Task<List<CustomerReturnRequestLineViewModel>> LoadReturnableLinesAsync(long saleId)
    {
        var saleLines = await _db.SaleLines.AsNoTracking()
            .Where(x => x.DocumentId == saleId)
            .OrderBy(x => x.LineId)
            .ToListAsync();
        var remaining = await GetReturnableQuantitiesAsync(saleId);
        return saleLines.Select(line => new CustomerReturnRequestLineViewModel
        {
            SaleLineId = line.LineId,
            ProductName = line.ProductNameSnapshot,
            Unit = line.UnitSnapshot,
            SoldQuantity = line.Quantity,
            ReturnableQuantity = remaining.GetValueOrDefault(line.LineId)
        }).Where(x => x.ReturnableQuantity > 0).ToList();
    }

    private async Task<Dictionary<long, decimal>> GetReturnableQuantitiesAsync(long saleId)
    {
        var sold = await _db.SaleBatchAllocations.AsNoTracking()
            .Where(x => x.SaleId == saleId)
            .GroupBy(x => x.SaleLineId)
            .Select(g => new { SaleLineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.SaleLineId, x => x.Quantity);

        var used = await (
            from returnLine in _db.SalesReturnLines.AsNoTracking()
            join allocation in _db.SaleBatchAllocations.AsNoTracking()
                on returnLine.OriginalAllocationId equals allocation.AllocationId
            join salesReturn in _db.SalesReturns.AsNoTracking()
                on returnLine.DocumentId equals salesReturn.DocumentId
            join returnDocument in _db.Documents.AsNoTracking()
                on salesReturn.DocumentId equals returnDocument.DocumentId
            where salesReturn.OriginalSaleId == saleId &&
                  (returnDocument.Status == "Draft" || returnDocument.Status == "Posted")
            group returnLine by allocation.SaleLineId into g
            select new { SaleLineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.SaleLineId, x => x.Quantity);

        var pendingRequests = await (
            from requestLine in _db.CustomerReturnRequestLines.AsNoTracking()
            join request in _db.CustomerReturnRequests.AsNoTracking()
                on requestLine.CustomerReturnRequestId equals request.CustomerReturnRequestId
            where request.OriginalSaleId == saleId && request.Status == "Submitted"
            group requestLine by requestLine.OriginalSaleLineId into g
            select new { SaleLineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.SaleLineId, x => x.Quantity);

        return sold.ToDictionary(
            x => x.Key,
            x => Math.Max(0m, x.Value - used.GetValueOrDefault(x.Key) - pendingRequests.GetValueOrDefault(x.Key)));
    }

    private static bool ValidReturnQuantity(decimal quantity, Product product) =>
        quantity > 0 &&
        ValidationRules.HasValidScale(quantity, product.QuantityScale) &&
        ValidationRules.HasValidIncrement(quantity, product.QuantityIncrement);

    private async Task<decimal> GetInvoiceDueAsync(Sale sale, Document saleDocument)
    {
        var posting = await _db.Postings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.DocumentId == sale.DocumentId && x.VersionNo == saleDocument.CurrentVersionNo);
        if (posting == null)
            return decimal.Round(sale.TotalAmount, 2, MidpointRounding.AwayFromZero);

        var invoiceEntry = await _db.AccountEntries.AsNoTracking().SingleOrDefaultAsync(x =>
            x.PostingId == posting.PostingId && x.CustomerId == sale.CustomerId &&
            x.EntryKind == "CustomerInvoice" && x.Side == "Debit");
        if (invoiceEntry == null)
            return decimal.Round(sale.TotalAmount, 2, MidpointRounding.AwayFromZero);

        var allocated = await _db.AccountAllocations.AsNoTracking()
            .Where(x => x.DebitEntryId == invoiceEntry.AccountEntryId &&
                        x.ReversesAllocationId == null &&
                        !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
            .SumAsync(x => (decimal?)x.Amount) ?? 0m;
        return Math.Max(0m, decimal.Round(invoiceEntry.Amount - allocated, 2, MidpointRounding.AwayFromZero));
    }

    private async Task LoadOrderRequestProductsAsync()
    {
        ViewBag.Products = await _db.Products.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new CustomerPortalProductViewModel
            {
                ProductId = x.ProductId,
                Name = x.Name,
                Unit = x.BaseUnit,
                SellingPrice = x.SellingUnitPrice
            }).ToListAsync();
    }

    private static int NormalizePage(int page, int totalItems, int pageSize)
    {
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize));
        return Math.Clamp(page, 1, totalPages);
    }

    private void SetPagination(
        int page,
        int pageSize,
        int totalItems,
        string action,
        Dictionary<string, string>? routeValues = null)
    {
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems,
            Controller = "CustomerPortal",
            Action = action,
            RouteValues = routeValues ?? new Dictionary<string, string>()
        };
    }

    private async Task<Customer?> GetLinkedCustomerAsync()
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return null;

        var profile = await _db.UserProfiles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId && x.IsActive);
        if (profile == null)
            return null;

        var customer = await _db.Customers.SingleOrDefaultAsync(x => x.UserId == userId);
        if (customer != null)
            return customer;

        var identity = await _userManager.FindByIdAsync(userId.ToString());
        if (identity == null)
            return null;

        await using var transaction = await _db.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            // Recheck inside the transaction so simultaneous first visits cannot
            // create multiple customer records for the same portal identity.
            customer = await _db.Customers.SingleOrDefaultAsync(x => x.UserId == userId);
            if (customer != null)
            {
                await transaction.CommitAsync();
                return customer;
            }

            // Never infer ownership of an existing business customer from an
            // unverified Identity email. A matching record must be linked by staff.
            var normalizedEmail = identity.Email?.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(normalizedEmail) &&
                await _db.Customers.AsNoTracking().AnyAsync(x =>
                    x.Email != null && x.Email.ToUpper() == normalizedEmail))
            {
                await transaction.RollbackAsync();
                TempData["ErrorMessage"] =
                    "Your login matches an existing business customer record that is not linked to this account. Please contact the business Owner or Manager to verify and link your portal access.";
                return null;
            }

            customer = new Customer
            {
                Name = string.IsNullOrWhiteSpace(profile.DisplayName)
                    ? identity.Email ?? identity.UserName ?? "Customer"
                    : profile.DisplayName,
                Email = identity.Email,
                CreditLimit = 0m,
                IsWalkIn = false,
                IsActive = true,
                UserId = userId
            };

            await _db.Customers.AddAsync(customer);
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return customer;
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync();

            // Another request may have completed the one-to-one link first.
            if (customer != null && _db.Entry(customer).State != EntityState.Detached)
                _db.Entry(customer).State = EntityState.Detached;

            return await _db.Customers.SingleOrDefaultAsync(x => x.UserId == userId);
        }
    }

    private async Task<CustomerPortalProfileViewModel> BuildProfileViewModelAsync(Customer customer)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var accountEntries = await _db.AccountEntries.AsNoTracking()
            .Where(x => x.CustomerId == customer.CustomerId)
            .ToListAsync();

        var dueBalance = accountEntries.Sum(entry =>
            entry.Side.Equals("Debit", StringComparison.OrdinalIgnoreCase) ? entry.Amount :
            entry.Side.Equals("Credit", StringComparison.OrdinalIgnoreCase) ? -entry.Amount : 0m);

        return new CustomerPortalProfileViewModel
        {
            Name = customer.Name,
            Email = customer.Email ?? string.Empty,
            Phone = customer.Phone ?? string.Empty,
            Address = customer.Address,
            CreditLimit = customer.CreditLimit,
            DueBalance = dueBalance,
            IsReadOnly = !customer.IsActive
        };
    }
}
