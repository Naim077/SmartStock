using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace AIMS.Web.Ui.Validation;

/// <summary>
/// Centralized validation helpers shared across controllers and view models.
/// </summary>
public static partial class ValidationRules
{
    public const string PhonePattern = @"^\d{11}$";
    public const string PhoneErrorMessage = "Phone number must be exactly 11 digits (e.g., 01712345678).";

    public const string EmailPattern = @"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$";
    public const string EmailErrorMessage = "Enter a valid email address (e.g., name@example.com).";

    public const decimal MaxDecimalValue = 999_999_999m;

    [GeneratedRegex(PhonePattern)]
    private static partial Regex ElevenDigitPhoneRegex();

    [GeneratedRegex(EmailPattern)]
    private static partial Regex StrictEmailRegex();

    /// <summary>
    /// Returns true if the phone string contains exactly 11 ASCII digits.
    /// </summary>
    public static bool IsValidPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return false;

        return ElevenDigitPhoneRegex().IsMatch(phone.Trim());
    }

    /// <summary>
    /// Returns true if the email address matches a strict format with a valid domain and TLD.
    /// Rejects bare domains like "user@localhost" or malformed addresses.
    /// </summary>
    public static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
            return false;

        var trimmed = email.Trim();
        if (trimmed.Length > 256 || trimmed.Contains("..", StringComparison.Ordinal))
            return false;

        if (!StrictEmailRegex().IsMatch(trimmed))
            return false;

        try
        {
            var address = new MailAddress(trimmed);
            return string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Checks whether a quantity respects the product's allowed decimal scale.
    /// </summary>
    public static bool HasValidScale(decimal quantity, byte scale)
    {
        var factor = scale switch
        {
            0 => 1m,
            1 => 10m,
            2 => 100m,
            _ => (decimal)Math.Pow(10, Math.Clamp((int)scale, 0, 4))
        };

        return decimal.Truncate(quantity * factor) == quantity * factor;
    }

    /// <summary>
    /// Checks whether a fractional quantity aligns with the configured increment step.
    /// </summary>
    public static bool HasValidIncrement(decimal quantity, decimal? increment)
    {
        if (!increment.HasValue || increment.Value <= 0)
            return true;

        var remainder = Math.Abs(quantity) % increment.Value;
        return remainder == 0m || Math.Abs(remainder - increment.Value) < 0.00001m;
    }
}

/// <summary>
/// Data annotation enforcing an exact 11-digit phone number when a value is supplied.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class ElevenDigitPhoneAttribute : ValidationAttribute
{
    public ElevenDigitPhoneAttribute()
        : base(ValidationRules.PhoneErrorMessage)
    {
    }

    public override bool IsValid(object? value)
    {
        if (value == null)
            return true;

        var str = value as string;
        if (string.IsNullOrWhiteSpace(str))
            return true;

        return ValidationRules.IsValidPhone(str);
    }
}

/// <summary>
/// Data annotation enforcing a strict email format with domain and TLD when a value is supplied.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class StrictEmailAttribute : ValidationAttribute
{
    public StrictEmailAttribute()
        : base(ValidationRules.EmailErrorMessage)
    {
    }

    public override bool IsValid(object? value)
    {
        if (value == null)
            return true;

        var str = value as string;
        if (string.IsNullOrWhiteSpace(str))
            return true;

        return ValidationRules.IsValidEmail(str);
    }
}
