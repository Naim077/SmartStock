using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("CustomerReturnRequestLine", Schema = "ss")]
public sealed class CustomerReturnRequestLine
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long CustomerReturnRequestLineId { get; set; }
    public long CustomerReturnRequestId { get; set; }
    public long OriginalSaleLineId { get; set; }
    public long ProductId { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string ProductNameSnapshot { get; set; } = null!;
    [Column(TypeName = "nvarchar(max)")]
    public string UnitSnapshot { get; set; } = null!;
    [Column(TypeName = "decimal(18, 2)")]
    public decimal Quantity { get; set; }
}
