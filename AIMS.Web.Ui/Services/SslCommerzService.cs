using System.Globalization;
using System.Text.Json;
using AIMS.Web.Ui.Options;
using Microsoft.Extensions.Options;

namespace AIMS.Web.Ui.Services;

public sealed class SslCommerzService : ISslCommerzService
{
    private readonly HttpClient _httpClient;
    private readonly SslCommerzOptions _options;
    private readonly ILogger<SslCommerzService> _logger;

    public SslCommerzService(
        HttpClient httpClient,
        IOptions<SslCommerzOptions> options,
        ILogger<SslCommerzService> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;

        var timeout = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : 30;
        _httpClient.Timeout = TimeSpan.FromSeconds(timeout);
    }

    public bool IsConfigured => _options.IsConfigured;

    public async Task<SslCommerzInitResult> InitiatePaymentAsync(
        SslCommerzInitRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return new SslCommerzInitResult
            {
                Succeeded = false,
                FailedReason = "SSLCommerz credentials (StoreId and StorePassword) are not configured in appsettings.json."
            };
        }

        var currency = string.IsNullOrWhiteSpace(request.Currency)
            ? (_options.Currency ?? "BDT")
            : request.Currency.Trim().ToUpperInvariant();

        var formData = new Dictionary<string, string>
        {
            ["store_id"] = _options.StoreId.Trim(),
            ["store_passwd"] = _options.StorePassword.Trim(),
            ["total_amount"] = request.TotalAmount.ToString("0.00", CultureInfo.InvariantCulture),
            ["currency"] = currency,
            ["tran_id"] = request.TransactionId,
            ["success_url"] = request.SuccessUrl,
            ["fail_url"] = request.FailUrl,
            ["cancel_url"] = request.CancelUrl,
            ["ipn_url"] = request.IpnUrl,
            ["shipping_method"] = "NO",
            ["product_name"] = request.ProductName,
            ["product_category"] = request.ProductCategory,
            ["product_profile"] = request.ProductProfile,
            ["cus_name"] = request.CustomerName,
            ["cus_email"] = request.CustomerEmail,
            ["cus_add1"] = string.IsNullOrWhiteSpace(request.CustomerAddress) ? "N/A" : request.CustomerAddress,
            ["cus_city"] = string.IsNullOrWhiteSpace(request.CustomerCity) ? "Dhaka" : request.CustomerCity,
            ["cus_country"] = string.IsNullOrWhiteSpace(request.CustomerCountry) ? "Bangladesh" : request.CustomerCountry,
            ["cus_phone"] = request.CustomerPhone
        };

        if (!string.IsNullOrWhiteSpace(request.ValueA))
            formData["value_a"] = request.ValueA;

        try
        {
            using var content = new FormUrlEncodedContent(formData);
            using var response = await _httpClient.PostAsync(_options.InitiateEndpoint, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("SSLCommerz init returned HTTP {StatusCode}.", (int)response.StatusCode);
                return new SslCommerzInitResult
                {
                    Succeeded = false,
                    FailedReason = $"SSLCommerz gateway returned HTTP {(int)response.StatusCode}."
                };
            }

            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var status = ReadString(root, "status");
            var gatewayUrl = ReadString(root, "GatewayPageURL");
            var sessionKey = ReadString(root, "sessionkey");
            var failedReason = ReadString(root, "failedreason");

            if (string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(gatewayUrl))
            {
                return new SslCommerzInitResult
                {
                    Succeeded = true,
                    Status = status,
                    GatewayPageUrl = gatewayUrl,
                    SessionKey = sessionKey
                };
            }

            return new SslCommerzInitResult
            {
                Succeeded = false,
                Status = status,
                FailedReason = string.IsNullOrWhiteSpace(failedReason)
                    ? "SSLCommerz declined the payment initiation request."
                    : failedReason
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SSLCommerz payment initiation failed for transaction {TranId}.", request.TransactionId);
            return new SslCommerzInitResult
            {
                Succeeded = false,
                FailedReason = "Could not connect to SSLCommerz payment gateway. Please try again later."
            };
        }
    }

    public async Task<SslCommerzValidationResult> ValidatePaymentAsync(
        string valId,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return new SslCommerzValidationResult
            {
                IsValid = false,
                ErrorMessage = "SSLCommerz credentials are not configured."
            };
        }

        if (string.IsNullOrWhiteSpace(valId))
        {
            return new SslCommerzValidationResult
            {
                IsValid = false,
                ErrorMessage = "Missing SSLCommerz validation ID (val_id)."
            };
        }

