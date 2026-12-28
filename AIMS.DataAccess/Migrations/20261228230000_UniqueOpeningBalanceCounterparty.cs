using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261228230000_UniqueOpeningBalanceCounterparty")]
public sealed class UniqueOpeningBalanceCounterparty : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_OpeningAccountBalance_CustomerId",
            schema: "ss",
            table: "OpeningAccountBalance");

        migrationBuilder.DropIndex(
            name: "IX_OpeningAccountBalance_SupplierId",
            schema: "ss",
            table: "OpeningAccountBalance");

        migrationBuilder.CreateIndex(
            name: "IX_OpeningAccountBalance_CustomerId",
            schema: "ss",
            table: "OpeningAccountBalance",
            column: "CustomerId",
            unique: true,
            filter: "[CustomerId] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_OpeningAccountBalance_SupplierId",
            schema: "ss",
            table: "OpeningAccountBalance",
            column: "SupplierId",
            unique: true,
            filter: "[SupplierId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_OpeningAccountBalance_CustomerId",
            schema: "ss",
            table: "OpeningAccountBalance");

        migrationBuilder.DropIndex(
            name: "IX_OpeningAccountBalance_SupplierId",
            schema: "ss",
            table: "OpeningAccountBalance");

        migrationBuilder.CreateIndex(
            name: "IX_OpeningAccountBalance_CustomerId",
            schema: "ss",
            table: "OpeningAccountBalance",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_OpeningAccountBalance_SupplierId",
            schema: "ss",
            table: "OpeningAccountBalance",
            column: "SupplierId");
    }
}
