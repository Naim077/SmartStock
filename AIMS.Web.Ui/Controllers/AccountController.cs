using System.Data;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Controllers;

[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("Authentication")]

public class AccountController : Controller
{
    private readonly UserManager<IdentityUser<Guid>> _userManager;
    private readonly SignInManager<IdentityUser<Guid>> _signInManager;
    private readonly ApplicationDbContext _context;
    private readonly ILogger<AccountController> _logger;
    private readonly AuditTrailWriter _auditTrailWriter;

    public AccountController(
        UserManager<IdentityUser<Guid>> userManager,
        SignInManager<IdentityUser<Guid>> signInManager,
        ApplicationDbContext context,
        ILogger<AccountController> logger,
        AuditTrailWriter auditTrailWriter)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _context = context;
        _logger = logger;
        _auditTrailWriter = auditTrailWriter;
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Register()
    {
        // Public registration exists only for the initial Owner bootstrap.
        if (await _userManager.Users.AnyAsync())
        {
            TempData["InfoMessage"] =
                "Public sign-up is closed. Ask a SmartStock Owner to create your account from Users > Create.";
            return RedirectToAction(nameof(Login));
        }

        return View();
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        // Reject public registration before validation as well as inside the
        // serializable transaction below. The transaction check closes the race
        // where two first-user requests arrive at nearly the same time.
        if (await _userManager.Users.AnyAsync())
        {
            TempData["InfoMessage"] =
                "Public sign-up is closed. Ask a SmartStock Owner to create your account from Users > Create.";
            return RedirectToAction(nameof(Login));
        }

        if (!ModelState.IsValid)
            return View(model);

        var email = model.Email.Trim();
        var displayName = model.DisplayName.Trim();

        // Serialize the first-user check and all Identity/profile/role writes.
        // UserManager is backed by this same scoped ApplicationDbContext.
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);

        IdentityUser<Guid>? user = null;
        try
        {
            // Recheck on POST inside the transaction; never trust the GET check.
            if (await _userManager.Users.AnyAsync())
            {
                await transaction.RollbackAsync();
                TempData["InfoMessage"] =
                    "Public sign-up is closed. Ask a SmartStock Owner to create your account from Users > Create.";
                return RedirectToAction(nameof(Login));
            }

            user = new IdentityUser<Guid>
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = false
            };

            var result = await _userManager.CreateAsync(user, model.Password);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();

                foreach (var error in result.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                return View(model);
            }

            var profile = new UserProfile
            {
                UserId = user.Id,
                DisplayName = displayName,
                IsActive = true,
                MustChangePassword = false,
                CreatedUtc = DateTime.UtcNow
            };

            await _context.UserProfiles.AddAsync(profile);
            await _context.SaveChangesAsync();

            // The one-time public bootstrap account is the initial Owner.
            var roleResult = await _userManager.AddToRoleAsync(user, "Owner");
            if (!roleResult.Succeeded)
            {
                await transaction.RollbackAsync();

                foreach (var error in roleResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                return View(model);
            }

            await transaction.CommitAsync();
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Initial Owner account bootstrap failed.");

            ModelState.AddModelError(
                string.Empty,
                "Registration failed. Please try again.");

            return View(model);
        }

        await _signInManager.SignInAsync(user, isPersistent: false);
        return RedirectToAction("Index", "Dashboard");
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        await SetRegistrationAvailabilityAsync();
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        await SetRegistrationAvailabilityAsync();

        if (!ModelState.IsValid)
            return View(model);

