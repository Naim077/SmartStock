using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;

namespace AIMS.Web.Ui.Services;

public sealed record InvitationEmailSendResult(bool Succeeded, int Attempts, string Message);

public interface IInvitationEmailSender
{
    bool IsConfigured { get; }
    Task<InvitationEmailSendResult> SendAsync(string recipient, string customerName, string invitationUrl, CancellationToken cancellationToken = default);
}

public sealed class SmtpInvitationEmailSender : IInvitationEmailSender
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpInvitationEmailSender> _logger;

    public SmtpInvitationEmailSender(
        IConfiguration configuration,
        ILogger<SmtpInvitationEmailSender> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_configuration["Smtp:Host"]) &&
        !string.IsNullOrWhiteSpace(_configuration["Smtp:FromAddress"]) &&
        int.TryParse(_configuration["Smtp:Port"], out var port) && port is > 0 and <= 65535;

    public async Task<InvitationEmailSendResult> SendAsync(
        string recipient,
        string customerName,
        string invitationUrl,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            return new InvitationEmailSendResult(false, 0, "SMTP is not configured. Copy and securely share the one-time invitation link.");

        if (string.IsNullOrWhiteSpace(recipient) ||
            !MailAddress.TryCreate(recipient, out var recipientAddress) ||
            string.IsNullOrWhiteSpace(invitationUrl) ||
            !Uri.TryCreate(invitationUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http"))
        {
            return new InvitationEmailSendResult(false, 0, "The invitation email details are invalid. Use the secure manual-link fallback.");
        }

        var host = _configuration["Smtp:Host"]!.Trim();
        var port = int.Parse(_configuration["Smtp:Port"]!);
        var fromAddress = _configuration["Smtp:FromAddress"]!.Trim();
        var fromName = _configuration["Smtp:FromName"]?.Trim();
        var username = _configuration["Smtp:Username"];
        var password = _configuration["Smtp:Password"];
        var enableSsl = _configuration.GetValue("Smtp:EnableSsl", true);
        var timeoutMs = Math.Clamp(_configuration.GetValue("Smtp:TimeoutMs", 8000), 1000, 30000);
        var safeName = HtmlEncoder.Default.Encode(customerName ?? "Customer");
        var safeUrl = HtmlEncoder.Default.Encode(invitationUrl);
        var bodyText = $"Hello {customerName},\r\n\r\nYou have been invited to access your SmartStock customer portal. Open this one-time link to set your password:\r\n{invitationUrl}\r\n\r\nThe link expires in 30 minutes and can only be used once. If you did not expect this message, contact the business.\r\n";
        var bodyHtml = $"<p>Hello {safeName},</p><p>You have been invited to access your SmartStock customer portal. Use the one-time link below to set your password:</p><p><a href=\"{safeUrl}\">Accept customer portal invitation</a></p><p>This link expires in 30 minutes and can only be used once. If you did not expect this message, contact the business.</p>";

        var recipientHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(recipientAddress.Address.ToUpperInvariant())))[..12];
        Exception? lastException = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var message = new MailMessage
                {
                    From = new MailAddress(fromAddress, string.IsNullOrWhiteSpace(fromName) ? "SmartStock" : fromName),
                    Subject = "Your SmartStock customer portal invitation",
                    Body = bodyText,
                    IsBodyHtml = false
                };
                message.To.Add(recipientAddress);
                message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(bodyHtml, Encoding.UTF8, "text/html"));

                using var client = new SmtpClient(host, port)
                {
                    EnableSsl = enableSsl,
                    DeliveryMethod = SmtpDeliveryMethod.Network,
                    Timeout = timeoutMs
                };
                if (!string.IsNullOrWhiteSpace(username))
                    client.Credentials = new NetworkCredential(username, password ?? string.Empty);
                else
                    client.UseDefaultCredentials = true;

                await client.SendMailAsync(message, cancellationToken);
                _logger.LogInformation("Customer invitation email sent. RecipientHash {RecipientHash}, Attempt {Attempt}", recipientHash, attempt);
                return new InvitationEmailSendResult(true, attempt, $"Invitation email sent successfully (attempt {attempt}).");
            }
            catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException)
            {
                lastException = ex;
                _logger.LogWarning(ex, "Customer invitation email delivery failed. RecipientHash {RecipientHash}, Attempt {Attempt}", recipientHash, attempt);
                if (attempt < 3)
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);
            }
        }

        _logger.LogError("Customer invitation email delivery failed after retries. RecipientHash {RecipientHash}, Attempts {Attempts}, ErrorType {ErrorType}",
            recipientHash, 3, lastException?.GetType().Name ?? "Unknown");
        return new InvitationEmailSendResult(false, 3, "The email provider could not deliver the invitation after three attempts. Copy and securely share the one-time invitation link.");
    }
}
