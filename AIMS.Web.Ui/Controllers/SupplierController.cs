using System.Globalization;
using System.Security.Claims;
﻿using AIMS.Entities;
using AIMS.DataAccess;
using AIMS.Web.Ui.Models;
using Microsoft.EntityFrameworkCore;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class SupplierController : Controller
{
    private readonly ISupplierFacade _supplierFacade;
    private readonly ApplicationDbContext _db;
    private readonly IWarehouseFacade _warehouseFacade;

    public SupplierController(
        ISupplierFacade supplierFacade,
        ApplicationDbContext db,
        IWarehouseFacade warehouseFacade)
    {
        _supplierFacade = supplierFacade;
        _db = db;
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, int page = 1)
    {
        var allSuppliers = await _supplierFacade.GetSuppliersAsync();
        var suppliers = allSuppliers.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            suppliers = suppliers.Where(s =>
                (s.Name ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (s.ContactName ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (s.Email ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (s.Phone ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase))
            suppliers = suppliers.Where(s => s.IsActive);
        else if (string.Equals(status, "Inactive", StringComparison.OrdinalIgnoreCase))
            suppliers = suppliers.Where(s => !s.IsActive);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.SelectedStatus = status ?? "All";
        ViewBag.TotalSuppliers = allSuppliers.Count;
        ViewBag.ActiveSuppliers = allSuppliers.Count(s => s.IsActive);
        ViewBag.InactiveSuppliers = allSuppliers.Count(s => !s.IsActive);

        const int pageSize = 15;
        var orderedSuppliers = suppliers.OrderBy(s => s.Name).ToList();
        var totalSuppliers = orderedSuppliers.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalSuppliers / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);
        ViewBag.FilteredSuppliers = totalSuppliers;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalSuppliers,
            Controller = "Supplier",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = status ?? "All"
            }
        };

        return View(orderedSuppliers.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Details(long id, int receiptsPage = 1, int paymentsPage = 1)
    {
        var supplier = await _supplierFacade.GetSupplierByIdAsync(id);
        if (supplier == null)
            return NotFound();

        var allowedWarehouseIds = User.IsInRole("Owner")
            ? (await _warehouseFacade.GetWarehousesAsync(includeInactive: true)).Select(x => x.WarehouseId).ToHashSet()
            : (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var managerId) && managerId != Guid.Empty
                ? (await _warehouseFacade.GetAssignedWarehouseIdsAsync(managerId)).ToHashSet()
                : new HashSet<long>());

        var receiptEntries = await (
            from entry in _db.AccountEntries.AsNoTracking()
            join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
            join document in _db.Documents.AsNoTracking() on posting.DocumentId equals document.DocumentId
            join receipt in _db.GoodsReceipts.AsNoTracking() on document.DocumentId equals receipt.DocumentId
            join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
            where entry.SupplierId == id && entry.EntryKind == "SupplierReceipt" &&
                  entry.Side == "Credit" &&
                  (document.Status == "Posted" || document.Status == "Reversed") &&
                  allowedWarehouseIds.Contains(order.WarehouseId)
            orderby posting.PostedUtc descending, entry.AccountEntryId descending
            select new
            {
                EntryId = entry.AccountEntryId,
                document.DocumentId,
                DocumentNo = document.DocumentNo ?? ("GRN-" + document.DocumentId),
                document.CurrencyCode,
                document.Status,
                entry.Amount,
                posting.PostedUtc
            }).ToListAsync();

        var receiptEntryIds = receiptEntries.Select(x => x.EntryId).ToArray();
        var receiptAllocations = receiptEntryIds.Length == 0
            ? new Dictionary<long, decimal>()
            : await _db.AccountAllocations.AsNoTracking()
                .Where(x => receiptEntryIds.Contains(x.CreditEntryId) &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .GroupBy(x => x.CreditEntryId)
                .Select(g => new { EntryId = g.Key, Amount = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.EntryId, x => x.Amount);

        var receiptRows = receiptEntries.Select(x =>
        {
            var allocated = receiptAllocations.GetValueOrDefault(x.EntryId);
            var outstanding = Math.Max(0m, decimal.Round(x.Amount - allocated, 2, MidpointRounding.AwayFromZero));
            return new SupplierLedgerReceiptRowViewModel
            {
                DocumentId = x.DocumentId,
                DocumentNo = x.DocumentNo,
                CurrencyCode = x.CurrencyCode,
                Status = x.Status,
                PostedUtc = x.PostedUtc,
                ReceiptAmount = x.Amount,
                AllocatedAmount = allocated,
                OutstandingAmount = outstanding
            };
        }).ToList();

        var supplierPayments = await (
            from payment in _db.Payments.AsNoTracking()
            join document in _db.Documents.AsNoTracking() on payment.DocumentId equals document.DocumentId
            join posting in _db.Postings.AsNoTracking()
                on new { payment.DocumentId, VersionNo = document.CurrentVersionNo }
                equals new { DocumentId = posting.DocumentId, posting.VersionNo }
            join entry in _db.AccountEntries.AsNoTracking() on posting.PostingId equals entry.PostingId
            where payment.SupplierId == id && payment.PaymentKind == "SupplierPayment" &&
                  entry.SupplierId == id && entry.EntryKind == "SupplierPayment" &&
                  entry.Side == "Debit" && (document.Status == "Paid" || document.Status == "Reversed")
            orderby posting.PostedUtc descending, payment.DocumentId descending
            select new
            {
                payment.DocumentId,
                DocumentNo = document.DocumentNo ?? ("PAY-" + document.DocumentId),
                document.CurrencyCode,
                document.Status,
                payment.Amount,
                payment.Method,
                payment.ExternalReference,
                posting.PostedUtc,
                SettlementEntryId = entry.AccountEntryId
            }).ToListAsync();

        var settlementEntryIds = supplierPayments.Select(x => x.SettlementEntryId).ToArray();
        if (!User.IsInRole("Owner") && settlementEntryIds.Length > 0)
        {
            var paymentAllocations = await _db.AccountAllocations.AsNoTracking()
                .Where(x => settlementEntryIds.Contains(x.DebitEntryId))
                .Select(x => new { x.DebitEntryId, x.CreditEntryId })
                .ToListAsync();
            var sourceCreditIds = paymentAllocations.Select(x => x.CreditEntryId).Distinct().ToArray();
            var sourceWarehouseRows = await (
                from entry in _db.AccountEntries.AsNoTracking()
                join posting in _db.Postings.AsNoTracking() on entry.PostingId equals posting.PostingId
                join sourceDocument in _db.Documents.AsNoTracking() on posting.DocumentId equals sourceDocument.DocumentId
                join receipt in _db.GoodsReceipts.AsNoTracking() on sourceDocument.DocumentId equals receipt.DocumentId
                join order in _db.PurchaseOrders.AsNoTracking() on receipt.PurchaseOrderId equals order.DocumentId
                where sourceCreditIds.Contains(entry.AccountEntryId) &&
                      entry.SupplierId == id && entry.EntryKind == "SupplierReceipt"
                select new { entry.AccountEntryId, order.WarehouseId })
                .ToListAsync();
            var sourceWarehouseByEntry = sourceWarehouseRows.ToDictionary(x => x.AccountEntryId, x => x.WarehouseId);

            supplierPayments = supplierPayments.Where(payment =>
            {
                var allocations = paymentAllocations
                    .Where(x => x.DebitEntryId == payment.SettlementEntryId)
                    .ToList();
                return allocations.Count > 0 &&
                       allocations.All(x =>
                           sourceWarehouseByEntry.TryGetValue(x.CreditEntryId, out var warehouseId) &&
                           allowedWarehouseIds.Contains(warehouseId));
            }).ToList();
            settlementEntryIds = supplierPayments.Select(x => x.SettlementEntryId).ToArray();
        }

        var settlementAllocations = settlementEntryIds.Length == 0
            ? new Dictionary<long, decimal>()
            : await _db.AccountAllocations.AsNoTracking()
                .Where(x => settlementEntryIds.Contains(x.DebitEntryId) &&
                            x.ReversesAllocationId == null &&
                            !_db.AccountAllocations.Any(reversal => reversal.ReversesAllocationId == x.AllocationId))
                .GroupBy(x => x.DebitEntryId)
                .Select(g => new { EntryId = g.Key, Amount = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.EntryId, x => x.Amount);

        var paymentRows = supplierPayments.Select(x => new SupplierLedgerPaymentRowViewModel
        {
            DocumentId = x.DocumentId,
            DocumentNo = x.DocumentNo,
            CurrencyCode = x.CurrencyCode,
            PostedUtc = x.PostedUtc,
            Amount = x.Amount,
            AllocatedAmount = settlementAllocations.GetValueOrDefault(x.SettlementEntryId),
            Method = x.Method,
            Status = x.Status,
            Reference = x.ExternalReference
        }).ToList();

        var totalReceipts = receiptRows.Sum(x => x.ReceiptAmount);
        var totalReversed = receiptRows.Where(x => x.Status == "Reversed").Sum(x => x.ReceiptAmount);
        var outstanding = receiptRows.Sum(x => x.OutstandingAmount);
        var totalPaid = paymentRows.Sum(x => x.AllocatedAmount);

        const int pageSize = 15;
        var totalReceiptRows = receiptRows.Count;
        var totalPaymentRows = paymentRows.Count;
        var receiptTotalPages = Math.Max(1, (int)Math.Ceiling(totalReceiptRows / (double)pageSize));
        var paymentTotalPages = Math.Max(1, (int)Math.Ceiling(totalPaymentRows / (double)pageSize));
        receiptsPage = Math.Clamp(receiptsPage, 1, receiptTotalPages);
        paymentsPage = Math.Clamp(paymentsPage, 1, paymentTotalPages);

        ViewBag.TotalReceiptRows = totalReceiptRows;
        ViewBag.TotalPaymentRows = totalPaymentRows;
        ViewBag.ReceiptsPagination = new PaginationViewModel
        {
            Page = receiptsPage,
            PageSize = pageSize,
            TotalItems = totalReceiptRows,
            Controller = "Supplier",
            Action = nameof(Details),
            PageParameterName = "receiptsPage",
            RouteValues = new Dictionary<string, string>
            {
                ["id"] = id.ToString(CultureInfo.InvariantCulture),
                ["paymentsPage"] = paymentsPage.ToString(CultureInfo.InvariantCulture)
            }
        };
        ViewBag.PaymentsPagination = new PaginationViewModel
        {
            Page = paymentsPage,
            PageSize = pageSize,
            TotalItems = totalPaymentRows,
            Controller = "Supplier",
            Action = nameof(Details),
            PageParameterName = "paymentsPage",
            RouteValues = new Dictionary<string, string>
            {
                ["id"] = id.ToString(CultureInfo.InvariantCulture),
                ["receiptsPage"] = receiptsPage.ToString(CultureInfo.InvariantCulture)
            }
        };

        return View(new SupplierLedgerViewModel
        {
            Supplier = supplier,
            Receipts = receiptRows.Skip((receiptsPage - 1) * pageSize).Take(pageSize).ToList(),
            Payments = paymentRows.Skip((paymentsPage - 1) * pageSize).Take(pageSize).ToList(),
            TotalReceipts = totalReceipts,
            TotalReversed = totalReversed,
            TotalPaid = totalPaid,
            Outstanding = outstanding
        });
    }

    [HttpGet]
    public IActionResult Create()
    {
        return View(new Supplier
        {
            IsActive = true,
            PaymentTermsDays = 0
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Supplier supplier)
    {
        ModelState.Remove(nameof(Supplier.SupplierId));
        ModelState.Remove(nameof(Supplier.RowVersion));
        ValidateSupplier(supplier);

        if (!ModelState.IsValid)
            return View(supplier);

        supplier.Name = supplier.Name.Trim();
        supplier.ContactName = Clean(supplier.ContactName);
        supplier.Email = Clean(supplier.Email);
        supplier.Phone = Clean(supplier.Phone);
        supplier.Address = Clean(supplier.Address);

        await _supplierFacade.AddSupplierAsync(supplier);
        TempData["SuccessMessage"] = "Supplier created successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var supplier = await _supplierFacade.GetSupplierByIdAsync(id);
        if (supplier == null)
            return NotFound();

        return View(supplier);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, Supplier supplier)
    {
        if (id != supplier.SupplierId)
            return BadRequest();

        ModelState.Remove(nameof(Supplier.RowVersion));
        ValidateSupplier(supplier);

        if (!ModelState.IsValid)
            return View(supplier);

        // Load the tracked entity through the facade, then copy only editable fields.
        var existing = await _supplierFacade.GetSupplierByIdAsync(id);
        if (existing == null)
            return NotFound();

        existing.Name = supplier.Name.Trim();
        existing.ContactName = Clean(supplier.ContactName);
        existing.Email = Clean(supplier.Email);
        existing.Phone = Clean(supplier.Phone);
        existing.Address = Clean(supplier.Address);
        existing.PaymentTermsDays = supplier.PaymentTermsDays;
        existing.ConfiguredLeadTimeDays = supplier.ConfiguredLeadTimeDays;
        existing.IsActive = supplier.IsActive;

        if (!await _supplierFacade.UpdateSupplierAsync(existing))
            return NotFound();

        TempData["SuccessMessage"] = "Supplier updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(long id)
    {
        var supplier = await _supplierFacade.GetSupplierByIdAsync(id);
        if (supplier == null)
            return NotFound();

        supplier.IsActive = !supplier.IsActive;
        if (!await _supplierFacade.UpdateSupplierAsync(supplier))
            return NotFound();

        TempData["SuccessMessage"] = supplier.IsActive
            ? "Supplier activated successfully."
            : "Supplier deactivated successfully.";

        return RedirectToAction(nameof(Index));
    }

    private void ValidateSupplier(Supplier supplier)
    {
        if (string.IsNullOrWhiteSpace(supplier.Name))
            ModelState.AddModelError(nameof(Supplier.Name), "Supplier name is required.");
        else if (supplier.Name.Trim().Length > 200)
            ModelState.AddModelError(nameof(Supplier.Name), "Supplier name cannot exceed 200 characters.");

        var contactName = Clean(supplier.ContactName);
        if (contactName != null && contactName.Length > 200)
            ModelState.AddModelError(nameof(Supplier.ContactName), "Contact person cannot exceed 200 characters.");

        var email = Clean(supplier.Email);
        if (email != null)
        {
            if (email.Length > 256)
                ModelState.AddModelError(nameof(Supplier.Email), "Email address cannot exceed 256 characters.");
            else if (!ValidationRules.IsValidEmail(email))
                ModelState.AddModelError(nameof(Supplier.Email), ValidationRules.EmailErrorMessage);
        }

        var phone = Clean(supplier.Phone);
        if (phone != null && !ValidationRules.IsValidPhone(phone))
            ModelState.AddModelError(nameof(Supplier.Phone), ValidationRules.PhoneErrorMessage);

        var address = Clean(supplier.Address);
        if (address != null && address.Length > 500)
            ModelState.AddModelError(nameof(Supplier.Address), "Address cannot exceed 500 characters.");

        if (supplier.PaymentTermsDays < 0)
            ModelState.AddModelError(nameof(Supplier.PaymentTermsDays), "Payment terms days cannot be negative.");
        else if (supplier.PaymentTermsDays > 3650)
            ModelState.AddModelError(nameof(Supplier.PaymentTermsDays), "Payment terms days cannot exceed 3650.");

        if (supplier.ConfiguredLeadTimeDays.HasValue)
        {
            if (supplier.ConfiguredLeadTimeDays.Value < 0)
                ModelState.AddModelError(nameof(Supplier.ConfiguredLeadTimeDays), "Configured lead time days cannot be negative.");
            else if (supplier.ConfiguredLeadTimeDays.Value > 3650)
                ModelState.AddModelError(nameof(Supplier.ConfiguredLeadTimeDays), "Configured lead time days cannot exceed 3650.");
        }
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
