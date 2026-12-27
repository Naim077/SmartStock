namespace AIMS.Web.Ui.Models;

public sealed class CustomerOrderRequestConvertViewModel
{
    public long RequestId { get; set; }
    public long WarehouseId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "BDT";
    public List<CustomerOrderRequestConvertLineViewModel> Lines { get; set; } = new();
}

public sealed class CustomerOrderRequestConvertLineViewModel
{
    public string ProductName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal PriceAtSubmission { get; set; }
    public decimal CurrentPrice { get; set; }
}
