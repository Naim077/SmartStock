# Multi-Warehouse Data Model and Rollout

## What is now modeled

### Warehouse

`ss.Warehouse` represents a physical stock location. It has a unique code, display name, address, active state, creation timestamp, and SQL Server row-version token.

Warehouses are deactivated rather than deleted. A location cannot be deactivated while users remain assigned to it, and at least one active warehouse must remain.

### User-to-warehouse assignment

`ss.WarehouseUserAssignment` links a `UserProfile` to a `Warehouse`. Its composite key is `(WarehouseId, UserId)`.

- A user may be assigned to multiple active warehouses.
- Each user may have at most one primary warehouse (filtered unique index on `UserId` where `IsPrimary = 1`).
- Assignment replacement is done in a database transaction.
- Existing profiles are assigned to Main Warehouse as their initial primary warehouse by the migration.
- The Owner role has business-wide access to all active warehouses. Other operational roles use their explicit assignments.

### Warehouse-scoped stock

- `ProductBatch.WarehouseId` identifies the warehouse physically holding that batch.
- `StockBalance` remains keyed by `(ProductBatchId, Bucket)`. Its warehouse is derived through the ProductBatch relationship, so a batch and its bucket balances cannot be moved to another warehouse by changing a balance row.
- `ProductStockBalance` is now keyed by `(WarehouseId, ProductId)`, so one product may have a separate aggregate quantity and inventory value at each warehouse.
- ProductStockBalance repository/facade lookups and deletes now require both warehouse and product IDs.

### Business documents

- `PurchaseOrder.WarehouseId` identifies the intended receiving warehouse.
- `Sale.WarehouseId` identifies the warehouse selected for the sale.
- Existing purchase and sales drafts are backfilled to Main Warehouse.
- New purchase and sales drafts require a warehouse the signed-in user is assigned to (Owner can choose any active warehouse).
- The SQL defaults used to backfill existing rows are dropped before the migration completes. New batches, balances, purchase orders and sales must explicitly provide WarehouseId; the database does not silently send new records to Main Warehouse.

Goods receipt lines, sale batch allocations, stock movements and stock adjustment lines already reference ProductBatch; because ProductBatch now owns WarehouseId, the physical warehouse for those rows is determined by the batch. The application must continue to validate that a receipt, sale or adjustment uses batches from its document's warehouse when posting workflows are completed.

## Authorization and UI behavior

- Owner manages warehouses and user assignments.
- Owner can view all active warehouse stock.
- Manager and Storekeeper can view stock only in warehouses assigned to their profile.
- Manager can create purchases only for assigned warehouses.
- Sales Staff can create sales only for assigned warehouses.
- The user's primary assignment is selected by default in stock, purchase and sale forms.
- Stock adjustments are restricted to accessible batches and one warehouse per adjustment document.
- Draft sale and adjustment edit/delete actions re-check warehouse ownership on the server; a user cannot rely on filtered lists or hidden buttons.

## Migration

Migration: `20261129201500_AddWarehouseSupport`

The migration:
1. Creates the `ss.Warehouse` table and the unique warehouse-code index.
2. Inserts the `MAIN` / `Main Warehouse` record with `WarehouseId = 1`.
3. Adds `WarehouseId = 1` to all existing ProductBatch, ProductStockBalance, PurchaseOrder and Sale rows.
4. Changes ProductStockBalance's primary key from `ProductId` to `(WarehouseId, ProductId)`.
5. Adds warehouse foreign keys and lookup indexes.
6. Creates the assignment table and its user/warehouse foreign keys and indexes.
7. Assigns every existing UserProfile to Main Warehouse as its primary location.

The downgrade consolidates `ProductStockBalance` quantities and inventory values back to one row per ProductId before restoring the old primary key. This is necessarily lossy for warehouse-level attribution: warehouse assignments and warehouse identities are removed, and the aggregate balance loses its per-location split. Do not downgrade after operating multiple warehouses unless that loss has been explicitly accepted and the database is backed up.

No historical stock or document rows are deleted or split. Existing quantities and documents therefore remain in Main Warehouse until an Owner creates other warehouses and physically reallocates stock through an authorized stock-transfer workflow.

## Applying the migration safely

1. Back up the target database.
2. Apply the migration against a non-production copy first.
3. Review the row counts and verify every existing ProductBatch, ProductStockBalance, PurchaseOrder, Sale and UserProfile has the expected Main Warehouse relationship.
4. Build the complete solution and test user assignments plus Owner/Manager/Storekeeper/Sales Staff access before deploying.

From the solution directory, use:

```powershell
dotnet ef database update --project AIMS.DataAccess --startup-project AIMS.Web.Ui
```

The application does not automatically run migrations at startup. Do not run this migration against production until the generated SQL and the backfilled records have been reviewed.

## Important remaining boundary

This change supplies the warehouse data model, assignment workflow, location selection and query scoping. It does not create missing purchase receiving, sales posting, stock transfer dispatch/receipt or adjustment approval/posting workflows. When those workflows are implemented, they must:
- use ProductBatch.WarehouseId as the physical stock location;
- reject cross-warehouse line/batch mismatches;
- update ProductStockBalance by the composite (WarehouseId, ProductId) key;
- update StockBalance by the existing batch/bucket key;
- execute stock ledger and balance updates in one database transaction with concurrency and idempotency protection.
