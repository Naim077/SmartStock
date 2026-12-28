using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261228210000_UniqueGoodsReceiptReversal")]
public sealed class UniqueGoodsReceiptReversal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_GoodsReceiptReversal_OriginalGoodsReceiptId",
            schema: "ss",
            table: "GoodsReceiptReversal");

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptReversal_OriginalGoodsReceiptId",
            schema: "ss",
            table: "GoodsReceiptReversal",
            column: "OriginalGoodsReceiptId",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_GoodsReceiptReversal_OriginalGoodsReceiptId",
            schema: "ss",
            table: "GoodsReceiptReversal");

        migrationBuilder.CreateIndex(
            name: "IX_GoodsReceiptReversal_OriginalGoodsReceiptId",
            schema: "ss",
            table: "GoodsReceiptReversal",
            column: "OriginalGoodsReceiptId");
    }
}
