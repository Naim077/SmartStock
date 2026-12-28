using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("CustomerReturnRequest", Schema = "ss")]
public sealed class CustomerReturnRequest
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long CustomerReturnRequestId { get; set; }
    public long CustomerId { get; set; }
    public long OriginalSaleId { get; set; }
    public Guid RequestKey { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string Status { get; set; } = "Submitted";
    [Column(TypeName = "nvarchar(max)")]
    public string Reason { get; set; } = null!;
    [Column(TypeName = "nvarchar(max)")]
    public string? RejectionReason { get; set; }
    public long? ReturnDocumentId { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
