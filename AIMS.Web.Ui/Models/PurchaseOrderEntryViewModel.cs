using System.ComponentModel.DataAnnotations;
namespace AIMS.Web.Ui.Models;

public sealed class PurchaseOrderEntryViewModel
{
    public long DocumentId { get; set; }
    [Range(1, long.MaxValue)] public long SupplierId { get; set; }
    [Range(1, long.MaxValue)] public long WarehouseId { get; set; }
    public DateTime? ExpectedDate { get; set; }
    [MinLength(1, ErrorMessage = "Add at least one product line.")] public List<PurchaseOrderEntryLineViewModel> Lines { get; set; } = new();
}
public sealed class PurchaseOrderEntryLineViewModel
{
    [Range(1, long.MaxValue)] public long ProductId { get; set; }
    [Range(typeof(decimal), "0.01", "999999999")] public decimal Quantity { get; set; } = 1;
    [Range(typeof(decimal), "0", "999999999")] public decimal UnitCost { get; set; }
}