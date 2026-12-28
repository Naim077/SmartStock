using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261227230000_AddCustomerSettlementPosting")]
public sealed class AddCustomerSettlementPosting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(name: "AppliedToSaleId", schema: "ss", table: "Payment", type: "bigint", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_Payment_AppliedToSaleId", schema: "ss", table: "Payment", column: "AppliedToSaleId");
        migrationBuilder.AddForeignKey(name: "FK_Payment_Sale_AppliedToSaleId", schema: "ss", table: "Payment",
            column: "AppliedToSaleId", principalSchema: "ss", principalTable: "Sale", principalColumn: "DocumentId", onDelete: ReferentialAction.NoAction);

        migrationBuilder.CreateTable(
            name: "RefundObligation", schema: "ss",
            columns: table => new
            {
                RefundObligationId = table.Column<long>(type: "bigint", nullable: false).Annotation("SqlServer:Identity", "1, 1"),
                SourceDocumentId = table.Column<long>(type: "bigint", nullable: false),
                CustomerId = table.Column<long>(type: "bigint", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18, 2)", nullable: false),
                CurrencyCode = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ResolvedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                ResolutionReference = table.Column<string>(type: "nvarchar(max)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RefundObligation", x => x.RefundObligationId);
                table.ForeignKey(name: "FK_RefundObligation_Customer_CustomerId", column: x => x.CustomerId,
                    principalSchema: "ss", principalTable: "Customer", principalColumn: "CustomerId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_RefundObligation_Document_SourceDocumentId", column: x => x.SourceDocumentId,
                    principalSchema: "ss", principalTable: "Document", principalColumn: "DocumentId", onDelete: ReferentialAction.NoAction);
                table.ForeignKey(name: "FK_RefundObligation_UserProfile_CreatedByUserId", column: x => x.CreatedByUserId,
                    principalSchema: "ss", principalTable: "UserProfile", principalColumn: "UserId", onDelete: ReferentialAction.NoAction);
            });
        migrationBuilder.CreateIndex(name: "IX_RefundObligation_SourceDocumentId", schema: "ss", table: "RefundObligation", column: "SourceDocumentId", unique: true);
        migrationBuilder.CreateIndex(name: "IX_RefundObligation_CustomerId", schema: "ss", table: "RefundObligation", column: "CustomerId");
        migrationBuilder.CreateIndex(name: "IX_RefundObligation_CreatedByUserId", schema: "ss", table: "RefundObligation", column: "CreatedByUserId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "RefundObligation", schema: "ss");
        migrationBuilder.DropForeignKey(name: "FK_Payment_Sale_AppliedToSaleId", schema: "ss", table: "Payment");
        migrationBuilder.DropIndex(name: "IX_Payment_AppliedToSaleId", schema: "ss", table: "Payment");
        migrationBuilder.DropColumn(name: "AppliedToSaleId", schema: "ss", table: "Payment");
    }
}
