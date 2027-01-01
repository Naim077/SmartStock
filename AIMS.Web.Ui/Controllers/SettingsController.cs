using System.Security.Claims;
using System.Text.RegularExpressions;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner")]
public class SettingsController : Controller
{
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly IAiAssistantService _assistantService;
    private readonly AiApiKeyProtector _apiKeyProtector;

    public SettingsController(
        IBusinessSettingsFacade settingsFacade,
        IAiAssistantService assistantService,
        AiApiKeyProtector apiKeyProtector)
    {
        _settingsFacade = settingsFacade;
        _assistantService = assistantService;
        _apiKeyProtector = apiKeyProtector;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            ViewBag.AiStatus = await _assistantService.GetStatusAsync(userId, isOwner: true);
        }

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        if (settings == null)
        {
            ViewBag.IsNewSettings = true;
            return View(new BusinessSettings
            {
                SettingsId = 1,
                BusinessName = string.Empty,
                CurrencyCode = "BDT",
                TimeZoneId = "Asia/Dhaka",
                InvoicePrefix = "INV",
                DiscountApprovalPercent = 0m,
                ExpiryWarningDays = 30,
                DeadStockDays = 90,
                ReviewPeriodDays = 7,
                SafetyFactor = 1m,
                LlmRequestsPerMinute = 0,
                LlmMonthlyTokenBudget = 0,
                ChatRetentionMonths = 12
            });
        }

        ViewBag.IsNewSettings = false;
        return View(settings);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(
        BusinessSettings model,
        string? llmApiKey,
        bool clearLlmApiKey = false)
    {
        ModelState.Remove(nameof(BusinessSettings.RowVersion));
        ModelState.Remove(nameof(BusinessSettings.UpdatedByUserId));
        ModelState.Remove(nameof(BusinessSettings.UpdatedUtc));
        ModelState.Remove(nameof(BusinessSettings.LlmSecretReference));
        // SmartStock is configured for Bangladesh Standard Time (UTC+06:00).
        model.TimeZoneId = BangladeshTime.TimeZoneId;
        ValidateSettings(model);

        var trimmedApiKey = Clean(llmApiKey);
        if (!clearLlmApiKey && trimmedApiKey != null)
        {
            if (trimmedApiKey.Length > 512)
                ModelState.AddModelError(string.Empty, "AI API key cannot exceed 512 characters.");
            else if (trimmedApiKey.Any(char.IsWhiteSpace))
                ModelState.AddModelError(string.Empty, "AI API key cannot contain spaces.");
        }

        if (!ModelState.IsValid)
        {
            if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var invalidUserId))
                ViewBag.AiStatus = await _assistantService.GetStatusAsync(invalidUserId, isOwner: true);

