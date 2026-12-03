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

Migration: `20261129143000_AddWarehouseSupport`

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

## Inventory posting workflows

The Inventory Workflows module provides the posting lifecycle for the five warehouse stock operations:

- **Purchase approval and goods receipt:** GRNs can be created only against Approved or PartiallyReceived purchase orders. Every new ProductBatch is assigned the purchase order's WarehouseId. Posting increases the Available bucket and the (WarehouseId, ProductId) aggregate, updates the PO line received quantities, and advances the PO status.
- **Sales fulfillment:** fulfillment consumes Available stock only from the warehouse selected on the sale. Stock is allocated from batches in FEFO order (earliest expiry, then first received), sale-batch allocations and negative stock movements are recorded, and the warehouse quantity and inventory value are reduced.
- **Sales returns:** each return line references an allocation from the original sale. Posting restores the quantity to the exact original ProductBatch and warehouse, using Available for Restock or Damaged for quarantined goods. Cumulative posted returns cannot exceed the original batch allocation.
- **Warehouse transfers:** transfer documents identify source and destination warehouses. Posting creates or reuses the matching destination lot, records equal and opposite transfer movements, and updates both warehouse aggregate balances and batch buckets in one transaction.
- **Stock adjustment approvals:** Owner/Manager approval posts all adjustment lines as one unit. The service checks bucket and warehouse quantities/value for negative results, updates movement versions, records the approval, and commits all lines together.

All five posting operations share a serializable SQL Server transaction, document/balance update locks, a unique (DocumentId, VersionNo) posting constraint, and a unique idempotency request key. A failed operation rolls back all posting, ledger and balance writes. Repeated submissions return the existing posting rather than creating duplicate stock movements. The service creates a DocumentVersion snapshot when the document has not already been versioned.

## Operational verification still required

The .NET 10 Release build passes in GitHub Actions. The database migrations have not been applied to a SQL Server instance in this session, and no SQL Server integration/concurrency test environment was available. Before production, back up the database, apply migrations on a non-production copy, and test partial receipts, over-receipts, insufficient-stock sales, duplicate submits, over-returns, transfers to existing/new destination lots, and full rollback when a later adjustment line fails. The existing purchase, sales and stock draft screens remain responsible for creating their original document drafts; the Inventory Workflows module handles approval/posting lifecycle.
