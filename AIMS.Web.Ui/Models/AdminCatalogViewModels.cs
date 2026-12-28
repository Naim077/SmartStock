using AIMS.Entities;
using System.ComponentModel.DataAnnotations;
namespace AIMS.Web.Ui.Models;

public sealed class ProductIndexViewModel
{
    public List<ProductRowViewModel> Rows { get; set; } = new(); public List<Category> Categories { get; set; } = new();
    public string Search { get; set; } = ""; public long? CategoryId { get; set; }
    public string Status { get; set; } = "All";
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 12;
    public int TotalFilteredProducts { get; set; }
    public int TotalPages { get; set; } = 1;
    public int TotalProducts { get; set; }
    public int ActiveProducts { get; set; }
    public int LowStockProducts { get; set; }
    public decimal InventoryValue { get; set; }
    public string CurrencyCode { get; set; } = "BDT";
}
public sealed class ProductRowViewModel
{
    public Product Product { get; set; } = null!; public string CategoryName { get; set; } = "";
    public decimal OnHandQuantity { get; set; }
    public decimal InventoryValue { get; set; }
    public string StockStatus { get; set; } = "Out of stock";
}
public sealed class ProductFormViewModel
{
    public long ProductId { get; set; }
    [Required, StringLength(120)] public string Name { get; set; } = "";
    [StringLength(40)] public string Sku { get; set; } = "";
    [StringLength(64)] public string? Barcode { get; set; }
    [Range(1, long.MaxValue)] public long CategoryId { get; set; }
    public long? PreferredSupplierId { get; set; }
    [Required, StringLength(30)] public string BaseUnit { get; set; } = "piece";
    [Range(0, 2)] public byte QuantityScale { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999")] public decimal? QuantityIncrement { get; set; }
    [Range(typeof(decimal), "0", "999999999")] public decimal SellingUnitPrice { get; set; }
    [Range(typeof(decimal), "0", "999999999")] public decimal DefaultPurchaseUnitCost { get; set; }
    [Range(typeof(decimal), "0", "999999999")] public decimal ManualReorderPoint { get; set; }
    [Range(typeof(decimal), "0.01", "999999999")] public decimal PackQuantity { get; set; } = 1;
    [Range(typeof(decimal), "0.01", "999999999")] public decimal MinimumOrderQuantity { get; set; } = 1;
    [StringLength(500)] public string? ImageAssetReference { get; set; }
    public bool ExpiryTracked { get; set; }
}
public sealed class CategoryIndexViewModel
{
    public List<Category> Categories { get; set; } = new(); public Dictionary<long, int> ProductCounts { get; set; } = new();
}
public sealed class CategoryFormViewModel
{
    public long CategoryId { get; set; }
    public long? ParentCategoryId { get; set; }
    [Required, StringLength(100)] public string Name { get; set; } = "";
}
public sealed class DashboardViewModel
{
    public string BusinessName { get; set; } = "SmartStock"; public string CurrencyCode { get; set; } = "BDT";
    public DateTime BusinessDate { get; set; }
    public int ActiveProducts { get; set; }
    public decimal UnitsOnHand { get; set; }
    public decimal InventoryValue { get; set; }
    public int LowStockProducts { get; set; }
    public int OutOfStockProducts { get; set; }
    public decimal TodaySales { get; set; }
    public int TodayInvoices { get; set; }
    public int OpenPurchaseOrders { get; set; }
    public int DraftPurchaseOrders { get; set; }
    public decimal NetSalesLast30Days { get; set; }
    public decimal CostOfGoodsSoldLast30Days { get; set; }
    public decimal GrossMarginLast30Days { get; set; }
    public decimal GrossMarginPercentLast30Days { get; set; }
    public List<DashboardSalesTrendPointViewModel> SalesTrend30Days { get; set; } = new();
    public List<DashboardTopProductViewModel> TopProductsLast30Days { get; set; } = new();
    public List<DashboardStockRowViewModel> StockAlerts { get; set; } = new();
    public List<DashboardActivityViewModel> RecentActivity { get; set; } = new();
}
public sealed class DashboardSalesTrendPointViewModel
{
    public DateTime Date { get; set; }
    public decimal NetSales { get; set; }
    public int InvoiceCount { get; set; }
}
public sealed class DashboardTopProductViewModel
{
    public long ProductId { get; set; }
    public string Name { get; set; } = "";
    public string Sku { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal QuantitySold { get; set; }
    public decimal NetRevenue { get; set; }
    public decimal GrossMargin { get; set; }
}
public sealed class DashboardStockRowViewModel
{
    public string Name { get; set; } = ""; public string Sku { get; set; } = ""; public decimal Quantity { get; set; }
    public decimal ReorderPoint { get; set; }
    public string Unit { get; set; } = ""; public bool IsOutOfStock { get; set; }
}
public sealed class DashboardActivityViewModel
{
    public string Reference { get; set; } = ""; public string Type { get; set; } = ""; public string Status { get; set; } = "";
    public DateTime CreatedLocal { get; set; }
}