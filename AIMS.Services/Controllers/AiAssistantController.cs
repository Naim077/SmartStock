using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Services.Filters;
using AIMS.Services.Models;
using AIMS.Services.Services;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Services.Controllers;

[ApiController]
[Route("api/ai")]
[ServiceApiKey]
public class AiAssistantController : ControllerBase
{
    private readonly IAiAssistantService _assistantService;
    private readonly IAiChatLogFacade _chatLogFacade;
    private readonly IAiToolCallLogFacade _toolCallLogFacade;
    private readonly IBusinessSettingsFacade _settingsFacade;
    private readonly AiApiKeyProtector _apiKeyProtector;

    public AiAssistantController(
        IAiAssistantService assistantService,
        IAiChatLogFacade chatLogFacade,
        IAiToolCallLogFacade toolCallLogFacade,
        IBusinessSettingsFacade settingsFacade,
        AiApiKeyProtector apiKeyProtector)
    {
        _assistantService = assistantService;
        _chatLogFacade = chatLogFacade;
        _toolCallLogFacade = toolCallLogFacade;
        _settingsFacade = settingsFacade;
        _apiKeyProtector = apiKeyProtector;
    }

    [HttpGet("status")]
    public async Task<ActionResult<AiAssistantStatus>> GetStatus(
        [FromQuery] Guid userId,
        [FromQuery] bool isOwner = false,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            return BadRequest(new { errorMessage = "A valid userId query parameter is required." });

        var status = await _assistantService.GetStatusAsync(userId, isOwner, cancellationToken);
        return Ok(status);
    }

