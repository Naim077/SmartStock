using System;
using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261231180000_AddPickupFulfilmentWorkflow")]
public partial class AddPickupFulfilmentWorkflow : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PickupFulfilment",
            schema: "ss",
            columns: table => new
            {
                PickupFulfilmentId = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SaleId = table.Column<long>(type: "bigint", nullable: false),
                WarehouseId = table.Column<long>(type: "bigint", nullable: false),
                PickupLocationNameSnapshot = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                PickupLocationAddressSnapshot = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Status = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ReadyUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                ReadyByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CollectedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                CollectedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                CollectionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PickupFulfilment", x => x.PickupFulfilmentId);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PickupFulfilment_SaleId",
            schema: "ss",
            table: "PickupFulfilment",
            column: "SaleId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PickupFulfilment_WarehouseId_Status",
            schema: "ss",
            table: "PickupFulfilment",
            columns: new[] { "WarehouseId", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PickupFulfilment",
            schema: "ss");
    }
}
