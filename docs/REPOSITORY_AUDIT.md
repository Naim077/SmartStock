# SmartStock Repository Audit

**Audit date:** 2026-11-29  
**Repository:** https://github.com/Naim077/SmartStock  
**Baseline inspected:** `master` at `d39155f777acd572cd0c9ebb75f00e9bed05a032` (2026-11-27)  
**Working branch:** `codex/role-authorization-hardening`

## Executive assessment

SmartStock has a substantial domain-model and EF Core foundation, but the current repository is **not yet a complete or production-ready multi-warehouse inventory platform**. The UI contains an explicitly browser-local demo, several MVC workflows stop at draft creation, and the schema does not model warehouses. A production completion effort must treat the database and transaction workflows as the source of truth rather than simply finishing the demo screens.

## Existing architecture

The solution contains these projects:

- `AIMS.Entities` — EF entities and domain records.
- `AIMS.DataAccess` — `ApplicationDbContext`, repositories, interfaces, and migrations.
- `AIMS.Facade` — repository-facing facade interfaces and implementations.
- `AIMS.Framework` — shared framework project.
- `AIMS.Services` — separate ASP.NET Core service project.
- `AIMS.Web.Ui` — MVC controllers, Razor views, Identity setup, and static assets.

The web application targets .NET 10 and uses EF Core 10 with SQL Server and GUID-based ASP.NET Core Identity roles. The solution structure is worth preserving.

## Confirmed critical findings

### 1. The original stock schema was single-location/global; warehouse foundation is now on the feature branch

At the audited baseline:
- There was no `Warehouse` entity or `WarehouseId` field.
- `ProductStockBalance` used `ProductId` as its primary key, so it held only one global balance row per product.
- `StockBalance` was keyed by `ProductBatchId` and `Bucket`, not directly by warehouse.

The feature branch now adds:
- `Warehouse` and `WarehouseUserAssignment` entities.
- `ProductBatch.WarehouseId`, making the batch the physical-location anchor for bucket balances and stock movements that already refer to a batch.
- A composite `ProductStockBalance` key of `(WarehouseId, ProductId)`.
- `PurchaseOrder.WarehouseId` and `Sale.WarehouseId`.
- Warehouse foreign keys, indexes and an initial migration that backfills existing records into Main Warehouse.
- Owner-managed warehouse CRUD, user assignment forms, primary-warehouse selection, and warehouse filters/scoping in stock, purchase, sales and reports.

**Boundary:** goods-receipt, sale-posting, movement, returns and transfer posting workflows are not fully implemented in the baseline project. Their future posting logic must verify that every batch belongs to the document's WarehouseId and update the composite balance and batch/bucket stock consistently. The new data model alone does not complete those workflows.

### 2. The static UI is explicitly a browser-local demo

The checked-in JavaScript describes itself as a local preview/sample-data implementation and persists its state using browser `localStorage`. The administration script explicitly states its demo profile roles do not change server permissions and its records do not perform authentication or money movement. The shared layout also labels the workspace as a local demo.

**Impact:** visible demo records, KPI counters, notifications, profile labels, and local CRUD interactions must not be treated as database-backed business operations. These screens need to be connected to server-side view models and authorized application workflows before the UI can be presented as operational.

### 3. Several operational workflows are incomplete

- **Products:** `ProductController` currently exposes only Index and Create view actions; it has no persistent CRUD actions.
- **Purchases:** `PurchaseController` lists orders and creates draft purchase orders. It has no approval or goods-receipt action. The branch now wraps the multi-save draft-creation sequence in one database transaction to prevent a partial order if a save fails; the full receipt and approval workflows are still missing.
- **Sales:** `SalesController` creates, edits, and deletes draft sales. It does not provide the posting/fulfillment, stock deduction, cancellation, or return workflow described in the product requirements.
- **Stock adjustments:** `StockController` creates, edits, lists, and deletes draft adjustments. It does not provide the required approval/rejection and atomic inventory-posting workflow.
- **AI assistant:** `AiAssistantController` currently handles chat-history display/deletion only; its view is told that integration is not configured.
- **Services:** `AIMS.Services` currently contains a Weather Forecast sample endpoint, not the forecasting or inventory-assistant integration.

### 4. Authorization was too broad

At the baseline, the business controllers generally used only `[Authorize]`. That confirms authentication but does not distinguish Owner, Manager, Sales Staff, and Storekeeper. The Users page could therefore be reached by any authenticated user, including its role-assignment actions. `ProductController` had no authorization attribute, and MVC had no default fallback policy.

**Impact:** an ordinary authenticated account could reach administration and operational routes beyond its intended responsibilities.

### 5. No automated test project or CI workflow was found