    [HttpPost("ask")]
    public async Task<ActionResult<AiAssistantResponse>> Ask(
        [FromBody] AiAskApiRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (request == null || request.UserId == Guid.Empty)
            return BadRequest(new { errorMessage = "A valid userId is required." });

        if (string.IsNullOrWhiteSpace(request.Question))
            return BadRequest(new { errorMessage = "Please enter a question for the AI Assistant." });

        // Prevent appending into another user's session ID.
        Guid? verifiedSessionId = null;
        if (request.SessionId.HasValue && request.SessionId.Value != Guid.Empty)
        {
            var existingWithId = (await _chatLogFacade.GetAiChatLogsAsync())
                .Where(x => x.CorrelationId == request.SessionId.Value)
                .ToList();

            if (existingWithId.Any(x => x.UserId != request.UserId))
                return Forbid();

            verifiedSessionId = request.SessionId.Value;
        }

        var response = await _assistantService.AskAsync(
            new AiAssistantRequest(request.UserId, request.IsOwner, request.Question, request.History, verifiedSessionId),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("sessions")]
    public async Task<ActionResult<List<AiSessionSummaryDto>>> GetSessions([FromQuery] Guid userId)
    {
        if (userId == Guid.Empty)
            return BadRequest(new { errorMessage = "A valid userId query parameter is required." });

        var userLogs = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId)
            .ToList();

        var sessions = userLogs
            .GroupBy(x => x.CorrelationId)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.StartedUtc).ThenBy(x => x.AiChatLogId).ToList();
                var first = ordered[0];
                var last = ordered[^1];
                return new AiSessionSummaryDto(
                    SessionId: g.Key,
                    Title: BuildTitle(first.QuestionRedacted),
                    StartedUtc: first.StartedUtc,
                    LastUpdatedUtc: last.CompletedUtc ?? last.StartedUtc,
                    TurnCount: ordered.Count,
                    LastStatus: last.Status,
                    AnyLegalHold: ordered.Any(x => x.LegalHold));
            })
            .OrderByDescending(s => s.LastUpdatedUtc)
            .Take(50)
            .ToList();

        return Ok(sessions);
    }

    [HttpGet("sessions/{id:guid}")]
    public async Task<ActionResult<AiSessionDetailDto>> GetSession(Guid id, [FromQuery] Guid userId)
    {
        if (id == Guid.Empty || userId == Guid.Empty)
            return BadRequest(new { errorMessage = "Valid session id and userId are required." });

        var turns = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId && x.CorrelationId == id)
            .OrderBy(x => x.StartedUtc)
            .ThenBy(x => x.AiChatLogId)
            .ToList();

        if (turns.Count == 0)
            return NotFound(new { errorMessage = "Conversation not found." });

        var turnIds = turns.Select(t => t.AiChatLogId).ToHashSet();
        var toolsByTurn = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(t => turnIds.Contains(t.AiChatLogId))
            .GroupBy(t => t.AiChatLogId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(t => t.StepNo)
                    .Select(t => new AiToolCallDetailDto(
                        t.StepNo,
                        t.ToolName,
                        t.SafeOutcomeCode,
                        t.DataAsOfUtc,
                        t.WasTruncated,
                        t.ResultDescriptorRedactedJson,
                        t.ParametersRedactedJson))
                    .ToList());

        var firstTurn = turns[0];
        var lastTurn = turns[^1];

        return Ok(new AiSessionDetailDto(
            SessionId: id,
            Title: BuildTitle(firstTurn.QuestionRedacted),
            StartedUtc: firstTurn.StartedUtc,
            LastUpdatedUtc: lastTurn.CompletedUtc ?? lastTurn.StartedUtc,
            AnyLegalHold: turns.Any(t => t.LegalHold),
            Turns: turns.Select(t => new AiChatTurnDto(
                ChatLogId: t.AiChatLogId,
                StartedUtc: t.StartedUtc,
                Status: t.Status,
                Provider: t.Provider,
                Model: t.Model,
                QuestionRedacted: t.QuestionRedacted,
                AnswerRedacted: t.AnswerRedacted,
                InputTokens: t.InputTokens,
                OutputTokens: t.OutputTokens,
                LatencyMilliseconds: t.LatencyMilliseconds,
                SafeFailureCode: t.SafeFailureCode,
                LegalHold: t.LegalHold,
                ToolCalls: toolsByTurn.TryGetValue(t.AiChatLogId, out var list) ? list : [])).ToList()));
    }

    [HttpDelete("sessions/{id:guid}")]
    public async Task<IActionResult> DeleteSession(Guid id, [FromQuery] Guid userId)
    {
        if (id == Guid.Empty || userId == Guid.Empty)
            return BadRequest(new { errorMessage = "Valid session id and userId are required." });

        var turns = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId && x.CorrelationId == id)
            .ToList();

        if (turns.Count == 0)
            return NotFound(new { errorMessage = "Conversation not found." });

        if (turns.Any(t => t.LegalHold))
            return Conflict(new { errorMessage = "This conversation is under legal hold and cannot be deleted." });

        var turnIds = turns.Select(t => t.AiChatLogId).ToHashSet();
        var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(x => turnIds.Contains(x.AiChatLogId))
            .ToList();

        foreach (var toolCall in toolCalls)
            await _toolCallLogFacade.DeleteAiToolCallLogAsync(toolCall.ToolCallId);

        foreach (var turn in turns)
            await _chatLogFacade.DeleteAiChatLogAsync(turn.AiChatLogId);

        return Ok(new { deleted = true, sessionId = id });
    }

    [HttpGet("chats/{id:long}")]
    public async Task<ActionResult<AiChatDetailDto>> GetChat(long id, [FromQuery] Guid userId)
    {
        if (id <= 0 || userId == Guid.Empty)
            return BadRequest(new { errorMessage = "Valid chat id and userId are required." });

        var chat = await _chatLogFacade.GetAiChatLogByIdAsync(id);
        if (chat == null || chat.UserId != userId)
            return NotFound(new { errorMessage = "Conversation turn not found." });

        var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(x => x.AiChatLogId == id)
            .OrderBy(x => x.StepNo)
            .Select(t => new AiToolCallDetailDto(
                t.StepNo,
                t.ToolName,
                t.SafeOutcomeCode,
                t.DataAsOfUtc,
                t.WasTruncated,
                t.ResultDescriptorRedactedJson,
                t.ParametersRedactedJson))
            .ToList();

        return Ok(new AiChatDetailDto(
            chat.AiChatLogId,
            chat.CorrelationId,
            chat.StartedUtc,
            chat.CompletedUtc,
            chat.Status,
            chat.Provider,
            chat.Model,
            chat.QuestionRedacted,
            chat.AnswerRedacted,
            chat.InputTokens,
            chat.OutputTokens,
            chat.LatencyMilliseconds,
            chat.SafeFailureCode,
            chat.LegalHold,
            toolCalls));
    }

    [HttpDelete("chats/{id:long}")]
    public async Task<IActionResult> DeleteChat(long id, [FromQuery] Guid userId)
    {
        if (id <= 0 || userId == Guid.Empty)
            return BadRequest(new { errorMessage = "Valid chat id and userId are required." });

        var chat = await _chatLogFacade.GetAiChatLogByIdAsync(id);
        if (chat == null || chat.UserId != userId)
            return NotFound(new { errorMessage = "Conversation turn not found." });

        if (chat.LegalHold)
            return Conflict(new { errorMessage = "This conversation is under legal hold and cannot be deleted." });

        var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(x => x.AiChatLogId == id)
            .ToList();

        foreach (var toolCall in toolCalls)
            await _toolCallLogFacade.DeleteAiToolCallLogAsync(toolCall.ToolCallId);

        await _chatLogFacade.DeleteAiChatLogAsync(id);
        return Ok(new { deleted = true, chatLogId = id });
    }

    [HttpPut("settings/api-key")]
    public async Task<IActionResult> UpdateApiKey([FromBody] AiApiKeyUpdateRequest? request)
    {
        var key = request?.ApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 512 || key.Any(char.IsWhiteSpace))
            return BadRequest(new { errorMessage = "Provide a valid API key without spaces (max 512 characters)." });

        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        if (settings == null)
            return NotFound(new { errorMessage = "Business settings have not been initialized yet." });

        settings.LlmSecretReference = _apiKeyProtector.Protect(key);
        settings.UpdatedUtc = DateTime.UtcNow;

        if (!await _settingsFacade.UpdateBusinessSettingsAsync(settings))
            return StatusCode(500, new { errorMessage = "Failed to save API key." });

        return Ok(new { saved = true, maskedHint = AiApiKeyProtector.MaskHint(key) });
    }

    [HttpDelete("settings/api-key")]
    public async Task<IActionResult> ClearApiKey()
    {
        var settings = (await _settingsFacade.GetBusinessSettingsesAsync()).FirstOrDefault();
        if (settings == null)
            return NotFound(new { errorMessage = "Business settings have not been initialized yet." });

        settings.LlmSecretReference = null;
        settings.UpdatedUtc = DateTime.UtcNow;

        if (!await _settingsFacade.UpdateBusinessSettingsAsync(settings))
            return StatusCode(500, new { errorMessage = "Failed to clear API key." });

        return Ok(new { cleared = true });
    }

    private static string BuildTitle(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
            return "New conversation";

        var singleLine = question.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 64 ? singleLine : singleLine[..61] + "...";
    }
}
