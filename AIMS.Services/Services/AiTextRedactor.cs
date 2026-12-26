using System.Text.RegularExpressions;

namespace AIMS.Services.Services;

public static partial class AiTextRedactor
{
    public static string Redact(string? input, int maxLength = 8000)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var redacted = input;
        redacted = BearerTokenRegex().Replace(redacted, "Bearer [REDACTED]");
        redacted = ApiKeyRegex().Replace(redacted, "[REDACTED_KEY]");
        redacted = EmailRegex().Replace(redacted, "[REDACTED_EMAIL]");
        redacted = PhoneRegex().Replace(redacted, "[REDACTED_PHONE]");

        if (redacted.Length > maxLength)
            redacted = redacted[..maxLength] + "... [truncated]";

        return redacted;
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\b(AIza[0-9A-Za-z\-_]{20,}|sk-[A-Za-z0-9\-_]{16,}|gsk_[A-Za-z0-9\-_]{16,})\b")]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<!\d)(\+?\d[\d\s\-().]{7,}\d)(?!\d)")]
    private static partial Regex PhoneRegex();
}
