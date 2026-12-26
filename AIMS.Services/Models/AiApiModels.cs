using AIMS.Services.Services;

namespace AIMS.Services.Models;

public sealed class AiAskApiRequest
{
    public Guid UserId { get; set; }
    public bool IsOwner { get; set; }
    public Guid? SessionId { get; set; }
    public string Question { get; set; } = string.Empty;
    public List<AiConversationTurn>? History { get; set; }
}

public sealed class AiApiKeyUpdateRequest
{
    public string ApiKey { get; set; } = string.Empty;
}

public sealed record AiSessionSummaryDto(
    Guid SessionId,
    string Title,
    DateTime StartedUtc,
    DateTime LastUpdatedUtc,
    int TurnCount,
    string LastStatus,
    bool AnyLegalHold);

public sealed record AiToolCallDetailDto(
    short StepNo,
    string ToolName,
    string OutcomeCode,
    DateTime? DataAsOfUtc,
    bool WasTruncated,
    string DescriptorJson,
    string? ParametersRedactedJson);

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
    List<AiToolCallDetailDto> ToolCalls);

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
    List<AiToolCallDetailDto> ToolCalls);
