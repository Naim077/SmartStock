using System.Data;
using System.Security.Cryptography;
using System.Text;
using AIMS.DataAccess;
using AIMS.DataAccess.Implementation;
using AIMS.Entities;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Services;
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
    private readonly IConfiguration _configuration;
    private readonly IAccountRecoveryEmailSender _accountRecoveryEmailSender;

    public AccountController(
        UserManager<IdentityUser<Guid>> userManager,
        SignInManager<IdentityUser<Guid>> signInManager,
        ApplicationDbContext context,
        ILogger<AccountController> logger,
        AuditTrailWriter auditTrailWriter,
        IConfiguration configuration,
        IAccountRecoveryEmailSender accountRecoveryEmailSender)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _context = context;
        _logger = logger;
        _auditTrailWriter = auditTrailWriter;
        _configuration = configuration;
        _accountRecoveryEmailSender = accountRecoveryEmailSender;
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Register()
    {
        await SetRegistrationAvailabilityAsync();
        return View();
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        if (!ModelState.IsValid)
        {
            await SetRegistrationAvailabilityAsync();
            return View(model);
        }

        var email = model.Email.Trim();
        var displayName = model.DisplayName.Trim();
        var assignedRole = "Customer";

        // The first account on a completely empty Identity user table becomes Owner.
        // The serializable transaction prevents simultaneous sign-ups from both becoming Owner.
        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);

        IdentityUser<Guid>? user = null;
        try
        {
            var isInitialOwner = !await _userManager.Users.AnyAsync();
            assignedRole = isInitialOwner ? "Owner" : "Customer";

            // Protect the public first-user bootstrap from being claimed by an arbitrary visitor.
            // The key is supplied through server configuration and is never stored in the database.
            if (isInitialOwner && !IsValidInitialOwnerSetupKey(model.InitialOwnerSetupKey))
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(
                    string.Empty,
                    "The initial Owner setup key is invalid or has not been configured on the server.");
                SetRegistrationAvailability(assignedRole == "Owner");
                return View(model);
            }

            // Public sign-up must never claim an existing business customer record
            // solely because the registrant typed the same, still-unverified email.
            // Existing records are linked only through the staff-controlled invitation flow.
            if (assignedRole == "Customer" &&
                await _context.Customers.AnyAsync(x =>
                    x.Email != null && x.Email.ToUpper() == email.ToUpper()))
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(
                    string.Empty,
                    "This email is already registered with the business. Contact the business to receive a secure customer portal invitation.");
                SetRegistrationAvailability(false);
                return View(model);
            }

            user = new IdentityUser<Guid>
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = false,
                LockoutEnabled = true
            };

            var result = await _userManager.CreateAsync(user, model.Password);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in result.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                SetRegistrationAvailability(assignedRole == "Owner");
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

            if (assignedRole == "Customer")
            {
                // This is a genuinely new customer identity. Existing business records
                // must be explicitly linked by an Owner/Manager after verification.
                await _context.Customers.AddAsync(new Customer
                {
                    Name = displayName,
                    Email = email,
                    CreditLimit = 0m,
                    IsWalkIn = false,
                    IsActive = true,
                    UserId = user.Id
                });
                await _context.SaveChangesAsync();
            }

            // The role is selected exclusively by the server, never by posted form data.
            var roleResult = await _userManager.AddToRoleAsync(user, assignedRole);
            if (!roleResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in roleResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                SetRegistrationAvailability(assignedRole == "Owner");
                return View(model);
            }

            await transaction.CommitAsync();
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "SmartStock public registration failed for role {Role}.", assignedRole);
            ModelState.AddModelError(string.Empty, "Registration failed. Please try again.");
            await SetRegistrationAvailabilityAsync();
            return View(model);
        }

        await _signInManager.SignInAsync(user!, isPersistent: false);

        return assignedRole == "Owner"
            ? RedirectToAction("Index", "Dashboard")
            : RedirectToAction("Index", "CustomerPortal");
    }

    [HttpGet]
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        // Prevent browsers and intermediate caches from restoring a stale login page
        // after the user has authenticated and then presses Back.
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
        Response.Headers.Pragma = "no-cache";
        Response.Headers.Expires = "0";

        // If a valid authentication cookie already exists, never show the login form
        // again. Send the user to the correct portal (or the originally requested page).
        if (User.Identity?.IsAuthenticated == true)
        {
            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser != null)
            {
                var profile = await _context.UserProfiles.AsNoTracking()
                    .SingleOrDefaultAsync(x => x.UserId == currentUser.Id);

                if (profile?.IsActive == true)
                {
                    if (profile.MustChangePassword)
                        return RedirectToAction(nameof(ChangePassword));

                    if (await _userManager.IsInRoleAsync(currentUser, "Customer"))
                        return RedirectToAction("Index", "CustomerPortal");

                    if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                        return LocalRedirect(returnUrl);

                    return RedirectToAction("Index", "Dashboard");
                }
            }

            // A stale or unlinked principal must not be treated as an authenticated user.
            await _signInManager.SignOutAsync();
        }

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
                    return RedirectToAction("Index", "CustomerPortal");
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

    private const string PasswordRecoveryConfirmationMessage =
        "If an active account with that email exists, a password reset link has been sent.";

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var user = await _userManager.FindByEmailAsync(model.Email.Trim());

        // Keep the public response identical for unknown, unconfirmed and inactive
        // accounts so this endpoint cannot be used to enumerate account emails.
        if (user != null && user.EmailConfirmed &&
            await _context.UserProfiles.AsNoTracking().AnyAsync(x =>
                x.UserId == user.Id && x.IsActive))
        {
            try
            {
                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                var resetUrl = Url.Action(
                    nameof(ResetPassword),
                    "Account",
                    new { email = user.Email, token },
                    Request.Scheme);

                if (!string.IsNullOrWhiteSpace(resetUrl))
                {
                    var profile = await _context.UserProfiles.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.UserId == user.Id);
                    var displayName = string.IsNullOrWhiteSpace(profile?.DisplayName)
                        ? user.Email ?? "SmartStock user"
                        : profile.DisplayName;

                    await _accountRecoveryEmailSender.SendPasswordResetAsync(
                        user.Email!,
                        displayName,
                        resetUrl,
                        HttpContext.RequestAborted);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(
                    exception,
                    "Password recovery could not be initiated for account {UserId}.",
                    user.Id);
            }
        }

        TempData["InfoMessage"] = PasswordRecoveryConfirmationMessage;
        return RedirectToAction(nameof(ForgotPasswordConfirmation));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPasswordConfirmation() => View();

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ResetPassword(string? email, string? token)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token))
            return View("ResetPasswordInvalid");

        return View(new ResetPasswordViewModel
        {
            Email = email.Trim(),
            Token = token
        });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var user = await _userManager.FindByEmailAsync(model.Email.Trim());
        if (user == null || !user.EmailConfirmed ||
            !await _context.UserProfiles.AsNoTracking().AnyAsync(x =>
                x.UserId == user.Id && x.IsActive))
        {
            ModelState.AddModelError(string.Empty,
                "This password reset link is invalid or has expired. Request a new link.");
            return View(model);
        }

        await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(string.Empty,
                    "This password reset link is invalid or has expired. Request a new link.");
                return View(model);
            }

            var profile = await _context.UserProfiles
                .SingleOrDefaultAsync(x => x.UserId == user.Id);
            if (profile != null)
                profile.MustChangePassword = false;

            await _context.SaveChangesAsync();
            await transaction.CommitAsync();

            await _signInManager.SignOutAsync();
            TempData["InfoMessage"] = "Your password has been reset. Sign in with your new password.";
            return RedirectToAction(nameof(Login));
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Password reset failed for user {UserId}.", user.Id);
            ModelState.AddModelError(string.Empty,
                "The password could not be reset. Request a new link and try again.");
            return View(model);
        }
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

        await using var transaction = await _context.Database
            .BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var result = await _userManager.ResetPasswordAsync(user, model.Token, model.Password);
            if (!result.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in result.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            user.EmailConfirmed = true;
            var updateResult = await _userManager.UpdateAsync(user);
            if (!updateResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in updateResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            var unlockResult = await _userManager.SetLockoutEndDateAsync(user, null);
            if (!unlockResult.Succeeded)
            {
                await transaction.RollbackAsync();
                foreach (var error in unlockResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);
                return View(model);
            }

            var profile = await _context.UserProfiles
                .SingleOrDefaultAsync(x => x.UserId == user.Id);
            if (profile == null)
            {
                await transaction.RollbackAsync();
                ModelState.AddModelError(string.Empty, "The linked customer profile is incomplete. Ask the business Owner to repair the account.");
                return View(model);
            }

            profile.IsActive = true;
            profile.MustChangePassword = false;
            profile.DeactivatedUtc = null;
            await _context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync();
            _logger.LogError(exception, "Customer invitation acceptance failed for user {UserId}.", model.UserId);
            ModelState.AddModelError(string.Empty, "The invitation could not be completed. Request a new invitation from the business.");
            return View(model);
        }

        await _signInManager.SignOutAsync();
        TempData["InfoMessage"] = "Your customer portal password is ready. Sign in with your customer email and new password.";
        return RedirectToAction(nameof(Login));
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> ChangePassword()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user != null && await RequiresCustomerInvitationAsync(user))
            ViewBag.RequiresCustomerInvitation = true;

        return View(new CustomerChangePasswordViewModel());
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(CustomerChangePasswordViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
            return Challenge();

        if (await RequiresCustomerInvitationAsync(user))
        {
            TempData["ErrorMessage"] = "This unverified customer login must be activated using the current one-time invitation link. Ask the business Owner or Manager to resend the invitation.";
            return RedirectToAction(nameof(ChangePassword));
        }

        if (!ModelState.IsValid)
            return View(model);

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

    private async Task<bool> RequiresCustomerInvitationAsync(IdentityUser<Guid> user)
    {
        if (user.EmailConfirmed || !await _userManager.IsInRoleAsync(user, "Customer"))
            return false;

        return await _context.UserProfiles.AsNoTracking()
            .AnyAsync(x => x.UserId == user.Id && x.IsActive && x.MustChangePassword);
    }

    private bool IsValidInitialOwnerSetupKey(string? providedKey)
    {
        var configuredKey = _configuration["InitialOwner:SetupKey"];
        if (string.IsNullOrWhiteSpace(configuredKey) || string.IsNullOrWhiteSpace(providedKey))
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }

    private async Task SetRegistrationAvailabilityAsync()
    {
        // Registration stays public. Only the first account on an empty database is Owner.
        SetRegistrationAvailability(!await _userManager.Users.AnyAsync());
    }

    private void SetRegistrationAvailability(bool isInitialOwnerBootstrap)
    {
        ViewBag.CanSelfRegister = true;
        ViewBag.IsInitialOwnerBootstrap = isInitialOwnerBootstrap;
    }
}
