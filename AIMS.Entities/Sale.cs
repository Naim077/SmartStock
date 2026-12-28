using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace AIMS.Entities;

[Table("Sale", Schema = "ss")]
public class Sale
{
    [Key]
    public long DocumentId { get; set; }
    public long CustomerId { get; set; }
    public long WarehouseId { get; set; }
    [Column(TypeName = "nvarchar(max)")]
    public string CustomerNameSnapshot { get; set; } = null!;
    [Column(TypeName = "decimal(18, 2)")]
    public decimal InvoiceDiscountAmount { get; set; }
    [Column(TypeName = "decimal(18, 2)")]
    public decimal TotalAmount { get; set; }

    [Column(TypeName = "decimal(18, 2)")]
    public decimal? CheckoutPaymentAmount { get; set; }

    // Walk-in checkout tender is captured on the sale draft and posted as a
    // customer receipt atomically with the sale. It is not a posted payment
    // until the sale itself is fulfilled.
    [Column(TypeName = "nvarchar(max)")]
    public string? CheckoutPaymentMethod { get; set; }

    [Column(TypeName = "nvarchar(max)")]
    public string? CheckoutPaymentReference { get; set; }

    [Column(TypeName = "decimal(18, 2)")]
    public decimal? CheckoutCashTenderedAmount { get; set; }
}
