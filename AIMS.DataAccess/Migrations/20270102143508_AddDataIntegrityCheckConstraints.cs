using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AIMS.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class AddDataIntegrityCheckConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_StockBalance_Quantity_NonNegative",
                schema: "ss",
                table: "StockBalance",
                sql: "[Quantity] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SaleLine_Quantity_Positive",
                schema: "ss",
                table: "SaleLine",
                sql: "[Quantity] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseOrderLine_OrderedQuantity_Positive",
                schema: "ss",
                table: "PurchaseOrderLine",
                sql: "[OrderedQuantity] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ProductStockBalance_Quantity_NonNegative",
                schema: "ss",
                table: "ProductStockBalance",
                sql: "[Quantity] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Product_Prices_NonNegative",
                schema: "ss",
                table: "Product",
                sql: "[SellingUnitPrice] >= 0 AND [DefaultPurchaseUnitCost] >= 0 AND [ManualReorderPoint] >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockBalance_Quantity_NonNegative",
                schema: "ss",
                table: "StockBalance");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SaleLine_Quantity_Positive",
                schema: "ss",
                table: "SaleLine");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseOrderLine_OrderedQuantity_Positive",
                schema: "ss",
                table: "PurchaseOrderLine");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ProductStockBalance_Quantity_NonNegative",
                schema: "ss",
                table: "ProductStockBalance");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Product_Prices_NonNegative",
                schema: "ss",
                table: "Product");
        }
    }
}
