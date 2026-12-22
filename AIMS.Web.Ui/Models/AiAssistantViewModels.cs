using AIMS.Web.Ui.Services;

namespace AIMS.Web.Ui.Models;

public sealed class AiAssistantPageViewModel
{
    public required AiAssistantStatus Status { get; init; }
    public required List<AiConversationSessionSummaryViewModel> Sessions { get; init; }
    public Guid? ActiveSessionId { get; init; }
    public bool IsOwner { get; init; }
}

public sealed class AiConversationSessionSummaryViewModel
{
    public Guid SessionId { get; init; }
    public string Title { get; init; } = string.Empty;
    public DateTime StartedUtc { get; init; }
    public DateTime LastUpdatedUtc { get; init; }
    public int TurnCount { get; init; }
    public string LastStatus { get; init; } = "Completed";
    public bool AnyLegalHold { get; init; }
}

public sealed class AiAskRequestViewModel
{
    public Guid? SessionId { get; set; }
    public string Question { get; set; } = string.Empty;
    public List<AiConversationTurnViewModel>? History { get; set; }
}

public sealed class AiConversationTurnViewModel
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}
