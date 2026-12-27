using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261227233000_AddCustomerOrderRequests")]
public sealed class AddCustomerOrderRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CustomerOrderRequest", schema: "ss",
            columns: table => new
            {
                CustomerOrderRequestId = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CustomerId = table.Column<long>(type: "bigint", nullable: false),
                RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CurrencyCode = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ReviewedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                RejectionReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ConvertedSaleId = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerOrderRequest", x => x.CustomerOrderRequestId);
                table.ForeignKey(name: "FK_CustomerOrderRequest_Customer_CustomerId", column: x => x.CustomerId,
                    principalSchema: "ss", principalTable: "Customer", principalColumn: "CustomerId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerOrderRequest_Sale_ConvertedSaleId", column: x => x.ConvertedSaleId,
                    principalSchema: "ss", principalTable: "Sale", principalColumn: "DocumentId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerOrderRequest_UserProfile_ReviewedByUserId", column: x => x.ReviewedByUserId,
                    principalSchema: "ss", principalTable: "UserProfile", principalColumn: "UserId", onDelete: ReferentialAction.NoAction);
            });

        migrationBuilder.CreateTable(
            name: "CustomerOrderRequestLine", schema: "ss",
            columns: table => new
            {
                CustomerOrderRequestLineId = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CustomerOrderRequestId = table.Column<long>(type: "bigint", nullable: false),
                LineNumber = table.Column<short>(type: "smallint", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                ProductNameSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                UnitSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(18, 2)", nullable: false),
                UnitPriceAtSubmission = table.Column<decimal>(type: "decimal(18, 2)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerOrderRequestLine", x => x.CustomerOrderRequestLineId);
                table.ForeignKey(name: "FK_CustomerOrderRequestLine_CustomerOrderRequest_CustomerOrderRequestId",
                    column: x => x.CustomerOrderRequestId, principalSchema: "ss",
                    principalTable: "CustomerOrderRequest", principalColumn: "CustomerOrderRequestId",
                    onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerOrderRequestLine_Product_ProductId", column: x => x.ProductId,
                    principalSchema: "ss", principalTable: "Product", principalColumn: "ProductId",
                    onDelete: ReferentialAction.NoAction);
            });

        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequest_CustomerId", schema: "ss", table: "CustomerOrderRequest", column: "CustomerId");
        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequest_ConvertedSaleId", schema: "ss", table: "CustomerOrderRequest", column: "ConvertedSaleId");
        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequest_ReviewedByUserId", schema: "ss", table: "CustomerOrderRequest", column: "ReviewedByUserId");
        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequest_CustomerId_RequestKey", schema: "ss",
            table: "CustomerOrderRequest", columns: new[] { "CustomerId", "RequestKey" }, unique: true);

        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequestLine_CustomerOrderRequestId_ProductId", schema: "ss",
            table: "CustomerOrderRequestLine", columns: new[] { "CustomerOrderRequestId", "ProductId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_CustomerOrderRequestLine_ProductId", schema: "ss", table: "CustomerOrderRequestLine", column: "ProductId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "CustomerOrderRequestLine", schema: "ss");
        migrationBuilder.DropTable(name: "CustomerOrderRequest", schema: "ss");
    }
}
