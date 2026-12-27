namespace AIMS.Web.Ui.Options;

public sealed class SslCommerzOptions
{
    public const string SectionName = "SslCommerz";

    public string StoreId { get; set; } = string.Empty;
    public string StorePassword { get; set; } = string.Empty;
    public bool IsSandbox { get; set; } = true;
    public string Currency { get; set; } = "BDT";
    public int TimeoutSeconds { get; set; } = 30;

    public string BaseUrl => IsSandbox
        ? "https://sandbox.sslcommerz.com"
        : "https://securepay.sslcommerz.com";

    public string InitiateEndpoint => $"{BaseUrl}/gwprocess/v4/api.php";
    public string ValidationEndpoint => $"{BaseUrl}/validator/api/validationserverAPI.php";
    public string TransactionQueryEndpoint => $"{BaseUrl}/validator/api/merchantTransIDvalidationAPI.php";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(StoreId) &&
        !string.IsNullOrWhiteSpace(StorePassword);
}
