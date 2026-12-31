namespace AIMS.Web.Ui.Models;

public sealed class PickupOrderRowViewModel
{
    public long PickupFulfilmentId { get; set; }
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerPhone { get; set; } = string.Empty;
    public string Items { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public string BranchAddress { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime? ReadyUtc { get; set; }
    public DateTime? CollectedUtc { get; set; }
}
