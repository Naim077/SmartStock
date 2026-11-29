using System.Data;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.Web.Ui.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AIMS.Web.Ui.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    private readonly UserManager<IdentityUser<Guid>> _userManager;
    private readonly SignInManager<IdentityUser<Guid>> _signInManager;
    private readonly ApplicationDbContext _context;
    private readonly ILogger<AccountController> _logger;

    public AccountController(
        UserManager<IdentityUser<Guid>> userManager,
        SignInManager<IdentityUser<Guid>> signInManager,
        ApplicationDbContext context,
        ILogger<AccountController> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _context = context;
        _logger = logger;
    }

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
                UserName = model.Email,
                Email = model.Email,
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
                DisplayName = model.DisplayName,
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

        await _signInManager.SignInAsync(user!, isPersistent: false);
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
    public async Task<IActionResult> Login(
        LoginViewModel model,
        string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        await SetRegistrationAvailabilityAsync();

        if (!ModelState.IsValid)
            return View(model);

        var result = await _signInManager.PasswordSignInAsync(
            model.Email,
            model.Password,
            model.RememberMe,
            lockoutOnFailure: true
        );

        if (result.Succeeded)
        {
            if (!string.IsNullOrEmpty(returnUrl) &&
                Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }

            return RedirectToAction("Index", "Dashboard");
        }

        if (result.IsLockedOut)
        {
            ModelState.AddModelError(
                string.Empty,
                "Your account is temporarily locked. Please try again later."
            );

            return View(model);
        }

        ModelState.AddModelError(
            string.Empty,
            "Invalid email or password."
        );

        return View(model);
    }

    private async Task SetRegistrationAvailabilityAsync()
    {
        // Public registration is only available while bootstrapping the first Owner.
        ViewBag.CanSelfRegister = !await _userManager.Users.AnyAsync();
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction("Login", "Account");
    }
}
