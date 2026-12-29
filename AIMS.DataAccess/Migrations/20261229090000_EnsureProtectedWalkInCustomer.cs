using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261229090000_EnsureProtectedWalkInCustomer")]
public sealed class EnsureProtectedWalkInCustomer : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Preserve one unlinked existing Walk-in record when available. Other
        // legacy rows marked Walk-in become ordinary customers without losing
        // their history, contact details, balances, or identity links.
        migrationBuilder.Sql("""
            SET XACT_ABORT ON;

            DECLARE @WalkInCustomerId bigint;

            SELECT TOP (1) @WalkInCustomerId = [CustomerId]
            FROM [ss].[Customer] WITH (UPDLOCK, HOLDLOCK)
            WHERE [IsWalkIn] = 1 AND [UserId] IS NULL
            ORDER BY [CustomerId];

            UPDATE [ss].[Customer]
            SET [IsWalkIn] = 0
            WHERE [IsWalkIn] = 1
              AND ([CustomerId] <> @WalkInCustomerId OR @WalkInCustomerId IS NULL);

            IF @WalkInCustomerId IS NULL
            BEGIN
                INSERT INTO [ss].[Customer]
                    ([Name], [Email], [Phone], [Address], [CreditLimit], [IsWalkIn], [IsActive], [UserId])
                VALUES
                    (N'Walk-in Customer', NULL, NULL, NULL, 0.00, 1, 1, NULL);
            END
            ELSE
            BEGIN
                UPDATE [ss].[Customer]
                SET [Name] = N'Walk-in Customer',
                    [Email] = NULL,
                    [Phone] = NULL,
                    [Address] = NULL,
                    [CreditLimit] = 0.00,
                    [IsWalkIn] = 1,
                    [IsActive] = 1,
                    [UserId] = NULL
                WHERE [CustomerId] = @WalkInCustomerId;
            END;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_Customer_IsWalkIn",
            schema: "ss",
            table: "Customer",
            column: "IsWalkIn",
            unique: true,
            filter: "[IsWalkIn] = 1");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Customer_IsWalkIn",
            schema: "ss",
            table: "Customer");

        // The provisioned customer is intentionally retained on downgrade so
        // sales history and any new references are never deleted.
    }
}
