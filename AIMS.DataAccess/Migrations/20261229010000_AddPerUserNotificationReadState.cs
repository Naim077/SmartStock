using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261229010000_AddPerUserNotificationReadState")]
public sealed class AddPerUserNotificationReadState : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NotificationRead",
            schema: "ss",
            columns: table => new
            {
                AlertId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ReadUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationRead", x => new { x.AlertId, x.UserId });
                table.ForeignKey(
                    name: "FK_NotificationRead_Alert_AlertId",
                    column: x => x.AlertId,
                    principalSchema: "ss",
                    principalTable: "Alert",
                    principalColumn: "AlertId",
                    onDelete: ReferentialAction.NoAction);
                table.ForeignKey(
                    name: "FK_NotificationRead_UserProfile_UserId",
                    column: x => x.UserId,
                    principalSchema: "ss",
                    principalTable: "UserProfile",
                    principalColumn: "UserId",
                    onDelete: ReferentialAction.NoAction);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationRead_UserId_ReadUtc",
            schema: "ss",
            table: "NotificationRead",
            columns: new[] { "UserId", "ReadUtc" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "NotificationRead", schema: "ss");
    }
}