        var url =
            $"{_options.ValidationEndpoint}?val_id={Uri.EscapeDataString(valId.Trim())}" +
            $"&store_id={Uri.EscapeDataString(_options.StoreId.Trim())}" +
            $"&store_passwd={Uri.EscapeDataString(_options.StorePassword.Trim())}&v=1&format=json";

        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new SslCommerzValidationResult
                {
                    IsValid = false,
                    ErrorMessage = $"Validation endpoint returned HTTP {(int)response.StatusCode}."
                };
            }

            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var status = ReadString(root, "status");
            var amountRaw = ReadString(root, "amount");
            decimal.TryParse(amountRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedAmount);

            var isValid = string.Equals(status, "VALID", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(status, "VALIDATED", StringComparison.OrdinalIgnoreCase);

            return new SslCommerzValidationResult
            {
                IsValid = isValid,
                Status = status,
                TransactionId = ReadString(root, "tran_id"),
                ValId = ReadString(root, "val_id"),
                Amount = parsedAmount,
                Currency = ReadString(root, "currency"),
                CardType = ReadString(root, "card_type"),
                BankTransactionId = ReadString(root, "bank_tran_id"),
                StoreAmount = ReadString(root, "store_amount"),
                RiskLevel = ReadString(root, "risk_level"),
                ErrorMessage = isValid ? null : $"Transaction status is '{status ?? "UNKNOWN"}'."
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SSLCommerz validation failed for val_id {ValId}.", valId);
            return new SslCommerzValidationResult
            {
                IsValid = false,
                ErrorMessage = "Failed to validate transaction with SSLCommerz."
            };
        }
    }

    public async Task<SslCommerzQueryResult> QueryTransactionAsync(
        string transactionId,
        CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
            return new SslCommerzQueryResult { ErrorMessage = "SSLCommerz credentials are not configured." };

        if (string.IsNullOrWhiteSpace(transactionId) || transactionId.Length > 30)
            return new SslCommerzQueryResult { ErrorMessage = "A valid transaction ID is required." };

        var url =
            $"{_options.TransactionQueryEndpoint}?tran_id={Uri.EscapeDataString(transactionId.Trim())}" +
            $"&store_id={Uri.EscapeDataString(_options.StoreId.Trim())}" +
            $"&store_passwd={Uri.EscapeDataString(_options.StorePassword.Trim())}&v=1&format=json";

        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new SslCommerzQueryResult
                {
                    ErrorMessage = $"Transaction query returned HTTP {(int)response.StatusCode}."
                };

            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var apiConnect = ReadString(root, "APIConnect");
            var item = root;

            if (root.TryGetProperty("element", out var elements) &&
                elements.ValueKind == JsonValueKind.Array)
            {
                item = default;
                foreach (var candidate in elements.EnumerateArray())
                {
                    if (string.Equals(ReadString(candidate, "tran_id"), transactionId,
                        StringComparison.OrdinalIgnoreCase))
                    {
                        item = candidate;
                        break;
                    }
                }
                if (item.ValueKind == JsonValueKind.Undefined)
                    return new SslCommerzQueryResult
                    {
                        IsConnected = string.Equals(apiConnect, "DONE", StringComparison.OrdinalIgnoreCase),
                        ErrorMessage = "SSLCommerz has not found a matching transaction yet."
                    };
            }

            var amountRaw = ReadString(item, "amount");
            decimal.TryParse(amountRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount);
            var status = ReadString(item, "status");
            return new SslCommerzQueryResult
            {
                IsConnected = string.Equals(apiConnect, "DONE", StringComparison.OrdinalIgnoreCase) ||
                              !string.IsNullOrWhiteSpace(status),
                Status = status,
                TransactionId = ReadString(item, "tran_id"),
                ValId = ReadString(item, "val_id"),
                Amount = amount,
                Currency = ReadString(item, "currency") ?? ReadString(item, "currency_type"),
                RiskLevel = ReadString(item, "risk_level"),
                BankTransactionId = ReadString(item, "bank_tran_id"),
                ErrorMessage = string.IsNullOrWhiteSpace(status) ? "Transaction status was not returned." : null
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SSLCommerz transaction query failed for {TranId}.", transactionId);
            return new SslCommerzQueryResult { ErrorMessage = "Could not query transaction status with SSLCommerz." };
        }
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }
}
