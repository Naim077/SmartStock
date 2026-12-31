/*
    SmartStock - Pickup fulfilment schema deployment
    Migration: 20261231180000_AddPickupFulfilmentWorkflow
    EF Core: 10.0.16

    Run this script against the SAME SQL Server database used by the deployed
    AIMS.Web.Ui application. It is safe to run more than once.

    This script creates only the PickupFulfilment table and its two indexes.
    It does not modify sales, stock, payments, or other business records.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    IF SCHEMA_ID(N'ss') IS NULL
        THROW 51000, 'Required schema [ss] does not exist. Check that this is the SmartStock database.', 1;

    IF OBJECT_ID(N'[ss].[PickupFulfilment]', N'U') IS NULL
    BEGIN
        CREATE TABLE [ss].[PickupFulfilment]
        (
            [PickupFulfilmentId] BIGINT IDENTITY(1,1) NOT NULL,
            [SaleId] BIGINT NOT NULL,
            [WarehouseId] BIGINT NOT NULL,
            [PickupLocationNameSnapshot] NVARCHAR(200) NOT NULL,
            [PickupLocationAddressSnapshot] NVARCHAR(500) NOT NULL,
            [Status] NVARCHAR(40) NOT NULL,
            [CreatedUtc] DATETIME2 NOT NULL,
            [ReadyUtc] DATETIME2 NULL,
            [ReadyByUserId] UNIQUEIDENTIFIER NULL,
            [CollectedUtc] DATETIME2 NULL,
            [CollectedByUserId] UNIQUEIDENTIFIER NULL,
            [CollectionNote] NVARCHAR(500) NULL,
            [RowVersion] ROWVERSION NOT NULL,
            CONSTRAINT [PK_PickupFulfilment]
                PRIMARY KEY ([PickupFulfilmentId])
        );
    END;

    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.indexes
        WHERE [object_id] = OBJECT_ID(N'[ss].[PickupFulfilment]')
          AND [name] = N'IX_PickupFulfilment_SaleId'
    )
    BEGIN
        CREATE UNIQUE INDEX [IX_PickupFulfilment_SaleId]
            ON [ss].[PickupFulfilment] ([SaleId]);
    END;

    IF NOT EXISTS
    (
        SELECT 1
        FROM sys.indexes
        WHERE [object_id] = OBJECT_ID(N'[ss].[PickupFulfilment]')
          AND [name] = N'IX_PickupFulfilment_WarehouseId_Status'
    )
    BEGIN
        CREATE INDEX [IX_PickupFulfilment_WarehouseId_Status]
            ON [ss].[PickupFulfilment] ([WarehouseId], [Status]);
    END;

    IF OBJECT_ID(N'[dbo].[__EFMigrationsHistory]', N'U') IS NULL
        THROW 51001, 'EF Core migration history table [dbo].[__EFMigrationsHistory] was not found. Do not mark this migration manually; check the database connection and migration setup.', 1;

    IF NOT EXISTS
    (
        SELECT 1
        FROM [dbo].[__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261231180000_AddPickupFulfilmentWorkflow'
    )
    BEGIN
        INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261231180000_AddPickupFulfilmentWorkflow', N'10.0.16');
    END;

    COMMIT TRANSACTION;

    PRINT 'Pickup fulfilment schema is ready. Refresh /PickupOrders.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
