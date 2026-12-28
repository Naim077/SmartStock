using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261228220000_UniquePaymentReversal")]
public sealed class UniquePaymentReversal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PaymentReversal_OriginalPaymentId",
            schema: "ss",
            table: "PaymentReversal");

        migrationBuilder.CreateIndex(
            name: "IX_PaymentReversal_OriginalPaymentId",
            schema: "ss",
            table: "PaymentReversal",
            column: "OriginalPaymentId",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_PaymentReversal_OriginalPaymentId",
            schema: "ss",
            table: "PaymentReversal");

        migrationBuilder.CreateIndex(
            name: "IX_PaymentReversal_OriginalPaymentId",
            schema: "ss",
            table: "PaymentReversal",
            column: "OriginalPaymentId");
    }
}
