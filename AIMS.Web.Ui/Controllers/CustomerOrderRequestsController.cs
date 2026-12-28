using System.Data;
using System.Security.Claims;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager,Sales Staff")]
public sealed class CustomerOrderRequestsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouses;

    public CustomerOrderRequestsController(ApplicationDbContext db, IWarehouseFacade warehouses)
    {
        _db = db;
        _warehouses = warehouses;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? status, int page = 1)
    {
        status = string.IsNullOrWhiteSpace(status) ? "Submitted" : status;
        const int pageSize = 10;
        var requestQuery = _db.CustomerOrderRequests.AsNoTracking()
            .Where(x => string.IsNullOrWhiteSpace(status) || status == "All" || x.Status == status);
        var totalRequests = await requestQuery.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalRequests / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        var requests = await requestQuery
            .OrderByDescending(x => x.CreatedUtc)
            .ThenByDescending(x => x.CustomerOrderRequestId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalRequests,
            Controller = "CustomerOrderRequests",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string> { ["status"] = status ?? "Submitted" }
        };

        var ids = requests.Select(x => x.CustomerOrderRequestId).ToArray();
        var customerIds = requests.Select(x => x.CustomerId).Distinct().ToArray();
        var customers = await _db.Customers.AsNoTracking()
            .Where(x => customerIds.Contains(x.CustomerId))
            .ToDictionaryAsync(x => x.CustomerId);
        var lines = await _db.CustomerOrderRequestLines.AsNoTracking()
            .Where(x => ids.Contains(x.CustomerOrderRequestId))
            .OrderBy(x => x.LineNumber)
            .ToListAsync();

        ViewBag.SelectedStatus = status ?? "Submitted";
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
                CustomerName = customers.GetValueOrDefault(request.CustomerId)?.Name ?? $"Customer #{request.CustomerId}",
                RequestId = request.CustomerOrderRequestId,
                CreatedUtc = request.CreatedUtc,
                Status = request.Status,
                RejectionReason = request.RejectionReason,
                ConvertedSaleId = request.ConvertedSaleId,
                CurrencyCode = request.CurrencyCode,
                RequestedTotal = requestLines.Sum(x => Money(x.Quantity * x.UnitPriceAtSubmission)),
                Lines = requestLines
            };
        }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Convert(long id)
    {
        var request = await _db.CustomerOrderRequests.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CustomerOrderRequestId == id);
        if (request == null)
            return NotFound();
        if (request.Status == "Converted" && request.ConvertedSaleId.HasValue)
            return RedirectToAction("Edit", "Sales", new { id = request.ConvertedSaleId.Value });
        if (request.Status != "Submitted")
            return Conflict("Only submitted order requests can be converted.");

        var customer = await _db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CustomerId == request.CustomerId && x.IsActive);
        if (customer == null)
            return Conflict("The linked customer is no longer active.");

        var lines = await _db.CustomerOrderRequestLines.AsNoTracking()
            .Where(x => x.CustomerOrderRequestId == id)
            .OrderBy(x => x.LineNumber)
            .ToListAsync();
        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var products = await _db.Products.AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId);

        var model = new CustomerOrderRequestConvertViewModel
        {
            RequestId = id,
            CustomerName = customer.Name,
            CurrencyCode = request.CurrencyCode,
            Lines = lines.Select(line =>
            {
                var product = products.GetValueOrDefault(line.ProductId);
                return new CustomerOrderRequestConvertLineViewModel
                {
                    ProductName = line.ProductNameSnapshot,
                    Unit = line.UnitSnapshot,
                    Quantity = line.Quantity,
                    PriceAtSubmission = line.UnitPriceAtSubmission,
                    CurrentPrice = product?.SellingUnitPrice ?? 0m
                };
            }).ToList()
        };

        await LoadWarehousesAsync(model);
        if (model.Lines.Any(x => !products.Values.Any(p => p.Name == x.ProductName)))
            TempData["ErrorMessage"] = "One or more products are no longer active. Review the request before conversion.";
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Convert(CustomerOrderRequestConvertViewModel model)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();

        var allowedWarehouses = await GetAccessibleWarehousesAsync();
        var warehouse = allowedWarehouses.SingleOrDefault(x => x.WarehouseId == model.WarehouseId);
        if (warehouse == null)
        {
            ModelState.AddModelError(nameof(model.WarehouseId), "Select a warehouse assigned to your account.");
            await LoadWarehousesAsync(model);
            return View(model);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var request = await _db.CustomerOrderRequests.FromSqlInterpolated(
                $"SELECT * FROM [ss].[CustomerOrderRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerOrderRequestId] = {model.RequestId}")
                .SingleOrDefaultAsync();
            if (request == null)
            {
                await tx.RollbackAsync();
                return NotFound();
            }
            if (request.Status == "Converted" && request.ConvertedSaleId.HasValue)
            {
                await tx.CommitAsync();
                return RedirectToAction("Edit", "Sales", new { id = request.ConvertedSaleId.Value });
            }
            if (request.Status != "Submitted")
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "This order request has already been reviewed.";
                return RedirectToAction(nameof(Index));
            }

            var customer = await _db.Customers.SingleOrDefaultAsync(x =>
                x.CustomerId == request.CustomerId && x.IsActive);
            if (customer == null)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "The linked customer is no longer active.";
                return RedirectToAction(nameof(Index));
            }

            var requestLines = await _db.CustomerOrderRequestLines
                .Where(x => x.CustomerOrderRequestId == request.CustomerOrderRequestId)
                .OrderBy(x => x.LineNumber)
                .ToListAsync();
            if (requestLines.Count == 0 || requestLines.Count > 100)
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "The order request does not contain a valid number of lines.";
                return RedirectToAction(nameof(Index));
            }

            var productIds = requestLines.Select(x => x.ProductId).Distinct().ToArray();
            var products = await _db.Products
                .Where(x => productIds.Contains(x.ProductId) && x.IsActive)
                .ToDictionaryAsync(x => x.ProductId);
            if (products.Count != productIds.Length ||
                requestLines.Any(x => x.Quantity <= 0 ||
                    !products.TryGetValue(x.ProductId, out var product) ||
                    !ValidQuantity(x.Quantity, product)))
            {
                await tx.RollbackAsync();
                TempData["ErrorMessage"] = "One or more products are inactive or have invalid quantities. The request was not converted.";
                return RedirectToAction(nameof(Index));
            }

            var now = DateTime.UtcNow;
            var document = new Document
            {
                DocumentKind = "Sale",
                Status = "Draft",
                CurrentVersionNo = 1,
                CurrencyCode = request.CurrencyCode,
                CreatedByUserId = actor,
                CreatedUtc = now
            };
            _db.Documents.Add(document);
            await _db.SaveChangesAsync();

            var sale = new Sale
            {
                DocumentId = document.DocumentId,
                CustomerId = customer.CustomerId,
                WarehouseId = model.WarehouseId,
                CustomerNameSnapshot = customer.Name,
                InvoiceDiscountAmount = 0m,
                TotalAmount = requestLines.Sum(line =>
                    Money(line.Quantity * products[line.ProductId].SellingUnitPrice))
            };
            _db.Sales.Add(sale);

            short lineNumber = 1;
            foreach (var requestLine in requestLines)
            {
                var product = products[requestLine.ProductId];
                var unitPrice = Money(product.SellingUnitPrice);
                var gross = Money(requestLine.Quantity * unitPrice);
                var documentLine = new DocumentLine
                {
                    DocumentId = document.DocumentId,
                    LineNumber = lineNumber++,
                    ProductId = product.ProductId
                };
                _db.DocumentLines.Add(documentLine);
                await _db.SaveChangesAsync();

                _db.SaleLines.Add(new SaleLine
                {
                    LineId = documentLine.LineId,
                    DocumentId = document.DocumentId,
                    ProductId = product.ProductId,
                    ProductNameSnapshot = product.Name,
                    UnitSnapshot = product.BaseUnit,
                    Quantity = requestLine.Quantity,
                    UnitPrice = unitPrice,
                    GrossAmount = gross,
                    ExplicitDiscountAmount = 0m,
                    InvoiceDiscountAllocation = 0m,
                    NetAmount = gross,
                    WacAtPosting = 0m,
                    CogsValue = 0m
                });
            }

            request.Status = "Converted";
            request.ConvertedSaleId = document.DocumentId;
            request.ReviewedByUserId = actor;
            request.ReviewedUtc = now;
            request.UpdatedUtc = now;

            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            TempData["SuccessMessage"] =
                $"Order request converted to draft sale #{document.DocumentId}. Current selling prices were applied; review the draft before confirming stock and credit.";
            return RedirectToAction("Edit", "Sales", new { id = document.DocumentId });
        }
        catch
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "The request could not be converted. No sale or stock change was committed.";
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(long id, string reason)
    {
        var actor = ActorId();
        if (actor == Guid.Empty)
            return Forbid();
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
        {
            TempData["ErrorMessage"] = "A rejection reason of 1 to 1,000 characters is required.";
            return RedirectToAction(nameof(Index));
        }

        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var request = await _db.CustomerOrderRequests.FromSqlInterpolated(
            $"SELECT * FROM [ss].[CustomerOrderRequest] WITH (UPDLOCK, HOLDLOCK) WHERE [CustomerOrderRequestId] = {id}")
            .SingleOrDefaultAsync();
        if (request == null)
        {
            await tx.RollbackAsync();
            return NotFound();
        }
        if (request.Status != "Submitted")
        {
            await tx.RollbackAsync();
            TempData["ErrorMessage"] = "Only a Submitted order request can be rejected.";
            return RedirectToAction(nameof(Index));
        }

        request.Status = "Rejected";
        request.RejectionReason = reason.Trim();
        request.ReviewedByUserId = actor;
        request.ReviewedUtc = DateTime.UtcNow;
        request.UpdatedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        TempData["SuccessMessage"] = "Order request rejected; the customer can see your reason.";
        return RedirectToAction(nameof(Index));
    }

    private async Task LoadWarehousesAsync(CustomerOrderRequestConvertViewModel model)
    {
        var warehouses = await GetAccessibleWarehousesAsync();
        ViewBag.Warehouses = warehouses;
        if (model.WarehouseId == 0)
            model.WarehouseId = warehouses.FirstOrDefault()?.WarehouseId ?? 0;
    }

    private async Task<List<Warehouse>> GetAccessibleWarehousesAsync()
    {
        var warehouses = await _warehouses.GetWarehousesAsync();
        if (User.IsInRole("Owner"))
            return warehouses;
        var actor = ActorId();
        if (actor == Guid.Empty)
            return new List<Warehouse>();
        var assigned = (await _warehouses.GetAssignedWarehouseIdsAsync(actor)).ToHashSet();
        return warehouses.Where(x => assigned.Contains(x.WarehouseId)).ToList();
    }

    private static bool ValidQuantity(decimal quantity, Product product) =>
        quantity > 0 &&
        AIMS.Web.Ui.Validation.ValidationRules.HasValidScale(quantity, product.QuantityScale) &&
        AIMS.Web.Ui.Validation.ValidationRules.HasValidIncrement(quantity, product.QuantityIncrement);

    private Guid ActorId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static decimal Money(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
