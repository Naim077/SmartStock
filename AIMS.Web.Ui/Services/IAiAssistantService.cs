namespace AIMS.Web.Ui.Services;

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
    string DescriptorJson,
    string? ParametersRedactedJson = null);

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

public sealed record AiSessionSummaryDto(
    Guid SessionId,
    string Title,
    DateTime StartedUtc,
    DateTime LastUpdatedUtc,
    int TurnCount,
    string LastStatus,
    bool AnyLegalHold);

public sealed record AiChatTurnDto(
    long ChatLogId,
    DateTime StartedUtc,
    string Status,
    string? Provider,
    string? Model,
    string QuestionRedacted,
    string? AnswerRedacted,
    int InputTokens,
    int OutputTokens,
    int? LatencyMilliseconds,
    string? SafeFailureCode,
    bool LegalHold,
    List<AiToolCallSummary> ToolCalls);

public sealed record AiSessionDetailDto(
    Guid SessionId,
    string Title,
    DateTime StartedUtc,
    DateTime LastUpdatedUtc,
    bool AnyLegalHold,
    List<AiChatTurnDto> Turns);

public sealed record AiChatDetailDto(
    long AiChatLogId,
    Guid SessionId,
    DateTime StartedUtc,
    DateTime? CompletedUtc,
    string Status,
    string? Provider,
    string? Model,
    string QuestionRedacted,
    string? AnswerRedacted,
    int InputTokens,
    int OutputTokens,
    int? LatencyMilliseconds,
    string? SafeFailureCode,
    bool LegalHold,
    List<AiToolCallSummary> ToolCalls);

public sealed record AiDeleteResult(bool Deleted, int StatusCode, string? ErrorMessage = null);

public interface IAiAssistantService
{
    Task<AiAssistantStatus> GetStatusAsync(Guid userId, bool isOwner, CancellationToken cancellationToken = default);
    Task<AiAssistantResponse> AskAsync(AiAssistantRequest request, CancellationToken cancellationToken = default);
    Task<List<AiSessionSummaryDto>> GetSessionsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AiSessionDetailDto?> GetSessionAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default);
    Task<AiDeleteResult> DeleteSessionAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken = default);
    Task<AiChatDetailDto?> GetChatDetailAsync(long chatLogId, Guid userId, CancellationToken cancellationToken = default);
    Task<AiDeleteResult> DeleteChatAsync(long chatLogId, Guid userId, CancellationToken cancellationToken = default);
}
