using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace AIMS.Services.Services;

/// <summary>
/// Encrypts and decrypts the AI provider API key stored in BusinessSettings.LlmSecretReference
/// using ASP.NET Core Data Protection so plaintext keys are never written to SQL Server.
/// </summary>
public sealed class AiApiKeyProtector
{
    public const string ProtectedPrefix = "dp:";
    private const string ProtectorPurpose = "SmartStock.AiAssistant.ApiKey.v1";

    private readonly IDataProtector _protector;

    public AiApiKeyProtector(IDataProtectionProvider dataProtectionProvider)
    {
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
    }

    public static bool IsProtectedReference(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.StartsWith(ProtectedPrefix, StringComparison.Ordinal);

    public string Protect(string plainApiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plainApiKey);
        return ProtectedPrefix + _protector.Protect(plainApiKey.Trim());
    }

    public bool TryUnprotect(string? storedReference, out string? plainApiKey)
    {
        plainApiKey = null;
        if (!IsProtectedReference(storedReference))
            return false;

        try
        {
            var payload = storedReference![ProtectedPrefix.Length..];
            var unprotected = _protector.Unprotect(payload);
            if (string.IsNullOrWhiteSpace(unprotected))
                return false;

            plainApiKey = unprotected.Trim();
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static string? MaskHint(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return null;

        var trimmed = apiKey.Trim();
        return trimmed.Length >= 8
            ? $"â€¢â€¢â€¢â€¢{trimmed[^4..]}"
            : "Saved";
    }
}
