using System.Data;
using System.Security.Cryptography;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Validation;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class CustomerController : Controller
{
    private readonly ICustomerFacade _customerFacade;
    private readonly ApplicationDbContext _db;
    private readonly UserManager<IdentityUser<Guid>> _userManager;
    private readonly IInvitationEmailSender _invitationEmailSender;

    public CustomerController(
        ICustomerFacade customerFacade,
        ApplicationDbContext db,
        UserManager<IdentityUser<Guid>> userManager,
        IInvitationEmailSender invitationEmailSender)
    {
        _customerFacade = customerFacade;
        _db = db;
        _userManager = userManager;
        _invitationEmailSender = invitationEmailSender;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? status, string? type, int page = 1)
    {
        var allCustomers = await _customerFacade.GetCustomersAsync();
        var customerRoleUserIds = (await _userManager.GetUsersInRoleAsync("Customer"))
            .Select(x => x.Id)
            .ToHashSet();
        var directoryCustomers = allCustomers
            .Where(customer => CustomerDirectoryRules.ShouldInclude(customer, customerRoleUserIds))
            .ToList();
        var customers = directoryCustomers.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            customers = customers.Where(c =>
                (c.Name ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (c.Email ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (c.Phone ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase))
            customers = customers.Where(c => c.IsActive);
        else if (string.Equals(status, "Inactive", StringComparison.OrdinalIgnoreCase))
            customers = customers.Where(c => !c.IsActive);

        if (string.Equals(type, "WalkIn", StringComparison.OrdinalIgnoreCase))
            customers = customers.Where(c => c.IsWalkIn);
        else if (string.Equals(type, "Registered", StringComparison.OrdinalIgnoreCase))
            customers = customers.Where(c => !c.IsWalkIn);

        var linkedUserIds = allCustomers
            .Where(x => x.UserId.HasValue)
            .Select(x => x.UserId!.Value)
            .ToArray();
        var pendingProfiles = await _db.UserProfiles.AsNoTracking()
            .Where(x => linkedUserIds.Contains(x.UserId) && x.MustChangePassword)
            .Select(x => x.UserId)
            .ToListAsync();
        ViewBag.PendingInvitationUserIds = pendingProfiles
            .Where(customerRoleUserIds.Contains)
            .ToHashSet();

        var filteredCustomers = customers.OrderBy(c => c.Name).ToList();
        const int pageSize = 10;
        var totalFiltered = filteredCustomers.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalFiltered / (double)pageSize));
        page = Math.Clamp(page, 1, totalPages);

        ViewBag.Search = search ?? string.Empty;
        ViewBag.SelectedStatus = status ?? "All";
        ViewBag.SelectedType = type ?? "All";
        ViewBag.TotalCustomers = directoryCustomers.Count;
        ViewBag.FilteredCustomers = totalFiltered;
        ViewBag.ActiveCustomers = directoryCustomers.Count(c => c.IsActive);
        ViewBag.InactiveCustomers = directoryCustomers.Count(c => !c.IsActive);
        ViewBag.WalkInCustomers = directoryCustomers.Count(c => c.IsWalkIn);
        ViewBag.Pagination = new PaginationViewModel
        {
            Page = page,
            PageSize = pageSize,
            TotalItems = totalFiltered,
            Controller = "Customer",
            Action = nameof(Index),
            RouteValues = new Dictionary<string, string>
            {
                ["search"] = search ?? string.Empty,
                ["status"] = status ?? "All",
                ["type"] = type ?? "All"
            }
        };

        return View(filteredCustomers.Skip((page - 1) * pageSize).Take(pageSize).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Invite(long id)
    {
        var customer = await _db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CustomerId == id);
        if (customer == null)
            return NotFound();
        if (!customer.IsActive || customer.IsWalkIn || string.IsNullOrWhiteSpace(customer.Email))
        {
            TempData["ErrorMessage"] = "Only an active registered customer with an email address can receive a portal invitation.";
            return RedirectToAction(nameof(Index));
        }
        if (customer.UserId.HasValue)
        {
            TempData["InfoMessage"] = "This customer already has a linked portal account.";
            return RedirectToAction(nameof(Index));
        }

        var model = new CustomerInvitationViewModel
        {
            CustomerId = customer.CustomerId,
            CustomerName = customer.Name,
            Email = customer.Email
        };
        await PopulateExistingAccountStateAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Invite(CustomerInvitationViewModel model)
    {
        var customer = await _db.Customers
            .SingleOrDefaultAsync(x => x.CustomerId == model.CustomerId);
        if (customer == null)
            return NotFound();

        model.CustomerName = customer.Name;
        model.Email = customer.Email ?? string.Empty;

        if (!customer.IsActive || customer.IsWalkIn || string.IsNullOrWhiteSpace(customer.Email))
            ModelState.AddModelError(string.Empty, "Only active, registered customers with an email address can use the portal.");

        if (customer.UserId.HasValue)
            ModelState.AddModelError(string.Empty, "This customer is already linked to a portal account.");

        if (!ModelState.IsValid)
        {
            if (customer.IsActive)
                await PopulateExistingAccountStateAsync(model);
            else
                model.HasConflictingAccount = true;
            return View(model);
        }

        var normalizedEmail = customer.Email!.Trim();
        var existingUser = await _userManager.FindByEmailAsync(normalizedEmail);

        if (existingUser != null)
        {
            // Staff may link an already existing Customer identity to this business
            // customer. Employee accounts and identities already linked elsewhere
            // must never be converted or re-assigned.
            var isCustomerRole = await _userManager.IsInRoleAsync(existingUser, "Customer");
            var existingProfile = await _db.UserProfiles
                .SingleOrDefaultAsync(x => x.UserId == existingUser.Id);
            var alreadyLinked = await _db.Customers.AsNoTracking()
                .AnyAsync(x => x.UserId == existingUser.Id);

            if (!isCustomerRole || existingProfile == null ||
                !existingProfile.IsActive || alreadyLinked)
            {
                ModelState.AddModelError(
                    string.Empty,
                    !isCustomerRole
                        ? "This email belongs to a non-customer account. Employee accounts cannot be converted into customer accounts."
                        : alreadyLinked
                            ? "This customer login is already linked to another business customer record."
                            : "The existing customer login has no active user profile. Ask the Owner to repair that account first.");
                model.HasConflictingAccount = true;
                return View(model);
            }

            // An unverified public Customer identity must not retain immediate
            // access after staff links it. Require a fresh one-time invitation first.
            var needsPasswordSetup = existingProfile.MustChangePassword || !existingUser.EmailConfirmed;
            await using var linkTransaction = await _db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                // Recheck one-to-one ownership under the transaction before attaching.
                if (await _db.Customers.AnyAsync(x => x.UserId == existingUser.Id))
                {
                    await linkTransaction.RollbackAsync();
                    ModelState.AddModelError(string.Empty, "This customer login was linked by another operation. Refresh the customer directory.");
                    model.HasConflictingAccount = true;
                    return View(model);
                }

                customer.UserId = existingUser.Id;
                existingProfile.DisplayName = customer.Name;
                existingProfile.MustChangePassword = needsPasswordSetup;

                if (needsPasswordSetup)
                {
                    var stampResult = await _userManager.UpdateSecurityStampAsync(existingUser);
                    if (!stampResult.Succeeded)
                    {
                        await linkTransaction.RollbackAsync();
                        foreach (var error in stampResult.Errors)
                            ModelState.AddModelError(string.Empty, error.Description);
                        model.CanLinkExistingAccount = true;
                        return View(model);
                    }

                    var lockoutEnabledResult = await _userManager.SetLockoutEnabledAsync(existingUser, true);
                    var lockoutResult = lockoutEnabledResult.Succeeded
                        ? await _userManager.SetLockoutEndDateAsync(existingUser, DateTimeOffset.MaxValue)
                        : lockoutEnabledResult;

                    if (!lockoutResult.Succeeded)
                    {
                        await linkTransaction.RollbackAsync();
                        foreach (var error in lockoutResult.Errors)
                            ModelState.AddModelError(string.Empty, error.Description);
                        model.CanLinkExistingAccount = true;
                        return View(model);
                    }
                }

                await _db.SaveChangesAsync();
                await linkTransaction.CommitAsync();
            }
            catch
            {
                await linkTransaction.RollbackAsync();
                ModelState.AddModelError(string.Empty, "The existing customer account could not be linked. No changes were committed.");
                model.CanLinkExistingAccount = true;
                return View(model);
            }

            if (needsPasswordSetup)
            {
                var token = await _userManager.GeneratePasswordResetTokenAsync(existingUser);
                model.InvitationUrl = Url.Action(
                    "AcceptInvitation",
                    "Account",
                    new { userId = existingUser.Id, token },
                    Request.Scheme);
                model.CanLinkExistingAccount = false;
                await SendInvitationEmailAsync(model);
                return View(model);
            }

            TempData["SuccessMessage"] = "The existing Customer login was securely linked to this business customer. The customer can sign in using their current password.";
            return RedirectToAction(nameof(Index));
        }

        var temporaryPassword = "XxA1!" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var user = new IdentityUser<Guid>
        {
            Id = Guid.NewGuid(),
            UserName = normalizedEmail,
            Email = normalizedEmail,
            EmailConfirmed = false,
            LockoutEnabled = true
        };

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var createResult = await _userManager.CreateAsync(user, temporaryPassword);
            if (!createResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in createResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            var roleResult = await _userManager.AddToRoleAsync(user, "Customer");
            if (!roleResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in roleResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            _db.UserProfiles.Add(new UserProfile
            {
                UserId = user.Id,
                DisplayName = customer.Name,
                IsActive = true,
                MustChangePassword = true,
                CreatedUtc = DateTime.UtcNow
            });

            customer.UserId = user.Id;
            await _db.SaveChangesAsync();

            var lockoutResult = await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue);
            if (!lockoutResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in lockoutResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The customer portal account could not be created. No invitation was issued.");
            return View(model);
        }

        var invitationToken = await _userManager.GeneratePasswordResetTokenAsync(user);
        model.InvitationUrl = Url.Action(
            "AcceptInvitation",
            "Account",
            new { userId = user.Id, token = invitationToken },
            Request.Scheme);

        await SendInvitationEmailAsync(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResendInvitation(long id)
    {
        var customer = await _db.Customers.SingleOrDefaultAsync(x => x.CustomerId == id);
        if (customer == null)
            return NotFound();

        if (!customer.IsActive || customer.IsWalkIn || !customer.UserId.HasValue ||
            string.IsNullOrWhiteSpace(customer.Email))
        {
            TempData["ErrorMessage"] = "Only an active registered customer with a linked pending portal invitation can receive a new link.";
            return RedirectToAction(nameof(Index));
        }

        var user = await _userManager.FindByIdAsync(customer.UserId.Value.ToString());
        var profile = await _db.UserProfiles.SingleOrDefaultAsync(x => x.UserId == customer.UserId.Value);
        if (user == null || profile == null ||
            !profile.MustChangePassword ||
            !await _userManager.IsInRoleAsync(user, "Customer"))
        {
            TempData["InfoMessage"] = "This customer does not have a pending portal invitation. No new invitation was generated.";
            return RedirectToAction(nameof(Index));
        }

        // Keep the pending account locked and rotate its security stamp so any
        // older invitation link is invalidated before a replacement is generated.
        var stampResult = await _userManager.UpdateSecurityStampAsync(user);
        var lockoutEnabledResult = stampResult.Succeeded
            ? await _userManager.SetLockoutEnabledAsync(user, true)
            : stampResult;
        var lockoutResult = lockoutEnabledResult.Succeeded
            ? await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue)
            : lockoutEnabledResult;
        if (!lockoutResult.Succeeded)
        {
            TempData["ErrorMessage"] = "The pending invitation could not be refreshed. Please try again or repair the account.";
            return RedirectToAction(nameof(Index));
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var invitationUrl = Url.Action(
            "AcceptInvitation",
            "Account",
            new { userId = user.Id, token },
            Request.Scheme);

        if (string.IsNullOrWhiteSpace(invitationUrl))
        {
            TempData["ErrorMessage"] = "A new invitation link could not be generated.";
            return RedirectToAction(nameof(Index));
        }

        var invitation = new CustomerInvitationViewModel
        {
            CustomerId = customer.CustomerId,
            CustomerName = customer.Name,
            Email = user.Email ?? customer.Email,
            InvitationUrl = invitationUrl
        };
        await SendInvitationEmailAsync(invitation);
        return View("Invite", invitation);
    }

    private async Task SendInvitationEmailAsync(CustomerInvitationViewModel model)
    {
        model.EmailConfigured = _invitationEmailSender.IsConfigured;
        if (string.IsNullOrWhiteSpace(model.InvitationUrl))
        {
            model.EmailSent = false;
            model.EmailStatusMessage = "An invitation URL could not be generated. No email was sent.";
            return;
        }

        var result = await _invitationEmailSender.SendAsync(model.Email, model.CustomerName, model.InvitationUrl);
        model.EmailSent = result.Succeeded;
        model.EmailAttemptCount = result.Attempts;
        model.EmailStatusMessage = result.Message;
    }

    [HttpGet]
    public IActionResult Create()
    {
        return View(new Customer { IsActive = true });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(Customer customer)
    {
        ModelState.Remove(nameof(Customer.CustomerId));
        ModelState.Remove(nameof(Customer.RowVersion));
        ModelState.Remove(nameof(Customer.UserId));
        customer.UserId = null; // Customer logins are created only by the invitation workflow.
        customer.IsWalkIn = false; // The protected Walk-in row is provisioned at startup, never user-created.
        ValidateCustomer(customer);

        if (!ModelState.IsValid)
            return View(customer);

        customer.Name = customer.Name.Trim();
        customer.Email = Clean(customer.Email);
        customer.Phone = Clean(customer.Phone);
        customer.Address = Clean(customer.Address);

        await _customerFacade.AddCustomerAsync(customer);
        TempData["SuccessMessage"] = "Customer created successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id)
    {
        var customer = await _customerFacade.GetCustomerByIdAsync(id);
        if (customer == null)
            return NotFound();
        if (customer.IsWalkIn)
            return Forbid();

        return View(customer);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, Customer customer)
    {
        if (id != customer.CustomerId)
            return BadRequest();

        var existing = await _customerFacade.GetCustomerByIdAsync(id);
        if (existing == null)
            return NotFound();
        if (existing.IsWalkIn)
            return Forbid();

        ModelState.Remove(nameof(Customer.RowVersion));
        ModelState.Remove(nameof(Customer.UserId));
        ModelState.Remove(nameof(Customer.IsWalkIn));
        customer.IsWalkIn = existing.IsWalkIn;
        ValidateCustomer(customer);

        if (!ModelState.IsValid)
            return View(customer);

        // UserId and IsWalkIn are server-owned; neither is accepted from the browser.
        var newEmail = Clean(customer.Email);
        IdentityUser<Guid>? linkedIdentity = null;
        if (existing.UserId.HasValue)
        {
            if (string.IsNullOrWhiteSpace(newEmail))
                ModelState.AddModelError(nameof(customer.Email), "A customer with a portal login must keep an email address.");

            var accountOwner = newEmail == null ? null : await _userManager.FindByEmailAsync(newEmail);
            if (accountOwner != null && accountOwner.Id != existing.UserId.Value)
                ModelState.AddModelError(nameof(customer.Email), "This email is already used by another login.");

            linkedIdentity = await _userManager.FindByIdAsync(existing.UserId.Value.ToString());
            if (linkedIdentity == null)
                ModelState.AddModelError(string.Empty, "The linked portal account is missing. Repair the link before editing this customer.");
        }

        if (!ModelState.IsValid)
            return View(customer);

        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            if (linkedIdentity != null)
            {
                var profile = await _db.UserProfiles.SingleOrDefaultAsync(x => x.UserId == linkedIdentity.Id);
                if (profile == null)
                {
                    ModelState.AddModelError(string.Empty, "The linked customer profile is missing. Repair the account link before editing this customer.");
                    await transaction.RollbackAsync();
                    return View(customer);
                }

                var emailChanged = newEmail != null &&
                    !string.Equals(linkedIdentity.Email, newEmail, StringComparison.OrdinalIgnoreCase);

                if (emailChanged)
                {
                    var emailResult = await _userManager.SetEmailAsync(linkedIdentity, newEmail!);
                    if (!emailResult.Succeeded)
                    {
                        foreach (var error in emailResult.Errors)
                            ModelState.AddModelError(nameof(customer.Email), error.Description);
                        await transaction.RollbackAsync();
                        return View(customer);
                    }

                    var nameResult = await _userManager.SetUserNameAsync(linkedIdentity, newEmail!);
                    if (!nameResult.Succeeded)
                    {
                        foreach (var error in nameResult.Errors)
                            ModelState.AddModelError(nameof(customer.Email), error.Description);
                        await transaction.RollbackAsync();
                        return View(customer);
                    }

                    linkedIdentity.EmailConfirmed = false;
                    var stampResult = await _userManager.UpdateSecurityStampAsync(linkedIdentity);
                    if (!stampResult.Succeeded)
                    {
                        foreach (var error in stampResult.Errors)
                            ModelState.AddModelError(nameof(customer.Email), error.Description);
                        await transaction.RollbackAsync();
                        return View(customer);
                    }

                    // Treat an email change as a new portal activation. The customer
                    // must accept a fresh invitation sent to the new address.
                    profile.MustChangePassword = true;
                    var lockoutEnabledResult = await _userManager.SetLockoutEnabledAsync(linkedIdentity, true);
                    var lockoutResult = lockoutEnabledResult.Succeeded
                        ? await _userManager.SetLockoutEndDateAsync(linkedIdentity, DateTimeOffset.MaxValue)
                        : lockoutEnabledResult;

                    if (!lockoutResult.Succeeded)
                    {
                        foreach (var error in lockoutResult.Errors)
                            ModelState.AddModelError(nameof(customer.Email), error.Description);
                        await transaction.RollbackAsync();
                        return View(customer);
                    }
                }

                profile.DisplayName = customer.Name.Trim();
                await _db.SaveChangesAsync();
            }

            existing.Name = customer.Name.Trim();
            existing.Email = newEmail;
            existing.Phone = Clean(customer.Phone);
            existing.Address = Clean(customer.Address);
            existing.CreditLimit = customer.CreditLimit;
            existing.IsActive = customer.IsActive;

            if (existing.IsWalkIn && existing.UserId.HasValue)
            {
                ModelState.AddModelError(nameof(customer.IsWalkIn), "A Walk-in customer cannot have a portal login.");
                await transaction.RollbackAsync();
                return View(customer);
            }

            if (!await _customerFacade.UpdateCustomerAsync(existing))
            {
                await transaction.RollbackAsync();
                return NotFound();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            ModelState.AddModelError(string.Empty, "The customer and linked login could not be updated. No changes were committed.");
            return View(customer);
        }

        TempData["SuccessMessage"] = "Customer updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(long id)
    {
        var customer = await _customerFacade.GetCustomerByIdAsync(id);
        if (customer == null)
            return NotFound();
        if (customer.IsWalkIn)
            return Forbid();

        var newIsActive = !customer.IsActive;
        await using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            if (customer.UserId.HasValue)
            {
                var linkedUser = await _userManager.FindByIdAsync(customer.UserId.Value.ToString());
                var linkedProfileExists = await _db.UserProfiles.AsNoTracking()
                    .AnyAsync(x => x.UserId == customer.UserId.Value);
                if (linkedUser == null || !linkedProfileExists)
                {
                    await transaction.RollbackAsync();
                    return Conflict("The customer login link is incomplete. Repair the account link before changing status.");
                }

                // Customer.IsActive controls business access and read-only history only.
                // Do not reactivate or unlock an Identity account here: account-level
                // deactivation and lockout remain under the Owner's user-management controls.
            }

            customer.IsActive = newIsActive;
            if (!await _customerFacade.UpdateCustomerAsync(customer))
            {
                await transaction.RollbackAsync();
                return NotFound();
            }

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            TempData["ErrorMessage"] = "The customer and linked portal account could not be updated.";
            return RedirectToAction(nameof(Index));
        }

        TempData["SuccessMessage"] = customer.IsActive
            ? "Customer activated successfully. The linked portal is available."
            : "Customer archived successfully. The linked customer can still view their account history in read-only mode.";

        return RedirectToAction(nameof(Index));
    }

    private async Task PopulateExistingAccountStateAsync(CustomerInvitationViewModel model)
    {
        model.CanLinkExistingAccount = false;
        model.HasConflictingAccount = false;

        if (string.IsNullOrWhiteSpace(model.Email))
            return;

        var existingUser = await _userManager.FindByEmailAsync(model.Email.Trim());
        if (existingUser == null)
            return;

        var isCustomerRole = await _userManager.IsInRoleAsync(existingUser, "Customer");
        var profileIsActive = await _db.UserProfiles.AsNoTracking()
            .AnyAsync(x => x.UserId == existingUser.Id && x.IsActive);
        var alreadyLinked = await _db.Customers.AsNoTracking()
            .AnyAsync(x => x.UserId == existingUser.Id);

        model.CanLinkExistingAccount = isCustomerRole && profileIsActive && !alreadyLinked;
        model.HasConflictingAccount = !model.CanLinkExistingAccount;
    }

    private void ValidateCustomer(Customer customer)
    {
        if (string.IsNullOrWhiteSpace(customer.Name))
            ModelState.AddModelError(nameof(Customer.Name), "Customer name is required.");
        else if (customer.Name.Trim().Length > 200)
            ModelState.AddModelError(nameof(Customer.Name), "Customer name cannot exceed 200 characters.");

        var email = Clean(customer.Email);
        if (email != null)
        {
            if (email.Length > 256)
                ModelState.AddModelError(nameof(Customer.Email), "Email address cannot exceed 256 characters.");
            else if (!ValidationRules.IsValidEmail(email))
                ModelState.AddModelError(nameof(Customer.Email), ValidationRules.EmailErrorMessage);
        }

        var phone = Clean(customer.Phone);
        if (phone != null && !ValidationRules.IsValidPhone(phone))
            ModelState.AddModelError(nameof(Customer.Phone), ValidationRules.PhoneErrorMessage);

        var address = Clean(customer.Address);
        if (address != null && address.Length > 500)
            ModelState.AddModelError(nameof(Customer.Address), "Address cannot exceed 500 characters.");

        if (customer.CreditLimit < 0)
            ModelState.AddModelError(nameof(Customer.CreditLimit), "Credit limit cannot be negative.");
        else if (customer.CreditLimit > ValidationRules.MaxDecimalValue)
            ModelState.AddModelError(nameof(Customer.CreditLimit), $"Credit limit cannot exceed {ValidationRules.MaxDecimalValue:N0}.");
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
