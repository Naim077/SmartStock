using System.Security.Claims;
using AIMS.Web.Ui.Models;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AIMS.Web.Ui.Controllers;

[Authorize(Roles = "Owner,Manager")]
public class AiAssistantController : Controller
{
    private readonly IAiAssistantService _assistantService;

    public AiAssistantController(IAiAssistantService assistantService)
    {
        _assistantService = assistantService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(Guid? session, CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var isOwner = User.IsInRole("Owner");
        var status = await _assistantService.GetStatusAsync(userId, isOwner, cancellationToken);
        var sessionDtos = await _assistantService.GetSessionsAsync(userId, cancellationToken);

        var sessions = sessionDtos.Select(s => new AiConversationSessionSummaryViewModel
        {
            SessionId = s.SessionId,
            Title = s.Title,
            StartedUtc = s.StartedUtc,
            LastUpdatedUtc = s.LastUpdatedUtc,
            TurnCount = s.TurnCount,
            LastStatus = s.LastStatus,
            AnyLegalHold = s.AnyLegalHold
        }).ToList();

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
    public async Task<IActionResult> Session(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var detail = await _assistantService.GetSessionAsync(id, userId, cancellationToken);
        if (detail == null)
            return NotFound();

        return Json(detail);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("AiAssistant")]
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

        var history = request.History?
            .Where(h => !string.IsNullOrWhiteSpace(h.Role) && !string.IsNullOrWhiteSpace(h.Content))
            .Select(h => new AiConversationTurn(h.Role, h.Content))
            .ToList();

        var response = await _assistantService.AskAsync(
            new AiAssistantRequest(userId, User.IsInRole("Owner"), request.Question, history, request.SessionId),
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
            toolCalls = response.ToolCalls
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(long id, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var detail = await _assistantService.GetChatDetailAsync(id, userId, cancellationToken);
        if (detail == null)
            return NotFound();

        return Json(detail);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSession(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var result = await _assistantService.DeleteSessionAsync(id, userId, cancellationToken);
        if (result.Deleted)
            return Json(new { deleted = true, sessionId = id });

        return StatusCode(result.StatusCode, new { errorMessage = result.ErrorMessage ?? "The conversation could not be deleted." });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(long id, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return NotFound();

        if (!TryGetCurrentUserId(out var userId))
            return Forbid();

        var result = await _assistantService.DeleteChatAsync(id, userId, cancellationToken);
        TempData[result.Deleted ? "SuccessMessage" : "ErrorMessage"] = result.Deleted
            ? "Conversation history deleted."
            : (result.ErrorMessage ?? "The conversation could not be deleted. Please try again.");

        return RedirectToAction(nameof(Index));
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
