using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Entities;

[Table("WarehouseUserAssignment", Schema = "ss")]
[PrimaryKey(nameof(WarehouseId), nameof(UserId))]
[Index(nameof(UserId), nameof(WarehouseId))]
[Index(nameof(UserId), IsUnique = true, Filter = "[IsPrimary] = 1")]
public class WarehouseUserAssignment
{
    public long WarehouseId { get; set; }
    public Guid UserId { get; set; }
    public bool IsPrimary { get; set; }
    public DateTime AssignedUtc { get; set; } = DateTime.UtcNow;
}
