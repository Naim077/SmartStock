namespace AIMS.Web.Ui.Services;

public interface ISslCommerzService
{
    bool IsConfigured { get; }

    Task<SslCommerzInitResult> InitiatePaymentAsync(
        SslCommerzInitRequest request,
        CancellationToken cancellationToken = default);

    Task<SslCommerzValidationResult> ValidatePaymentAsync(
        string valId,
        CancellationToken cancellationToken = default);

    Task<SslCommerzQueryResult> QueryTransactionAsync(
        string transactionId,
        CancellationToken cancellationToken = default);
}

public sealed class SslCommerzInitRequest
{
    public string TransactionId { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "BDT";
    public string SuccessUrl { get; set; } = string.Empty;
    public string FailUrl { get; set; } = string.Empty;
    public string CancelUrl { get; set; } = string.Empty;
    public string IpnUrl { get; set; } = string.Empty;

    public string CustomerName { get; set; } = string.Empty;
    public string CustomerEmail { get; set; } = string.Empty;
    public string CustomerPhone { get; set; } = string.Empty;
    public string CustomerAddress { get; set; } = "N/A";
    public string CustomerCity { get; set; } = "Dhaka";
    public string CustomerCountry { get; set; } = "Bangladesh";

    public string ProductName { get; set; } = "SmartStock Payment";
    public string ProductCategory { get; set; } = "Inventory";
    public string ProductProfile { get; set; } = "general";
    public string? ValueA { get; set; }
}

public sealed class SslCommerzInitResult
{
    public bool Succeeded { get; set; }
    public string? Status { get; set; }
    public string? GatewayPageUrl { get; set; }
    public string? SessionKey { get; set; }
    public string? FailedReason { get; set; }
}

public sealed class SslCommerzQueryResult
{
    public bool IsConnected { get; set; }
    public string? Status { get; set; }
    public string? TransactionId { get; set; }
    public string? ValId { get; set; }
    public decimal Amount { get; set; }
    public string? Currency { get; set; }
    public string? RiskLevel { get; set; }
    public string? BankTransactionId { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class SslCommerzValidationResult
{
    public bool IsValid { get; set; }
    public string? Status { get; set; }
    public string? TransactionId { get; set; }
    public string? ValId { get; set; }
    public decimal Amount { get; set; }
    public string? Currency { get; set; }
    public string? CardType { get; set; }
    public string? BankTransactionId { get; set; }
    public string? StoreAmount { get; set; }
    public string? RiskLevel { get; set; }
    public string? ErrorMessage { get; set; }
}
