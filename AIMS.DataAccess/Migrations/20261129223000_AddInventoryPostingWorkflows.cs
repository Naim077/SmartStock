using AIMS.DataAccess;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AIMS.DataAccess.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261129223000_AddInventoryPostingWorkflows")]
public partial class AddInventoryPostingWorkflows : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE [ss].[StockChange]
                ADD [WarehouseId] BIGINT NULL,
                    [DestinationWarehouseId] BIGINT NULL;

            ALTER TABLE [ss].[StockChangeLine]
                ADD [DestinationProductBatchId] BIGINT NULL;

            ALTER TABLE [ss].[IdempotencyRequest]
                ALTER COLUMN [Operation] NVARCHAR(200) NOT NULL;

            DROP INDEX [IX_Posting_DocumentId_VersionNo] ON [ss].[Posting];
            CREATE UNIQUE INDEX [IX_Posting_DocumentId_VersionNo]
                ON [ss].[Posting] ([DocumentId], [VersionNo]);

            CREATE UNIQUE INDEX [IX_IdempotencyRequest_ActorUserId_Operation_RequestKey]
                ON [ss].[IdempotencyRequest] ([ActorUserId], [Operation], [RequestKey]);

            CREATE INDEX [IX_StockChange_WarehouseId]
                ON [ss].[StockChange] ([WarehouseId]);
            CREATE INDEX [IX_StockChange_DestinationWarehouseId]
                ON [ss].[StockChange] ([DestinationWarehouseId]);
            CREATE INDEX [IX_StockChangeLine_DestinationProductBatchId_ProductId]
                ON [ss].[StockChangeLine] ([DestinationProductBatchId], [ProductId]);

            ALTER TABLE [ss].[StockChange] WITH CHECK
                ADD CONSTRAINT [FK_StockChange_Warehouse_WarehouseId]
                FOREIGN KEY ([WarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);
            ALTER TABLE [ss].[StockChange] WITH CHECK
                ADD CONSTRAINT [FK_StockChange_Warehouse_DestinationWarehouseId]
                FOREIGN KEY ([DestinationWarehouseId]) REFERENCES [ss].[Warehouse] ([WarehouseId]);
            ALTER TABLE [ss].[StockChangeLine] WITH CHECK
                ADD CONSTRAINT [FK_StockChangeLine_ProductBatch_DestinationProductBatchId_ProductId]
                FOREIGN KEY ([DestinationProductBatchId], [ProductId])
                REFERENCES [ss].[ProductBatch] ([ProductBatchId], [ProductId]);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE [ss].[StockChangeLine]
                DROP CONSTRAINT [FK_StockChangeLine_ProductBatch_DestinationProductBatchId_ProductId];
            ALTER TABLE [ss].[StockChange]
                DROP CONSTRAINT [FK_StockChange_Warehouse_DestinationWarehouseId];
            ALTER TABLE [ss].[StockChange]
                DROP CONSTRAINT [FK_StockChange_Warehouse_WarehouseId];

            DROP INDEX [IX_StockChangeLine_DestinationProductBatchId_ProductId] ON [ss].[StockChangeLine];
            DROP INDEX [IX_StockChange_DestinationWarehouseId] ON [ss].[StockChange];
            DROP INDEX [IX_StockChange_WarehouseId] ON [ss].[StockChange];
            DROP INDEX [IX_IdempotencyRequest_ActorUserId_Operation_RequestKey] ON [ss].[IdempotencyRequest];
            DROP INDEX [IX_Posting_DocumentId_VersionNo] ON [ss].[Posting];

            ALTER TABLE [ss].[IdempotencyRequest]
                ALTER COLUMN [Operation] NVARCHAR(MAX) NOT NULL;
            ALTER TABLE [ss].[StockChangeLine] DROP COLUMN [DestinationProductBatchId];
            ALTER TABLE [ss].[StockChange] DROP COLUMN [DestinationWarehouseId], [WarehouseId];

            CREATE INDEX [IX_Posting_DocumentId_VersionNo]
                ON [ss].[Posting] ([DocumentId], [VersionNo]);
            """);
    }
}
