using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("RefundObligation", Schema = "ss")]
public sealed class RefundObligation
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long RefundObligationId { get; set; }

    public long SourceDocumentId { get; set; }
    public long CustomerId { get; set; }

    [Column(TypeName = "decimal(18, 2)")]
    public decimal Amount { get; set; }

    [Column(TypeName = "nvarchar(max)")]
    public string CurrencyCode { get; set; } = "BDT";

    [Column(TypeName = "nvarchar(max)")]
    public string Reason { get; set; } = null!;

    [Column(TypeName = "nvarchar(max)")]
    public string Status { get; set; } = "Open";

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? ResolvedUtc { get; set; }

    [Column(TypeName = "nvarchar(max)")]
    public string? ResolutionReference { get; set; }
}
