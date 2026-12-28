using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261227234000_AddCustomerReturnRequests")]
public sealed class AddCustomerReturnRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "CustomerReturnRequest", schema: "ss",
            columns: table => new
            {
                CustomerReturnRequestId = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                CustomerId = table.Column<long>(type: "bigint", nullable: false),
                OriginalSaleId = table.Column<long>(type: "bigint", nullable: false),
                RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(max)", nullable: false),
                RejectionReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ReturnDocumentId = table.Column<long>(type: "bigint", nullable: true),
                ReviewedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                ReviewedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerReturnRequest", x => x.CustomerReturnRequestId);
                table.ForeignKey(name: "FK_CustomerReturnRequest_Customer_CustomerId", column: x => x.CustomerId,
                    principalSchema: "ss", principalTable: "Customer", principalColumn: "CustomerId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerReturnRequest_Sale_OriginalSaleId", column: x => x.OriginalSaleId,
                    principalSchema: "ss", principalTable: "Sale", principalColumn: "DocumentId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerReturnRequest_SalesReturn_ReturnDocumentId", column: x => x.ReturnDocumentId,
                    principalSchema: "ss", principalTable: "SalesReturn", principalColumn: "DocumentId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerReturnRequest_UserProfile_ReviewedByUserId", column: x => x.ReviewedByUserId,
                    principalSchema: "ss", principalTable: "UserProfile", principalColumn: "UserId", onDelete: ReferentialAction.NoAction);
            });

        migrationBuilder.CreateTable(
            name: "CustomerReturnRequestLine", schema: "ss",
            columns: table => new
            {
                CustomerReturnRequestLineId = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                CustomerReturnRequestId = table.Column<long>(type: "bigint", nullable: false),
                OriginalSaleLineId = table.Column<long>(type: "bigint", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                ProductNameSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                UnitSnapshot = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(18, 2)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerReturnRequestLine", x => x.CustomerReturnRequestLineId);
                table.ForeignKey(name: "FK_CustomerReturnRequestLine_CustomerReturnRequest_CustomerReturnRequestId",
                    column: x => x.CustomerReturnRequestId, principalSchema: "ss",
                    principalTable: "CustomerReturnRequest", principalColumn: "CustomerReturnRequestId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_CustomerReturnRequestLine_SaleLine_OriginalSaleLineId", column: x => x.OriginalSaleLineId,
                    principalSchema: "ss", principalTable: "SaleLine", principalColumn: "LineId", onDelete: ReferentialAction.NoAction);
            });

        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequest_CustomerId", schema: "ss", table: "CustomerReturnRequest", column: "CustomerId");
        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequest_OriginalSaleId", schema: "ss", table: "CustomerReturnRequest", column: "OriginalSaleId");
        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequest_ReturnDocumentId", schema: "ss", table: "CustomerReturnRequest", column: "ReturnDocumentId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequest_ReviewedByUserId", schema: "ss", table: "CustomerReturnRequest", column: "ReviewedByUserId");
        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequest_CustomerId_RequestKey", schema: "ss",
            table: "CustomerReturnRequest", columns: new[] { "CustomerId", "RequestKey" }, unique: true);

        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequestLine_CustomerReturnRequestId_OriginalSaleLineId", schema: "ss",
            table: "CustomerReturnRequestLine", columns: new[] { "CustomerReturnRequestId", "OriginalSaleLineId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_CustomerReturnRequestLine_OriginalSaleLineId", schema: "ss", table: "CustomerReturnRequestLine", column: "OriginalSaleLineId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "CustomerReturnRequestLine", schema: "ss");
        migrationBuilder.DropTable(name: "CustomerReturnRequest", schema: "ss");
    }
}
