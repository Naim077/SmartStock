using System.Text.Json.Serialization;

namespace AIMS.Web.Ui.Services;

public sealed class MlHistoryPointDto
{
    [JsonPropertyName("date")]
    public string Date { get; set; } = string.Empty;

    [JsonPropertyName("sales")]
    public decimal Sales { get; set; }
}

public sealed class MlForecastRequestDto
{
    [JsonPropertyName("product_id")]
    public long ProductId { get; set; }

    [JsonPropertyName("store_nbr")]
    public int StoreNbr { get; set; }

    [JsonPropertyName("family_code")]
    public int FamilyCode { get; set; }

    [JsonPropertyName("forecast_start_date")]
    public string ForecastStartDate { get; set; } = string.Empty;

    [JsonPropertyName("history")]
    public List<MlHistoryPointDto> History { get; set; } = new();

    [JsonPropertyName("horizon")]
    public int Horizon { get; set; } = 7;

    [JsonPropertyName("future_onpromotion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? FutureOnPromotion { get; set; }
}

public sealed class MlForecastDayDto
{
    [JsonPropertyName("horizon")]
    public int Horizon { get; set; }

    [JsonPropertyName("forecast_date")]
    public string ForecastDate { get; set; } = string.Empty;

    [JsonPropertyName("predicted_qty")]
    public decimal PredictedQty { get; set; }
}

public sealed class MlForecastResponseDto
{
    [JsonPropertyName("product_id")]
    public long ProductId { get; set; }

    [JsonPropertyName("model_name")]
    public string ModelName { get; set; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; set; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public DateTime GeneratedAtUtc { get; set; }

    [JsonPropertyName("forecast_start_date")]
    public string ForecastStartDate { get; set; } = string.Empty;

    [JsonPropertyName("forecasts")]
    public List<MlForecastDayDto> Forecasts { get; set; } = new();
}

public sealed class MlHealthResponseDto
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("model_name")]
    public string ModelName { get; set; } = string.Empty;

    [JsonPropertyName("model_version")]
    public string ModelVersion { get; set; } = string.Empty;

    [JsonPropertyName("feature_count")]
    public int FeatureCount { get; set; }
}

public sealed class DemandForecastRunSummary
{
    public long JobRunId { get; init; }
    public int ProductsProcessed { get; init; }
    public int XgboostForecasts { get; init; }
    public int FallbackForecasts { get; init; }
    public int SuggestionsCreated { get; init; }
    public bool MlServiceAvailable { get; init; }
    public string? Notice { get; init; }
}