            ViewBag.IsNewSettings = model.SettingsId == 0 ||
                await _settingsFacade.GetBusinessSettingsByIdAsync(model.SettingsId) == null;
            return View(model);
        }

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Forbid();

        var existing = await _settingsFacade.GetBusinessSettingsByIdAsync(model.SettingsId);
        if (existing == null)
        {
            // This application uses one business-settings row. Initialize it once with key 1.
            if (model.SettingsId == 0)
                model.SettingsId = 1;

            var anotherSettingsRow = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
            if (anotherSettingsRow != null && anotherSettingsRow.SettingsId != model.SettingsId)
            {
                TempData["ErrorMessage"] = "A business-settings record already exists. Reload the page and edit that record.";
                return RedirectToAction(nameof(Index));
            }

            model.BusinessName = model.BusinessName.Trim();
            model.CurrencyCode = model.CurrencyCode.Trim().ToUpperInvariant();
            model.TimeZoneId = model.TimeZoneId.Trim();
            model.InvoicePrefix = model.InvoicePrefix.Trim();
            model.LlmProvider = Clean(model.LlmProvider);
            model.LlmModel = Clean(model.LlmModel);
            model.LlmSecretReference = clearLlmApiKey
                ? null
                : trimmedApiKey != null
                    ? _apiKeyProtector.Protect(trimmedApiKey)
                    : null;
            model.SmtpHost = Clean(model.SmtpHost);
            model.UpdatedByUserId = userId;
            model.UpdatedUtc = DateTime.UtcNow;

            await _settingsFacade.AddBusinessSettingsAsync(model);
            TempData["SuccessMessage"] = "Business settings initialized successfully.";
            return RedirectToAction(nameof(Index));
        }

        existing.BusinessName = model.BusinessName.Trim();
        existing.CurrencyCode = model.CurrencyCode.Trim().ToUpperInvariant();
        existing.TimeZoneId = model.TimeZoneId.Trim();
        existing.InvoicePrefix = model.InvoicePrefix.Trim();
        existing.DiscountApprovalPercent = model.DiscountApprovalPercent;
        existing.AdjustmentApprovalThreshold = model.AdjustmentApprovalThreshold;
        existing.ExpiryWarningDays = model.ExpiryWarningDays;
        existing.DeadStockDays = model.DeadStockDays;
        existing.ReviewPeriodDays = model.ReviewPeriodDays;
        existing.SafetyFactor = model.SafetyFactor;
        existing.LlmEnabled = model.LlmEnabled;
        existing.LlmProvider = Clean(model.LlmProvider);
        existing.LlmModel = Clean(model.LlmModel);
        if (clearLlmApiKey)
        {
            existing.LlmSecretReference = null;
        }
        else if (trimmedApiKey != null)
        {
            existing.LlmSecretReference = _apiKeyProtector.Protect(trimmedApiKey);
        }
        existing.LlmRequestsPerMinute = model.LlmRequestsPerMinute;
        existing.LlmMonthlyTokenBudget = model.LlmMonthlyTokenBudget;
        existing.SmtpEnabled = model.SmtpEnabled;
        existing.SmtpHost = Clean(model.SmtpHost);
        existing.SmtpPort = model.SmtpPort;
        existing.ChatRetentionMonths = model.ChatRetentionMonths;
        existing.LegalHold = model.LegalHold;
        existing.UpdatedByUserId = userId;
        existing.UpdatedUtc = DateTime.UtcNow;

        if (!await _settingsFacade.UpdateBusinessSettingsAsync(existing))
        {
            TempData["ErrorMessage"] = "Business settings could not be updated. Reload and try again.";
            return RedirectToAction(nameof(Index));
        }

        TempData["SuccessMessage"] = "Business settings updated successfully.";
        return RedirectToAction(nameof(Index));
    }

    private void ValidateSettings(BusinessSettings model)
    {
        if (string.IsNullOrWhiteSpace(model.BusinessName))
            ModelState.AddModelError(string.Empty, "Business name is required.");
        else if (model.BusinessName.Trim().Length > 200)
            ModelState.AddModelError(string.Empty, "Business name cannot exceed 200 characters.");

        var currency = Clean(model.CurrencyCode);
        if (currency == null || !Regex.IsMatch(currency, @"^[A-Za-z]{3,10}$"))
            ModelState.AddModelError(string.Empty, "Currency code must be 3 to 10 letters (for example, BDT or USD).");

        var timeZoneId = Clean(model.TimeZoneId);
        if (timeZoneId == null)
        {
            ModelState.AddModelError(string.Empty, "Time zone is required.");
        }
        else
        {
            try
            {
                TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException)
            {
                ModelState.AddModelError(string.Empty, "Enter a valid system or IANA time zone ID (for example, Asia/Dhaka or UTC).");
            }
            catch (InvalidTimeZoneException)
            {
                ModelState.AddModelError(string.Empty, "The specified time zone is invalid.");
            }
        }

        var invoicePrefix = Clean(model.InvoicePrefix);
        if (invoicePrefix == null)
            ModelState.AddModelError(string.Empty, "Invoice prefix is required.");
        else if (invoicePrefix.Length > 20)
            ModelState.AddModelError(string.Empty, "Invoice prefix cannot exceed 20 characters.");

        if (model.DiscountApprovalPercent < 0 || model.DiscountApprovalPercent > 100)
            ModelState.AddModelError(string.Empty, "Discount approval percent must be between 0 and 100.");

        if (model.AdjustmentApprovalThreshold.HasValue && model.AdjustmentApprovalThreshold.Value < 0)
            ModelState.AddModelError(string.Empty, "Adjustment approval threshold cannot be negative.");

        if (model.ExpiryWarningDays < 0)
            ModelState.AddModelError(string.Empty, "Expiry warning days cannot be negative.");

        if (model.DeadStockDays <= 0)
            ModelState.AddModelError(string.Empty, "Dead stock days must be greater than zero.");

        if (model.ReviewPeriodDays <= 0)
            ModelState.AddModelError(string.Empty, "Review period days must be greater than zero.");

        if (model.SafetyFactor < 0)
            ModelState.AddModelError(string.Empty, "Safety factor cannot be negative.");

        if (model.ChatRetentionMonths <= 0)
            ModelState.AddModelError(string.Empty, "Chat retention months must be greater than zero.");

        if (model.LlmRequestsPerMinute < 0)
            ModelState.AddModelError(string.Empty, "LLM requests per minute cannot be negative.");

        if (model.LlmMonthlyTokenBudget < 0)
            ModelState.AddModelError(string.Empty, "LLM monthly token budget cannot be negative.");

        if (Clean(model.LlmProvider)?.Length > 100)
            ModelState.AddModelError(string.Empty, "LLM provider cannot exceed 100 characters.");

        if (Clean(model.LlmModel)?.Length > 100)
            ModelState.AddModelError(string.Empty, "LLM model cannot exceed 100 characters.");

        var smtpHost = Clean(model.SmtpHost);
        if (smtpHost?.Length > 255)
            ModelState.AddModelError(string.Empty, "SMTP host cannot exceed 255 characters.");

        if (model.SmtpPort.HasValue && (model.SmtpPort.Value < 1 || model.SmtpPort.Value > 65535))
            ModelState.AddModelError(string.Empty, "SMTP port must be between 1 and 65535.");

        if (model.SmtpEnabled)
        {
            if (smtpHost == null)
                ModelState.AddModelError(string.Empty, "SMTP host is required when SMTP is enabled.");

            if (!model.SmtpPort.HasValue)
                ModelState.AddModelError(string.Empty, "SMTP port is required when SMTP is enabled.");
        }
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
