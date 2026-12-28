using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public class SaleEntryViewModel
{
    public long DocumentId { get; set; }

    [Required]
    [Range(1, long.MaxValue)]
    public long CustomerId { get; set; }

    [Required]
    [Range(1, long.MaxValue)]
    public long WarehouseId { get; set; }

    [Range(typeof(decimal), "0", "999999999")]
    public decimal CheckoutPaymentAmount { get; set; }

    [StringLength(50)]
    public string? CheckoutPaymentMethod { get; set; }

    [StringLength(200)]
    public string? CheckoutPaymentReference { get; set; }

    [Range(typeof(decimal), "0", "999999999")]
    public decimal? CheckoutCashTenderedAmount { get; set; }

    public List<SaleEntryLineViewModel> Lines { get; set; } = new();
}

public class SaleEntryLineViewModel
{
    [Required]
    [Range(1, long.MaxValue)]
    public long ProductId { get; set; }

    [Range(typeof(decimal), "0.01", "999999999")]
    public decimal Quantity { get; set; } = 1;

    [Range(typeof(decimal), "0", "999999999")]
    public decimal UnitPrice { get; set; }

    [Range(typeof(decimal), "0", "999999999")]
    public decimal DiscountAmount { get; set; }
}
