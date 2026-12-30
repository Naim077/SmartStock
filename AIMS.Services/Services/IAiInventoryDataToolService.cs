using System.Text.Json;

namespace AIMS.Services.Services;

public sealed record AiToolDefinition(
    string Name,
    string Description,
    JsonElement ParametersSchema);

public sealed record AiToolExecutionResult(
    string ToolName,
    string ResultJson,
    string ResultDescriptorJson,
    bool WasTruncated,
    DateTime DataAsOfUtc,
    string SafeOutcomeCode,
    long? ForecastRunId = null,
    long? SuggestionId = null);

public interface IAiInventoryDataToolService
{
    IReadOnlyList<AiToolDefinition> GetToolDefinitions();

    Task<AiToolExecutionResult> ExecuteToolAsync(
        string toolName,
        JsonElement arguments,
        IReadOnlySet<long> accessibleWarehouseIds,
        string currencyCode,
        string timeZoneId,
        int defaultExpiryWarningDays,
        bool isOwner = false,
        Guid? actorUserId = null,
        CancellationToken cancellationToken = default);
}
