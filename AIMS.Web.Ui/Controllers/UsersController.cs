using System.Security.Claims;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class UsersController : Controller
{
    private readonly IUserProfileFacade _profileFacade;
    private readonly UserManager<IdentityUser<Guid>> _userManager;
    private readonly RoleManager<IdentityRole<Guid>> _roleManager;
    private readonly IWarehouseFacade _warehouseFacade;

    public UsersController(
        IUserProfileFacade profileFacade,
        UserManager<IdentityUser<Guid>> userManager,
        RoleManager<IdentityRole<Guid>> roleManager,
        IWarehouseFacade warehouseFacade)
    {
        _profileFacade = profileFacade;
        _userManager = userManager;
        _roleManager = roleManager;
        _warehouseFacade = warehouseFacade;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var profiles = await _profileFacade.GetUserProfilesAsync();
        var identities = _userManager.Users.ToDictionary(x => x.Id);
        var roles = new Dictionary<Guid, string>();
        var emails = new Dictionary<Guid, string>();
        var employeeProfiles = new List<UserProfile>();

        foreach (var profile in profiles)
        {
            if (!identities.TryGetValue(profile.UserId, out var identity))
                continue;

            var assignedRoles = await _userManager.GetRolesAsync(identity);
            // Customer accounts are visible and managed from the Customers module,
            // where their one-to-one customer record is maintained.
            if (assignedRoles.Contains("Customer", StringComparer.OrdinalIgnoreCase))
                continue;

            employeeProfiles.Add(profile);
            emails[profile.UserId] = identity.Email ?? string.Empty;
            roles[profile.UserId] = string.Join(", ", assignedRoles);
        }

        ViewBag.Emails = emails;
        ViewBag.Roles = roles;

        var warehouses = await _warehouseFacade.GetWarehousesAsync();
        var warehouseNames = warehouses.ToDictionary(x => x.WarehouseId, x => x.Name);
        var warehouseAssignments = new Dictionary<Guid, string>();

        foreach (var profile in employeeProfiles)
        {
            var assignmentIds = await _warehouseFacade.GetAssignedWarehouseIdsAsync(profile.UserId);
            warehouseAssignments[profile.UserId] = string.Join(
                ", ",
                assignmentIds.Where(warehouseNames.ContainsKey).Select(id => warehouseNames[id]));
        }

        ViewBag.WarehouseAssignments = warehouseAssignments;
        return View(employeeProfiles.OrderBy(x => x.DisplayName).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Create()
    {
        await LoadRolesAsync();
        return View(new UserFormViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(UserFormViewModel model)
    {
        model.WarehouseIds ??= new List<long>();

        if (string.IsNullOrWhiteSpace(model.Password) || model.Password.Length < 12)
            ModelState.AddModelError(nameof(model.Password), "A password with at least 12 characters is required.");

        if (!string.IsNullOrWhiteSpace(model.Email) &&
            await _userManager.FindByEmailAsync(model.Email.Trim()) != null)
        {
            ModelState.AddModelError(nameof(model.Email), "This email is already registered.");
        }

        if (string.Equals(model.Role, "Customer", StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.Role), "Customer accounts must be created from the Customers module so the login is linked to a customer record.");
        else if (!string.IsNullOrWhiteSpace(model.Role) && !await _roleManager.RoleExistsAsync(model.Role))
            ModelState.AddModelError(nameof(model.Role), "Select a role that exists in the system.");

        await ValidateWarehouseSelectionAsync(model);

        if (!ModelState.IsValid)
        {
            await LoadRolesAsync();
            return View(model);
        }

        var email = model.Email.Trim();
        var user = new IdentityUser<Guid>
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = false,
            LockoutEnabled = true
        };

        var createResult = await _userManager.CreateAsync(user, model.Password!);
        if (!createResult.Succeeded)
        {
            AddIdentityErrors(createResult);
            await LoadRolesAsync();
            return View(model);
        }

        try
        {
            var profile = new UserProfile
            {
                UserId = user.Id,
                DisplayName = model.DisplayName.Trim(),
                IsActive = model.IsActive,
                MustChangePassword = true,
                CreatedUtc = DateTime.UtcNow
            };
            await _profileFacade.AddUserProfileAsync(profile);

            if (!string.IsNullOrWhiteSpace(model.Role))
            {
                var roleResult = await _userManager.AddToRoleAsync(user, model.Role);
                if (!roleResult.Succeeded)
                    throw new InvalidOperationException(string.Join("; ", roleResult.Errors.Select(x => x.Description)));
            }

            if (!await _warehouseFacade.ReplaceAssignmentsForUserAsync(user.Id, model.WarehouseIds))
                throw new InvalidOperationException("The selected warehouse assignments are invalid or inactive.");

            if (!model.IsActive)
                await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);

            TempData["SuccessMessage"] = "User account created successfully.";
            return RedirectToAction(nameof(Index));
        }
        catch
        {
            var createdProfile = await _profileFacade.GetUserProfileByIdAsync(user.Id);
            if (createdProfile != null)
                await _profileFacade.DeleteUserProfileAsync(user.Id);

            await _userManager.DeleteAsync(user);
            ModelState.AddModelError(string.Empty, "The user profile or role could not be saved. The new account was rolled back.");
            await LoadRolesAsync();
            return View(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id)
    {
        var profile = await _profileFacade.GetUserProfileByIdAsync(id);
        var identity = await _userManager.FindByIdAsync(id.ToString());
        if (profile == null || identity == null)
            return NotFound();
        if (await _userManager.IsInRoleAsync(identity, "Customer"))
            return Forbid();

        await LoadRolesAsync();
        var currentRoles = await _userManager.GetRolesAsync(identity);

        return View(new UserFormViewModel
        {
            UserId = id,
            DisplayName = profile.DisplayName,
            Email = identity.Email ?? string.Empty,
            IsActive = profile.IsActive,
            Role = currentRoles.FirstOrDefault(),
            WarehouseIds = await _warehouseFacade.GetAssignedWarehouseIdsAsync(id)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid id, UserFormViewModel model)
    {
        if (id != model.UserId)
            return BadRequest();

        model.WarehouseIds ??= new List<long>();

        var profile = await _profileFacade.GetUserProfileByIdAsync(id);
        var identity = await _userManager.FindByIdAsync(id.ToString());
        if (profile == null || identity == null)
            return NotFound();
        if (await _userManager.IsInRoleAsync(identity, "Customer"))
            return Forbid();

        var currentRoles = await _userManager.GetRolesAsync(identity);
        var requestedRoleIsOwner = string.Equals(model.Role, "Owner", StringComparison.OrdinalIgnoreCase);

        if (profile.IsActive &&
            currentRoles.Contains("Owner", StringComparer.OrdinalIgnoreCase) &&
            (!model.IsActive || !requestedRoleIsOwner) &&
            !await HasAnotherActiveOwnerAsync(id))
        {
            ModelState.AddModelError(
                nameof(model.Role),
                "At least one other active Owner must exist before this account can be deactivated or demoted.");
        }

        if (string.Equals(model.Role, "Customer", StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(model.Role), "Customer accounts must be created from the Customers module so the login is linked to a customer record.");
        else if (!string.IsNullOrWhiteSpace(model.Role) && !await _roleManager.RoleExistsAsync(model.Role))
            ModelState.AddModelError(nameof(model.Role), "Select a role that exists in the system.");

        await ValidateWarehouseSelectionAsync(model);

        if (!string.IsNullOrWhiteSpace(model.Password) && model.Password.Length < 8)
            ModelState.AddModelError(nameof(model.Password), "A new password must contain at least 12 characters.");

        if (!model.IsActive && User.FindFirstValue(ClaimTypes.NameIdentifier) == id.ToString())
            ModelState.AddModelError(nameof(model.IsActive), "You cannot deactivate your own signed-in account.");

        if (!string.IsNullOrWhiteSpace(model.Email))
        {
            var emailOwner = await _userManager.FindByEmailAsync(model.Email.Trim());
            if (emailOwner != null && emailOwner.Id != id)
                ModelState.AddModelError(nameof(model.Email), "This email is already used by another account.");
        }

        if (!ModelState.IsValid)
        {
            await LoadRolesAsync();
            return View(model);
        }

        if (!string.IsNullOrWhiteSpace(model.Password))
        {
            var resetToken = await _userManager.GeneratePasswordResetTokenAsync(identity);
            var passwordResult = await _userManager.ResetPasswordAsync(identity, resetToken, model.Password);
            if (!passwordResult.Succeeded)
            {
                AddIdentityErrors(passwordResult);
                await LoadRolesAsync();
                return View(model);
            }

            profile.MustChangePassword = true;
        }

        var newEmail = model.Email.Trim();
        identity.Email = newEmail;
        identity.UserName = newEmail;
        identity.NormalizedEmail = _userManager.NormalizeEmail(newEmail);
        identity.NormalizedUserName = _userManager.NormalizeName(newEmail);

        var identityResult = await _userManager.UpdateAsync(identity);
        if (!identityResult.Succeeded)
        {
            AddIdentityErrors(identityResult);
            await LoadRolesAsync();
            return View(model);
        }

        profile.DisplayName = model.DisplayName.Trim();
        profile.IsActive = model.IsActive;
        profile.DeactivatedUtc = model.IsActive ? null : DateTime.UtcNow;

        await _profileFacade.UpdateUserProfileAsync(profile);

        if (currentRoles.Count > 0)
        {
            var removeResult = await _userManager.RemoveFromRolesAsync(identity, currentRoles);
            if (!removeResult.Succeeded)
            {
                AddIdentityErrors(removeResult);
                await LoadRolesAsync();
                return View(model);
            }
        }

        if (!string.IsNullOrWhiteSpace(model.Role))
        {
            var addResult = await _userManager.AddToRoleAsync(identity, model.Role);
            if (!addResult.Succeeded)
            {
                AddIdentityErrors(addResult);
                await LoadRolesAsync();
                return View(model);
            }
        }

        await _userManager.SetLockoutEnabledAsync(identity, true);
        await _userManager.SetLockoutEndDateAsync(
            identity,
            model.IsActive ? null : DateTimeOffset.MaxValue);
        await _userManager.UpdateSecurityStampAsync(identity);

        if (!await _warehouseFacade.ReplaceAssignmentsForUserAsync(id, model.WarehouseIds))
        {
            TempData["ErrorMessage"] = "The user was updated, but warehouse assignments could not be saved. Reopen the user and assign active warehouses.";
            return RedirectToAction(nameof(Edit), new { id });
        }

        TempData["SuccessMessage"] = "User profile, role and warehouse assignments updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id)
    {
        // Identity users are referenced by operational records and audit history.
        // This action therefore performs a reversible soft-delete (deactivation).
        var profile = await _profileFacade.GetUserProfileByIdAsync(id);
        var identity = await _userManager.FindByIdAsync(id.ToString());
        if (profile == null || identity == null)
            return NotFound();
        if (await _userManager.IsInRoleAsync(identity, "Customer"))
            return Forbid();

        if (User.FindFirstValue(ClaimTypes.NameIdentifier) == id.ToString())
        {
            TempData["ErrorMessage"] = "You cannot deactivate your own signed-in account.";
            return RedirectToAction(nameof(Index));
        }

        var targetRoles = await _userManager.GetRolesAsync(identity);
        if (profile.IsActive &&
            targetRoles.Contains("Owner", StringComparer.OrdinalIgnoreCase) &&
            !await HasAnotherActiveOwnerAsync(id))
        {
            TempData["ErrorMessage"] = "The last active Owner cannot be deactivated. Assign another active Owner first.";
            return RedirectToAction(nameof(Index));
        }

        profile.IsActive = false;
        profile.DeactivatedUtc = DateTime.UtcNow;
        await _profileFacade.UpdateUserProfileAsync(profile);
        await _userManager.SetLockoutEnabledAsync(identity, true);
        await _userManager.SetLockoutEndDateAsync(identity, DateTimeOffset.MaxValue);
        await _userManager.UpdateSecurityStampAsync(identity);

        TempData["SuccessMessage"] = "User deactivated. Historical records have been preserved.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Activate(Guid id)
    {
        var profile = await _profileFacade.GetUserProfileByIdAsync(id);
        var identity = await _userManager.FindByIdAsync(id.ToString());
        if (profile == null || identity == null)
            return NotFound();
        if (await _userManager.IsInRoleAsync(identity, "Customer"))
            return Forbid();

        profile.IsActive = true;
        profile.DeactivatedUtc = null;
        await _profileFacade.UpdateUserProfileAsync(profile);
        await _userManager.SetLockoutEndDateAsync(identity, null);
        await _userManager.UpdateSecurityStampAsync(identity);

        TempData["SuccessMessage"] = "User activated successfully.";
        return RedirectToAction(nameof(Index));
    }

    private async Task ValidateWarehouseSelectionAsync(UserFormViewModel model)
    {
        if (!string.Equals(model.Role, "Owner", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(model.Role) &&
            model.WarehouseIds.Count == 0)
        {
            ModelState.AddModelError(nameof(model.WarehouseIds), "Assign at least one active warehouse to this user.");
            return;
        }

        var activeIds = (await _warehouseFacade.GetWarehousesAsync())
            .Select(x => x.WarehouseId)
            .ToHashSet();

        if (model.WarehouseIds.Distinct().Count() != model.WarehouseIds.Count ||
            model.WarehouseIds.Any(id => !activeIds.Contains(id)))
        {
            ModelState.AddModelError(
                nameof(model.WarehouseIds),
                "Select only existing, active warehouses. Duplicate assignments are not allowed.");
        }
    }

    private async Task<bool> HasAnotherActiveOwnerAsync(Guid excludedUserId)
    {
        var owners = await _userManager.GetUsersInRoleAsync("Owner");

        foreach (var owner in owners.Where(x => x.Id != excludedUserId))
        {
            var ownerProfile = await _profileFacade.GetUserProfileByIdAsync(owner.Id);
            if (ownerProfile?.IsActive == true)
                return true;
        }

        return false;
    }

    private async Task LoadRolesAsync()
    {
        // Customer accounts are managed from CustomerController.Invite, which creates
        // the required one-to-one Customer.UserId link. They are not employee accounts.
        ViewBag.RoleList = _roleManager.Roles
            .Where(x => x.Name != null && x.Name != "Customer")
            .Select(x => x.Name!)
            .OrderBy(x => x)
            .ToList();
        ViewBag.WarehouseList = await _warehouseFacade.GetWarehousesAsync();
    }

    private void AddIdentityErrors(IdentityResult result)
    {
        foreach (var error in result.Errors)
            ModelState.AddModelError(string.Empty, error.Description);
    }
}