The tracked tree had no test project or CI workflow. The feature branch now adds a .NET 10 GitHub Actions build workflow; there is still no automated test project. Core inventory invariants need unit/integration/authorization tests before release, especially duplicate-operation, transaction rollback, negative-stock, warehouse isolation and concurrency cases.

## Changes made on this branch

### Authorization hardening

- Public self-registration is limited to the initial Owner bootstrap. The user-existence check and Identity/profile/Owner-role creation run in a serializable database transaction; subsequent employee accounts must be created by the Owner through user administration. User administration also prevents deactivating or demoting the last active Owner.
- Added an MVC fallback authorization policy. New endpoints now require authentication unless explicitly marked `[AllowAnonymous]`.
- Applied role restrictions to dashboard, customer, supplier, purchase, sales, stock, reports, settings, audit-log, user-administration, AI-assistant, and smart-reorder controllers.
- Restricted product catalogue access to the four operational roles and its Create screen to Owner/Manager.
- Marked the public Home and Account endpoints explicitly anonymous so login, public home, and exception handling remain reachable.
- Added the missing `Account/AccessDenied` action and view configured by the Identity cookie.

### Server-side sales pricing

- Sale creation and draft editing now refresh each selected product's selling price from the database.
- Sale totals, line gross/net values, and persisted `SaleLine.UnitPrice` are derived from the database product price rather than the posted browser value.
- Line discounts are validated against the server-side selling price.

### Multi-warehouse foundation

- Added `Warehouse` and `WarehouseUserAssignment` entities, warehouse/user foreign keys, primary assignment uniqueness, and repository/facade registrations.
- Changed product aggregate stock balances to `(WarehouseId, ProductId)`; repository/facade methods now use both key values.
- Assigned batches, purchase orders and sales to a warehouse; the physical warehouse for existing batch/bucket stock remains derived from ProductBatch.
- Added `20261129201500_AddWarehouseSupport`: creates Main Warehouse (ID 1), backfills existing batch/balance/purchase/sale rows into it, changes the aggregate balance primary key, and assigns existing user profiles to Main Warehouse.
- Added owner-managed warehouse administration, warehouse assignment controls in user administration, primary warehouse defaults, and warehouse-scoped stock/purchase/sales/report queries.
- Added warehouse scope checks to sale and adjustment edit/delete routes and prevented a single adjustment document from mixing batches across warehouses.
- Added `docs/MULTI_WAREHOUSE.md` and a .NET 10 build workflow.



## Role and workflow decisions

The public Register endpoint is now intended only for first-time Owner bootstrap. Once an Identity user exists, Register redirects to Login; subsequent users are created by the Owner through Users administration. Existing accounts created by earlier versions should be reviewed for valid roles before rollout.

The role matrix is documented in [AUTHORIZATION_MATRIX.md](AUTHORIZATION_MATRIX.md). Storekeeper access to purchases is intentionally not granted yet: the existing Purchase controller has no goods-receipt operation, so granting access would expose purchase-order creation rather than the intended receiving workflow.

## Verification status and limitations

- Repository tree, project files, EF context, key entities, controllers, views, and JavaScript were inspected through the repository connection.
- The branch changes were submitted through GitHub's file API.
- A GitHub Actions .NET 10 Release build completed successfully for PR head `d8e00b92cebed35d15a7d12f872d80495381d386` (workflow run [#27](https://github.com/Naim077/SmartStock/actions/runs/46274564241)).
- No automated test project exists yet; no unit, integration, authorization or concurrency tests were executed.
- The migration has not been applied to a SQL Server database in this session. Backfill results, SQL execution and live role/warehouse isolation still require a non-production database verification.
- The local .NET CLI is unavailable in this environment; the successful build was performed by GitHub Actions, not on the local runtime.

## Recommended implementation order

1. Complete the posting services so goods receipts, sales, returns, stock adjustments and stock transfers enforce document/batch warehouse consistency and update the composite aggregate balance.
2. Replace browser-local demo data and local mutations with database-backed MVC view models and POST actions. Remove hardcoded demo KPI values from operational screens.
3. Add server-side warehouse scoping inside every future Facade/application service and audit sensitive cross-warehouse operations.
4. Implement actual forecasting/replenishment/recommendation services with warehouse-scoped data, data-quality gates and human approval.
5. Add integration tests for migration backfill, multiple warehouses, warehouse assignment enforcement, inventory isolation, idempotency and concurrency.
6. Apply the migration to a non-production SQL Server database, run the .NET 10 CI build, then verify Owner/Manager/Sales Staff/Storekeeper workflows before production rollout.

**Current assessment:** useful domain-model foundation, a multi-warehouse schema/assignment foundation, and a targeted security patch are in place on this branch. The branch is not yet production-ready: migration application/build verification, automated tests, stock posting, receiving, transfer and approval workflows remain outstanding.
