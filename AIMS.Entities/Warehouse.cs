using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Entities;

[Table("Warehouse", Schema = "ss")]
[Index(nameof(Code), IsUnique = true)]
public class Warehouse
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long WarehouseId { get; set; }

    [Required, StringLength(50)]
    [Column(TypeName = "nvarchar(50)")]
    public string Code { get; set; } = string.Empty;

    [Required, StringLength(200)]
    [Column(TypeName = "nvarchar(200)")]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    [Column(TypeName = "nvarchar(500)")]
    public string? Address { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    [Timestamp]
    public byte[] RowVersion { get; set; } = null!;
}
