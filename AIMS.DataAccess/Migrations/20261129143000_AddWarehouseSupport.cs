using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129143000_AddWarehouseSupport")]
public partial class AddWarehouseSupport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE [ss].[Warehouse]
            (
                [WarehouseId] BIGINT IDENTITY(1,1) NOT NULL,
                [Code] NVARCHAR(50) NOT NULL,
                [Name] NVARCHAR(200) NOT NULL,
                [Address] NVARCHAR(500) NULL,
                [IsActive] BIT NOT NULL CONSTRAINT [DF_Warehouse_IsActive] DEFAULT (1),
                [CreatedUtc] DATETIME2 NOT NULL CONSTRAINT [DF_Warehouse_CreatedUtc] DEFAULT (SYSUTCDATETIME()),
                [RowVersion] ROWVERSION NOT NULL,
                CONSTRAINT [PK_Warehouse] PRIMARY KEY ([WarehouseId])
            );

            CREATE UNIQUE INDEX [IX_Warehouse_Code] ON [ss].[Warehouse] ([Code]);

            SET IDENTITY_INSERT [ss].[Warehouse] ON;
            INSERT INTO [ss].[Warehouse] ([WarehouseId], [Code], [Name], [Address], [IsActive], [CreatedUtc])
            VALUES (1, N'MAIN', N'Main Warehouse', NULL, 1, SYSUTCDATETIME());
            SET IDENTITY_INSERT [ss].[Warehouse] OFF;

            ALTER TABLE [ss].[ProductBatch]
                ADD [WarehouseId] BIGINT NOT NULL
                    CONSTRAINT [DF_ProductBatch_WarehouseId] DEFAULT (1);

            ALTER TABLE [ss].[PurchaseOrder]
                ADD [WarehouseId] BIGINT NOT NULL
                    CONSTRAINT [DF_PurchaseOrder_WarehouseId] DEFAULT (1);

            ALTER TABLE [ss].[Sale]
                ADD [WarehouseId] BIGINT NOT NULL
                    CONSTRAINT [DF_Sale_WarehouseId] DEFAULT (1);

            ALTER TABLE [ss].[ProductStockBalance]
                ADD [WarehouseId] BIGINT NOT NULL
                    CONSTRAINT [DF_ProductStockBalance_WarehouseId] DEFAULT (1);

            -- Defaults are migration-only backfill mechanisms. Future writes must
            -- explicitly identify the physical warehouse instead of silently using Main.
            ALTER TABLE [ss].[ProductBatch] DROP CONSTRAINT [DF_ProductBatch_WarehouseId];
            ALTER TABLE [ss].[PurchaseOrder] DROP CONSTRAINT [DF_PurchaseOrder_WarehouseId];
            ALTER TABLE [ss].[Sale] DROP CONSTRAINT [DF_Sale_WarehouseId];
            ALTER TABLE [ss].[ProductStockBalance] DROP CONSTRAINT [DF_ProductStockBalance_WarehouseId];

            ALTER TABLE [ss].[ProductStockBalance]
                DROP CONSTRAINT [PK_ProductStockBalance];

            ALTER TABLE [ss].[ProductStockBalance]
                ADD CONSTRAINT [PK_ProductStockBalance]
                PRIMARY KEY ([WarehouseId], [ProductId]);

            CREATE INDEX [IX_ProductBatch_WarehouseId] ON [ss].[ProductBatch] ([WarehouseId]);
            CREATE INDEX [IX_ProductStockBalance_ProductId] ON [ss].[ProductStockBalance] ([ProductId]);
            CREATE INDEX [IX_PurchaseOrder_WarehouseId] ON [ss].[PurchaseOrder] ([WarehouseId]);
            CREATE INDEX [IX_Sale_WarehouseId] ON [ss].[Sale] ([WarehouseId]);

            ALTER TABLE [ss].[ProductBatch] WITH CHECK
                ADD CONSTRAINT [FK_ProductBatch_Warehouse_WarehouseId]
                FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);

            ALTER TABLE [ss].[ProductStockBalance] WITH CHECK
                ADD CONSTRAINT [FK_ProductStockBalance_Warehouse_WarehouseId]
                FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);

            ALTER TABLE [ss].[PurchaseOrder] WITH CHECK
                ADD CONSTRAINT [FK_PurchaseOrder_Warehouse_WarehouseId]
                FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);

            ALTER TABLE [ss].[Sale] WITH CHECK
                ADD CONSTRAINT [FK_Sale_Warehouse_WarehouseId]
                FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);

            CREATE TABLE [ss].[WarehouseUserAssignment]
            (
                [WarehouseId] BIGINT NOT NULL,
                [UserId] UNIQUEIDENTIFIER NOT NULL,
                [IsPrimary] BIT NOT NULL CONSTRAINT [DF_WarehouseUserAssignment_IsPrimary] DEFAULT (0),
                [AssignedUtc] DATETIME2 NOT NULL CONSTRAINT [DF_WarehouseUserAssignment_AssignedUtc] DEFAULT (SYSUTCDATETIME()),
                CONSTRAINT [PK_WarehouseUserAssignment] PRIMARY KEY ([WarehouseId], [UserId]),
                CONSTRAINT [FK_WarehouseUserAssignment_Warehouse_WarehouseId]
                    FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]),
                CONSTRAINT [FK_WarehouseUserAssignment_UserProfile_UserId]
                    FOREIGN KEY ([UserId]) REFERENCES [ss].[UserProfile] ([UserId])
            );

            CREATE INDEX [IX_WarehouseUserAssignment_UserId_WarehouseId]
                ON [ss].[WarehouseUserAssignment] ([UserId], [WarehouseId]);

            CREATE UNIQUE INDEX [IX_WarehouseUserAssignment_UserId]
                ON [ss].[WarehouseUserAssignment] ([UserId])
                WHERE [IsPrimary] = 1;

            -- Preserve access to existing data by assigning every existing profile
            -- to the migrated Main Warehouse as its primary location.
            INSERT INTO [ss].[WarehouseUserAssignment]
                ([WarehouseId], [UserId], [IsPrimary], [AssignedUtc])
            SELECT 1, [UserId], 1, SYSUTCDATETIME()
            FROM [ss].[UserProfile];
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE [ss].[WarehouseUserAssignment];

            ALTER TABLE [ss].[ProductBatch] DROP CONSTRAINT [FK_ProductBatch_Warehouse_WarehouseId];
            ALTER TABLE [ss].[ProductStockBalance] DROP CONSTRAINT [FK_ProductStockBalance_Warehouse_WarehouseId];
            ALTER TABLE [ss].[PurchaseOrder] DROP CONSTRAINT [FK_PurchaseOrder_Warehouse_WarehouseId];
            ALTER TABLE [ss].[Sale] DROP CONSTRAINT [FK_Sale_Warehouse_WarehouseId];

            DROP INDEX [IX_ProductBatch_WarehouseId] ON [ss].[ProductBatch];
            DROP INDEX [IX_ProductStockBalance_ProductId] ON [ss].[ProductStockBalance];
            DROP INDEX [IX_PurchaseOrder_WarehouseId] ON [ss].[PurchaseOrder];
            DROP INDEX [IX_Sale_WarehouseId] ON [ss].[Sale];

            -- Downgrading to the old single-balance-per-product schema requires
            -- consolidating any quantities that were split across warehouses.
            SELECT
                [ProductId],
                SUM([Quantity]) AS [Quantity],
                SUM([InventoryValue]) AS [InventoryValue],
                MAX([MovementVersion]) AS [MovementVersion]
            INTO #ProductStockBalanceAggregate
            FROM [ss].[ProductStockBalance]
            GROUP BY [ProductId];

            DELETE FROM [ss].[ProductStockBalance];

            INSERT INTO [ss].[ProductStockBalance]
                ([WarehouseId], [ProductId], [Quantity], [InventoryValue], [MovementVersion], [LastPostingId])
            SELECT
                1, [ProductId], [Quantity], [InventoryValue], [MovementVersion], NULL
            FROM #ProductStockBalanceAggregate;

            DROP TABLE #ProductStockBalanceAggregate;

            ALTER TABLE [ss].[ProductStockBalance] DROP CONSTRAINT [PK_ProductStockBalance];
            ALTER TABLE [ss].[ProductStockBalance]
                ADD CONSTRAINT [PK_ProductStockBalance] PRIMARY KEY ([ProductId]);

            ALTER TABLE [ss].[ProductBatch] DROP COLUMN [WarehouseId];
            ALTER TABLE [ss].[ProductStockBalance] DROP COLUMN [WarehouseId];
            ALTER TABLE [ss].[PurchaseOrder] DROP COLUMN [WarehouseId];
            ALTER TABLE [ss].[Sale] DROP COLUMN [WarehouseId];

            DROP TABLE [ss].[Warehouse];
            """);
    }
}
