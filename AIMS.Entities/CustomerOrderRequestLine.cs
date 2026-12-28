using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("CustomerOrderRequestLine", Schema = "ss")]
public sealed class CustomerOrderRequestLine
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long CustomerOrderRequestLineId { get; set; }
    public long CustomerOrderRequestId { get; set; }
    public short LineNumber { get; set; }
    public long ProductId { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string ProductNameSnapshot { get; set; } = null!;
    [Column(TypeName = "nvarchar(max)")]
    public string UnitSnapshot { get; set; } = null!;
    [Column(TypeName = "decimal(18, 2)")]
    public decimal Quantity { get; set; }
    [Column(TypeName = "decimal(18, 2)")]
    public decimal UnitPriceAtSubmission { get; set; }
}