        var account = await _userManager.FindByEmailAsync(model.Email.Trim());
        if (account != null)
        {
            var profile = await _context.UserProfiles.AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserId == account.Id);
            if (profile == null || !profile.IsActive)
            {
                await _auditTrailWriter.WriteAsync(
                    "Authentication.LoginFailed", "Denied", "AuthenticationAttempt",
                    AuditTrailWriter.HashReference(model.Email),
                    null, "Anonymous",
                    after: new { Reason = "InactiveOrUnlinkedAccount" });
                ModelState.AddModelError(string.Empty, "Invalid email or password.");
                return View(model);
            }
        }

        var result = await _signInManager.PasswordSignInAsync(
            model.Email.Trim(),
            model.Password,
            model.RememberMe,
            lockoutOnFailure: true);

        if (result.Succeeded)
        {
            var signedInUser = await _userManager.FindByEmailAsync(model.Email.Trim());
            if (signedInUser != null)
            {
                var signedInProfile = await _context.UserProfiles.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.UserId == signedInUser.Id);
                if (signedInProfile?.MustChangePassword == true)
                {
                    TempData["InfoMessage"] = "Change your temporary password before continuing.";
                    return RedirectToAction(nameof(ChangePassword));
                }

                if (await _userManager.IsInRoleAsync(signedInUser, "Customer"))
                    return RedirectToAction("Products", "CustomerPortal");
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            return RedirectToAction("Index", "Dashboard");
        }

        // Use the same public message for invalid credentials and lockout so
        // callers cannot use sign-in responses to enumerate account state.
        await _auditTrailWriter.WriteAsync(
            "Authentication.LoginFailed",
            result.IsLockedOut ? "LockedOut" : "Denied",
            "AuthenticationAttempt",
            AuditTrailWriter.HashReference(model.Email),
            null,
            "Anonymous",
            after: new { Reason = result.IsLockedOut ? "Lockout" : "InvalidCredentials" });
        ModelState.AddModelError(string.Empty, "Invalid email or password.");
        return View(model);
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AcceptInvitation(Guid userId, string token)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(token))
            return BadRequest();

        return View(new AcceptInvitationViewModel
        {
            UserId = userId,
            Token = token
        });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptInvitation(AcceptInvitationViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var user = await _userManager.FindByIdAsync(model.UserId.ToString());
        var linkedCustomer = user == null
            ? null
            : await _context.Customers.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == user.Id);

        if (user == null ||
            linkedCustomer == null ||
            !await _userManager.IsInRoleAsync(user, "Customer"))
        {
            ModelState.AddModelError(string.Empty, "This invitation is invalid or has expired. Ask the business to issue a new invitation.");
            return View(model);
        }

        var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View(model);
        }

        user.EmailConfirmed = true;
        await _userManager.UpdateAsync(user);
        await _userManager.SetLockoutEndDateAsync(user, null);

        var profile = await _context.UserProfiles.SingleOrDefaultAsync(x => x.UserId == user.Id);
        if (profile != null)
        {
            profile.IsActive = true;
            profile.MustChangePassword = false;
            profile.DeactivatedUtc = null;
            await _context.SaveChangesAsync();
        }

        await _signInManager.SignOutAsync();
        TempData["InfoMessage"] = "Your customer portal password is ready. Sign in with your customer email and new password.";
        return RedirectToAction(nameof(Login));
    }

    [Authorize]
    [HttpGet]
    public IActionResult ChangePassword()
    {
        return View(new CustomerChangePasswordViewModel());
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(CustomerChangePasswordViewModel model)
    {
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

        var profile = await _context.UserProfiles.SingleOrDefaultAsync(x => x.UserId == user.Id);
        if (profile != null)
        {
            profile.MustChangePassword = false;
            await _context.SaveChangesAsync();
        }

        await _signInManager.RefreshSignInAsync(user);
        TempData["SuccessMessage"] = "Your password was changed successfully.";
        if (await _userManager.IsInRoleAsync(user, "Customer"))
            return RedirectToAction("Profile", "CustomerPortal");
        return RedirectToAction("Index", "Dashboard");
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        return View();
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction("Login", "Account");
    }

    private async Task SetRegistrationAvailabilityAsync()
    {
        // Public registration is only available while bootstrapping the first Owner.
        ViewBag.CanSelfRegister = !await _userManager.Users.AnyAsync();
    }
}
