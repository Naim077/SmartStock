using System.Security.Claims;
using AIMS.Entities;
using AIMS.Facade.Interface;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class AiAssistantController : Controller
{
    private readonly IAiChatLogFacade _chatLogFacade;
    private readonly IAiToolCallLogFacade _toolCallLogFacade;
    private readonly IAiAssistantService _assistantService;

    public AiAssistantController(
        IAiChatLogFacade chatLogFacade,
        IAiToolCallLogFacade toolCallLogFacade,
        IAiAssistantService assistantService)
    {
        _chatLogFacade = chatLogFacade;
        _toolCallLogFacade = toolCallLogFacade;
        _assistantService = assistantService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(Guid? session, CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var isOwner = User.IsInRole("Owner");
        var status = await _assistantService.GetStatusAsync(userId, isOwner, cancellationToken);

        var userLogs = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId)
            .ToList();

        var sessions = BuildSessionSummaries(userLogs);
        Guid? activeSessionId = session.HasValue && sessions.Any(s => s.SessionId == session.Value)
            ? session.Value
            : null;

        ViewBag.IntegrationConfigured = status.IsReady;

        return View(new AiAssistantPageViewModel
        {
            Status = status,
            Sessions = sessions,
            ActiveSessionId = activeSessionId,
            IsOwner = isOwner
        });
    }

    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var status = await _assistantService.GetStatusAsync(userId, User.IsInRole("Owner"), cancellationToken);
        return Json(status);
    }

    [HttpGet]
    public async Task<IActionResult> Session(Guid id)
    {
        if (id == Guid.Empty)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var turns = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId && x.CorrelationId == id)
            .OrderBy(x => x.StartedUtc)
            .ThenBy(x => x.AiChatLogId)
            .ToList();

        if (turns.Count == 0)
            return NotFound();

        var turnIds = turns.Select(t => t.AiChatLogId).ToHashSet();
        var toolsByTurn = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(t => turnIds.Contains(t.AiChatLogId))
            .GroupBy(t => t.AiChatLogId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(t => t.StepNo)
                    .Select(t => new
                    {
                        stepNo = t.StepNo,
                        toolName = t.ToolName,
                        outcomeCode = t.SafeOutcomeCode,
                        dataAsOfUtc = t.DataAsOfUtc,
                        wasTruncated = t.WasTruncated,
                        descriptorJson = t.ResultDescriptorRedactedJson,
                        parametersRedactedJson = t.ParametersRedactedJson
                    })
                    .ToList());

        var firstTurn = turns[0];
        var lastTurn = turns[^1];

        return Json(new
        {
            sessionId = id,
            title = BuildTitle(firstTurn.QuestionRedacted),
            startedUtc = firstTurn.StartedUtc,
            lastUpdatedUtc = lastTurn.CompletedUtc ?? lastTurn.StartedUtc,
            anyLegalHold = turns.Any(t => t.LegalHold),
            turns = turns.Select(t => new
            {
                chatLogId = t.AiChatLogId,
                startedUtc = t.StartedUtc,
                status = t.Status,
                provider = t.Provider,
                model = t.Model,
                questionRedacted = t.QuestionRedacted,
                answerRedacted = t.AnswerRedacted,
                inputTokens = t.InputTokens,
                outputTokens = t.OutputTokens,
                latencyMilliseconds = t.LatencyMilliseconds,
                safeFailureCode = t.SafeFailureCode,
                legalHold = t.LegalHold,
                toolCalls = toolsByTurn.TryGetValue(t.AiChatLogId, out var list) ? list : []
            }).ToList()
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Ask(
        [FromBody] AiAskRequestViewModel? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        if (request == null || string.IsNullOrWhiteSpace(request.Question))
        {
            return BadRequest(new
            {
                status = "InvalidRequest",
                errorMessage = "Please enter a question for the AI Assistant."
            });
        }

        // Prevent writing into another user's session ID.
        Guid? verifiedSessionId = null;
        if (request.SessionId.HasValue && request.SessionId.Value != Guid.Empty)
        {
            var existingWithId = (await _chatLogFacade.GetAiChatLogsAsync())
                .Where(x => x.CorrelationId == request.SessionId.Value)
                .ToList();

            if (existingWithId.Any(x => x.UserId != userId))
                return Forbid();

            verifiedSessionId = request.SessionId.Value;
        }

        var history = request.History?
            .Where(h => !string.IsNullOrWhiteSpace(h.Role) && !string.IsNullOrWhiteSpace(h.Content))
            .Select(h => new AiConversationTurn(h.Role, h.Content))
            .ToList();

        var response = await _assistantService.AskAsync(
            new AiAssistantRequest(userId, User.IsInRole("Owner"), request.Question, history, verifiedSessionId),
            cancellationToken);

        return Json(new
        {
            chatLogId = response.ChatLogId,
            sessionId = response.SessionId,
            title = BuildTitle(request.Question),
            status = response.Status,
            answer = response.Answer,
            provider = response.Provider,
            model = response.Model,
            inputTokens = response.InputTokens,
            outputTokens = response.OutputTokens,
            latencyMilliseconds = response.LatencyMilliseconds,
            safeFailureCode = response.SafeFailureCode,
            errorMessage = response.ErrorMessage,
            startedUtc = response.StartedUtc,
            toolCalls = response.ToolCalls.Select(t => new
            {
                stepNo = t.StepNo,
                toolName = t.ToolName,
                outcomeCode = t.OutcomeCode,
                dataAsOfUtc = t.DataAsOfUtc,
                wasTruncated = t.WasTruncated,
                descriptorJson = t.DescriptorJson
            })
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(long id)
    {
        if (id <= 0)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var chat = await _chatLogFacade.GetAiChatLogByIdAsync(id);
        if (chat == null || chat.UserId != userId)
            return NotFound();

        var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
            .Where(x => x.AiChatLogId == id)
            .OrderBy(x => x.StepNo)
            .Select(t => new
            {
                stepNo = t.StepNo,
                toolName = t.ToolName,
                parametersRedactedJson = t.ParametersRedactedJson,
                resultDescriptorRedactedJson = t.ResultDescriptorRedactedJson,
                calledUtc = t.CalledUtc,
                dataAsOfUtc = t.DataAsOfUtc,
                wasTruncated = t.WasTruncated,
                safeOutcomeCode = t.SafeOutcomeCode
            })
            .ToList();

        return Json(new
        {
            aiChatLogId = chat.AiChatLogId,
            sessionId = chat.CorrelationId,
            startedUtc = chat.StartedUtc,
            completedUtc = chat.CompletedUtc,
            status = chat.Status,
            provider = chat.Provider,
            model = chat.Model,
            questionRedacted = chat.QuestionRedacted,
            answerRedacted = chat.AnswerRedacted,
            inputTokens = chat.InputTokens,
            outputTokens = chat.OutputTokens,
            latencyMilliseconds = chat.LatencyMilliseconds,
            safeFailureCode = chat.SafeFailureCode,
            legalHold = chat.LegalHold,
            toolCalls
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSession(Guid id)
    {
        if (id == Guid.Empty)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var turns = (await _chatLogFacade.GetAiChatLogsAsync())
            .Where(x => x.UserId == userId && x.CorrelationId == id)
            .ToList();

        if (turns.Count == 0)
            return NotFound(new { errorMessage = "Conversation not found." });

        if (turns.Any(t => t.LegalHold))
            return Conflict(new { errorMessage = "This conversation is under legal hold and cannot be deleted." });

        try
        {
            var turnIds = turns.Select(t => t.AiChatLogId).ToHashSet();
            var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
                .Where(x => turnIds.Contains(x.AiChatLogId))
                .ToList();

            foreach (var toolCall in toolCalls)
                await _toolCallLogFacade.DeleteAiToolCallLogAsync(toolCall.ToolCallId);

            foreach (var turn in turns)
                await _chatLogFacade.DeleteAiChatLogAsync(turn.AiChatLogId);

            return Json(new { deleted = true, sessionId = id });
        }
        catch
        {
            return StatusCode(500, new { errorMessage = "The conversation could not be deleted. Please try again." });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id)
    {
        if (id <= 0)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var chat = await _chatLogFacade.GetAiChatLogByIdAsync(id);
        if (chat == null || chat.UserId != userId)
            return NotFound();

        if (chat.LegalHold)
        {
            TempData["ErrorMessage"] = "This conversation is under legal hold and cannot be deleted.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var toolCalls = (await _toolCallLogFacade.GetAiToolCallLogsAsync())
                .Where(x => x.AiChatLogId == id)
                .ToList();

            foreach (var toolCall in toolCalls)
                await _toolCallLogFacade.DeleteAiToolCallLogAsync(toolCall.ToolCallId);

            await _chatLogFacade.DeleteAiChatLogAsync(id);
            TempData["SuccessMessage"] = "Conversation history deleted.";
        }
        catch
        {
            TempData["ErrorMessage"] = "The conversation could not be deleted. Please try again.";
        }

        return RedirectToAction(nameof(Index));
    }

    private static List<AiConversationSessionSummaryViewModel> BuildSessionSummaries(List<AiChatLog> logs)
    {
        return logs
            .GroupBy(x => x.CorrelationId)
            .Select(g =>
            {
                var ordered = g.OrderBy(x => x.StartedUtc).ThenBy(x => x.AiChatLogId).ToList();
                var first = ordered[0];
                var last = ordered[^1];
                return new AiConversationSessionSummaryViewModel
                {
                    SessionId = g.Key,
                    Title = BuildTitle(first.QuestionRedacted),
                    StartedUtc = first.StartedUtc,
                    LastUpdatedUtc = last.CompletedUtc ?? last.StartedUtc,
                    TurnCount = ordered.Count,
                    LastStatus = last.Status,
                    AnyLegalHold = ordered.Any(x => x.LegalHold)
                };
            })
            .OrderByDescending(s => s.LastUpdatedUtc)
            .Take(50)
            .ToList();
    }

    private static string BuildTitle(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
            return "New conversation";

        var singleLine = question.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 64 ? singleLine : singleLine[..61] + "...";
    }

    private bool TryGetCurrentUserId(out Guid userId)
    {
        var userIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(userIdValue, out userId);
    }
}
