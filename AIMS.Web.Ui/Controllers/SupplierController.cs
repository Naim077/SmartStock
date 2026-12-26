using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class SupplierController : Controller
{
    private readonly ISupplierFacade _supplierFacade;

    public SupplierController(ISupplierFacade supplierFacade)
    {
        _supplierFacade = supplierFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status)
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

        return View(suppliers.OrderBy(s => s.Name).ToList());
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
