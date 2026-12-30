namespace AIMS.Web.Ui.Options;

public sealed class DemandForecastOptions
{
    public const string SectionName = "DemandForecast";

    public string MlServiceBaseUrl { get; set; } = "http://localhost:8000";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 15;
    public int HorizonDays { get; set; } = 7;
    public int HistoryLookbackDays { get; set; } = 90;
    public int DefaultStoreNbr { get; set; } = 1;
    public int DefaultFamilyCode { get; set; } = 12; // GROCERY I
    public int DefaultLeadTimeDays { get; set; } = 7;
    public int DefaultReviewPeriodDays { get; set; } = 7;
    public decimal DefaultSafetyFactor { get; set; } = 1.65m; // ~95% service level
    public Dictionary<string, int> CategoryFamilyMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
