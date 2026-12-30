namespace AIMS.Web.Ui.Models;

public sealed class AuditLogRowViewModel
{
    public long AuditLogId { get; set; }
    public DateTime OccurredUtc { get; set; }
    public string ActorDisplayName { get; set; } = "System";
    public string ActionDisplayName { get; set; } = string.Empty;
    public string EntityDisplayName { get; set; } = string.Empty;
    public string ReferenceDisplayName { get; set; } = "—";
    public string Outcome { get; set; } = string.Empty;
}
