using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class WarehouseController : Controller
{
    private readonly IWarehouseFacade _warehouseFacade;

    public WarehouseController(IWarehouseFacade warehouseFacade)
    {
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index(bool includeInactive = false, int page = 1)
    {
        var warehouses = (await _warehouseFacade.GetWarehousesAsync(includeInactive))
            .OrderBy(x => x.Name)
            .ToList();
        const int pageSize = 15;
        var totalWarehouses = warehouses.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalWarehouses / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        ViewBag.IncludeInactive = includeInactive;
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalWarehouses,
            Controller = "Warehouse",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["includeInactive"] = includeInactive.ToString().ToLowerInvariant()
            }
        };
        return View(warehouses.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpGet]
    public IActionResult Create()
    {
        return View(new WarehouseFormViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(WarehouseFormViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var code = model.Code.Trim().ToUpperInvariant();
        var existing = await _warehouseFacade.GetWarehousesAsync(includeInactive: true);
        if (existing.Any(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))
        {
            ModelState.AddModelError(nameof(model.Code), "A warehouse with this code already exists.");
            return View(model);
        }

        await _warehouseFacade.AddWarehouseAsync(new Warehouse
        {
            Code = code,
            Name = model.Name.Trim(),
            Address = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim(),
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        });

        TempData["SuccessMessage"] = "Warehouse created successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var warehouse = await _warehouseFacade.GetWarehouseByIdAsync(id);
        if (warehouse == null)
            return NotFound();

        return View(new WarehouseFormViewModel
        {
            WarehouseId = warehouse.WarehouseId,
            Code = warehouse.Code,
            Name = warehouse.Name,
            Address = warehouse.Address,
            IsActive = warehouse.IsActive
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, WarehouseFormViewModel model)
    {
        if (id != model.WarehouseId)
            return BadRequest();

        var warehouse = await _warehouseFacade.GetWarehouseByIdAsync(id);
        if (warehouse == null)
            return NotFound();

        if (!ModelState.IsValid)
            return View(model);

        var code = model.Code.Trim().ToUpperInvariant();
        var duplicate = (await _warehouseFacade.GetWarehousesAsync(includeInactive: true))
            .Any(x => x.WarehouseId != id && x.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

        if (duplicate)
        {
            ModelState.AddModelError(nameof(model.Code), "A warehouse with this code already exists.");
            return View(model);
        }

        if (warehouse.IsActive && !model.IsActive)
        {
            var activeWarehouses = await _warehouseFacade.GetWarehousesAsync();
            if (activeWarehouses.Count <= 1)
                ModelState.AddModelError(nameof(model.IsActive), "At least one active warehouse must remain.");

            var assignedUsers = await _warehouseFacade.GetAssignedUserIdsForWarehouseAsync(id);
            if (assignedUsers.Count > 0)
                ModelState.AddModelError(nameof(model.IsActive), "Reassign all users from this warehouse before deactivating it.");
        }

        if (!ModelState.IsValid)
            return View(model);

        warehouse.Code = code;
        warehouse.Name = model.Name.Trim();
        warehouse.Address = string.IsNullOrWhiteSpace(model.Address) ? null : model.Address.Trim();
        warehouse.IsActive = model.IsActive;

        if (!await _warehouseFacade.UpdateWarehouseAsync(warehouse))
            return NotFound();

        TempData["SuccessMessage"] = "Warehouse updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(long id)
    {
        var warehouse = await _warehouseFacade.GetWarehouseByIdAsync(id);
        if (warehouse == null)
            return NotFound();

        if (warehouse.IsActive)
        {
            var activeWarehouses = await _warehouseFacade.GetWarehousesAsync();
            if (activeWarehouses.Count <= 1)
            {
                TempData["ErrorMessage"] = "At least one active warehouse must remain.";
                return RedirectToAction(nameof(Index));
            }

            var assignedUsers = await _warehouseFacade.GetAssignedUserIdsForWarehouseAsync(id);
            if (assignedUsers.Count > 0)
            {
                TempData["ErrorMessage"] = "Reassign all users from this warehouse before deactivating it.";
                return RedirectToAction(nameof(Index));
            }
        }

        warehouse.IsActive = !warehouse.IsActive;
        if (!await _warehouseFacade.UpdateWarehouseAsync(warehouse))
            return NotFound();

        TempData["SuccessMessage"] = warehouse.IsActive
            ? "Warehouse activated."
            : "Warehouse deactivated. Historical stock and transaction records were preserved.";

        return RedirectToAction(nameof(Index));
    }
}
