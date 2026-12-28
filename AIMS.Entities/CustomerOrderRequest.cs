using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AIMS.Entities;

[Table("CustomerOrderRequest", Schema = "ss")]
public sealed class CustomerOrderRequest
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long CustomerOrderRequestId { get; set; }
    public long CustomerId { get; set; }
    public Guid RequestKey { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string Status { get; set; } = "Submitted";
    [Column(TypeName = "nvarchar(max)")]
    public string CurrencyCode { get; set; } = "BDT";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string? RejectionReason { get; set; }
    public long? ConvertedSaleId { get; set; }
}
