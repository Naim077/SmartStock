using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AIMS.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class SyncCurrentModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SuggestionConversion_UserProfile_ReviewedByUserId",
                schema: "ss",
                table: "SuggestionConversion");

            migrationBuilder.DropIndex(
                name: "IX_SuggestionConversion_ReviewedByUserId",
                schema: "ss",
                table: "SuggestionConversion");

            migrationBuilder.DropIndex(
                name: "IX_IdempotencyRequest_ActorUserId",
                schema: "ss",
                table: "IdempotencyRequest");

            migrationBuilder.DropColumn(
                name: "DestinationProductBatchId",
                schema: "ss",
                table: "GoodsReceiptLine");

            migrationBuilder.CreateIndex(
                name: "IX_StockChangeLine_DestinationProductBatchId_ProductId",
                schema: "ss",
                table: "StockChangeLine",
                columns: new[] { "DestinationProductBatchId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_StockChange_DestinationWarehouseId",
                schema: "ss",
                table: "StockChange",
                column: "DestinationWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_StockChange_WarehouseId",
                schema: "ss",
                table: "StockChange",
                column: "WarehouseId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockChangeLine_DestinationProductBatchId_ProductId",
                schema: "ss",
                table: "StockChangeLine");

            migrationBuilder.DropIndex(
                name: "IX_StockChange_DestinationWarehouseId",
                schema: "ss",
                table: "StockChange");

            migrationBuilder.DropIndex(
                name: "IX_StockChange_WarehouseId",
                schema: "ss",
                table: "StockChange");

            migrationBuilder.AddColumn<long>(
                name: "DestinationProductBatchId",
                schema: "ss",
                table: "GoodsReceiptLine",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SuggestionConversion_ReviewedByUserId",
                schema: "ss",
                table: "SuggestionConversion",
                column: "ReviewedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRequest_ActorUserId",
                schema: "ss",
                table: "IdempotencyRequest",
                column: "ActorUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_SuggestionConversion_UserProfile_ReviewedByUserId",
                schema: "ss",
                table: "SuggestionConversion",
                column: "ReviewedByUserId",
                principalSchema: "ss",
                principalTable: "UserProfile",
                principalColumn: "UserId");
        }
    }
}
