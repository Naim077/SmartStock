namespace AIMS.Web.Ui.Models;

public sealed class CustomerReturnRequestReviewViewModel
{
    public long RequestId { get; set; }
    public long SaleId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? RejectionReason { get; set; }
    public long? ReturnDocumentId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public List<CustomerReturnRequestReviewLineViewModel> Lines { get; set; } = new();
}

public sealed class CustomerReturnRequestReviewLineViewModel
{
    public string ProductName { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
}
