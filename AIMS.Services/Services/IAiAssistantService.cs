namespace AIMS.Services.Services;

public sealed record AiConversationTurn(string Role, string Content);

public sealed record AiAssistantRequest(
    Guid UserId,
    bool IsOwner,
    string Question,
    IReadOnlyList<AiConversationTurn>? History = null,
    Guid? SessionId = null);

public sealed record AiToolCallSummary(
    short StepNo,
    string ToolName,
    string OutcomeCode,
    DateTime? DataAsOfUtc,
    bool WasTruncated,
    string DescriptorJson);

public sealed record AiAssistantResponse(
    long? ChatLogId,
    Guid SessionId,
    string Status,
    string? Answer,
    string? Provider,
    string? Model,
    int InputTokens,
    int OutputTokens,
    int? LatencyMilliseconds,
    string? SafeFailureCode,
    string? ErrorMessage,
    DateTime StartedUtc,
    IReadOnlyList<AiToolCallSummary> ToolCalls);

public sealed record AiAssistantStatus(
    bool IsReady,
    bool EnabledInSettings,
    bool HasSettingsRow,
    bool HasApiKey,
    string ApiKeySource,
    string? MaskedApiKeyHint,
    string Provider,
    string Model,
    string? BaseUrl,
    int RequestsPerMinuteLimit,
    long MonthlyTokenBudget,
    long MonthlyTokensUsed,
    IReadOnlyList<string> AccessibleWarehouses,
    string? StatusMessage);

public interface IAiAssistantService
{
    Task<AiAssistantStatus> GetStatusAsync(Guid userId, bool isOwner, CancellationToken cancellationToken = default);

    Task<AiAssistantResponse> AskAsync(AiAssistantRequest request, CancellationToken cancellationToken = default);
}
