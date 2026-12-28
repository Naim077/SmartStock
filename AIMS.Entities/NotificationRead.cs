using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("NotificationRead", Schema = "ss")]
public sealed class NotificationRead
{
    public long AlertId { get; set; }
    public Guid UserId { get; set; }
    public DateTime ReadUtc { get; set; }
}
