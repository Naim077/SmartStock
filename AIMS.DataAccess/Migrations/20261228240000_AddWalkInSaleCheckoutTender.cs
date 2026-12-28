using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261228240000_AddWalkInSaleCheckoutTender")]
public sealed class AddWalkInSaleCheckoutTender : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "CheckoutPaymentAmount",
            schema: "ss",
            table: "Sale",
            type: "decimal(18, 2)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CheckoutPaymentMethod",
            schema: "ss",
            table: "Sale",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CheckoutPaymentReference",
            schema: "ss",
            table: "Sale",
            type: "nvarchar(max)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "CheckoutCashTenderedAmount",
            schema: "ss",
            table: "Sale",
            type: "decimal(18, 2)",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CheckoutPaymentAmount",
            schema: "ss",
            table: "Sale");

        migrationBuilder.DropColumn(
            name: "CheckoutPaymentMethod",
            schema: "ss",
            table: "Sale");

        migrationBuilder.DropColumn(
            name: "CheckoutPaymentReference",
            schema: "ss",
            table: "Sale");

        migrationBuilder.DropColumn(
            name: "CheckoutCashTenderedAmount",
            schema: "ss",
            table: "Sale");
    }
}
