using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261227193000_AddCustomerIdentityLink")]
public sealed class AddCustomerIdentityLink : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "UserId",
            schema: "ss",
            table: "Customer",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Customer_UserId",
            schema: "ss",
            table: "Customer",
            column: "UserId",
            unique: true,
            filter: "[UserId] IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "FK_Customer_AspNetUsers_UserId",
            schema: "ss",
            table: "Customer",
            column: "UserId",
            principalTable: "AspNetUsers",
            principalColumn: "Id",
            onDelete: ReferentialAction.NoAction);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Customer_AspNetUsers_UserId",
            schema: "ss",
            table: "Customer");

        migrationBuilder.DropIndex(
            name: "IX_Customer_UserId",
            schema: "ss",
            table: "Customer");

        migrationBuilder.DropColumn(
            name: "UserId",
            schema: "ss",
            table: "Customer");
    }
}
