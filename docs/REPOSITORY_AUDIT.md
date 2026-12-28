# SmartStock Repository Audit

**Audit date:** 2026-12-29 (follow-up review of `feature/database-backed-notifications`)  
**Repository:** https://github.com/Naim077/SmartStock  
**Baseline inspected:** `master` at `d39155f777acd572cd0c9ebb75f00e9bed05a032` (2026-11-27)  
**Historical working branch:** `codex/role-authorization-hardening`  
**Current follow-up branch:** `feature/database-backed-notifications`

## Executive assessment

SmartStock has a substantial domain-model and EF Core foundation, role-aware MVC workflows, multi-warehouse data structures, and a growing automated test suite. It is **not yet production-ready**: several inventory and finance workflows remain incomplete or require live SQL Server acceptance testing. This document began as a historical audit of an earlier baseline; the follow-up notes below supersede stale statements where the implementation has since changed.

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

### 2. A legacy browser-local preview asset remains in the repository

`AIMS.Web.Ui/wwwroot/js/app.js` still contains seeded sample data and persists preview state with `localStorage`. The current shared MVC layouts load `site.js`, not `app.js`; the preview asset is therefore legacy code and must not be included in operational views. The active workspace layout identifies itself as database-backed.

**Impact:** do not wire `app.js` into authenticated business pages or treat its sample records as persisted inventory. Remove the unused preview asset when its design/demo purpose is no longer needed.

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

### 5. Automated tests and CI now exist, but coverage is incomplete

The current branch contains `AIMS.Tests` with xUnit tests for report exports, SMTP fallback, selected role-boundary metadata, stock-count calculations, valuation, batch allocation, sale-pricing approval, and customer credit-limit rules. GitHub Actions runs .NET 10 restore, build, and tests. The latest checked run (`52372934594`, commit `542cedbc`) passed all three steps before the follow-up warehouse-scope fix.

**Remaining gap:** notification authorization/read-state, migration execution, real SQL Server transactions, payment callback idempotency, customer ownership and complete warehouse isolation still need dedicated integration/acceptance tests.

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
- An xUnit test project exists and is executed by CI. The current suite is useful but does not yet cover all high-risk authorization, migration, transaction and concurrency paths.
- GitHub Actions run `52372934594` passed restore, build and tests at commit `542cedbc`; the subsequent warehouse-scope correction requires a fresh CI run.
- The notification migration has not been applied to a SQL Server database in this session. Migration execution, read-receipt persistence and live role/warehouse isolation still require non-production database verification.
- The local .NET CLI is unavailable in this environment; the successful build was performed by GitHub Actions, not on the local runtime.

## Recommended implementation order

1. Complete the posting services so goods receipts, sales, returns, stock adjustments and stock transfers enforce document/batch warehouse consistency and update the composite aggregate balance.
2. Keep the legacy `app.js` preview isolated from operational views; remove it when no longer needed. Continue verifying that operational pages use database-backed view models and authorized POST actions rather than browser-local mutations.
3. Add server-side warehouse scoping inside every future Facade/application service and audit sensitive cross-warehouse operations.
4. Implement actual forecasting/replenishment/recommendation services with warehouse-scoped data, data-quality gates and human approval.
5. Add integration tests for migration backfill, multiple warehouses, warehouse assignment enforcement, inventory isolation, idempotency and concurrency.
6. Apply the migration to a non-production SQL Server database, run the .NET 10 CI build, then verify Owner/Manager/Sales Staff/Storekeeper workflows before production rollout.

**Current assessment:** useful domain-model foundation, a multi-warehouse schema/assignment foundation, and a targeted security patch are in place on this branch. The branch is not yet production-ready: migration application/build verification, automated tests, stock posting, receiving, transfer and approval workflows remain outstanding.

## Follow-up review: notification centre and live unread badge (2026-12-29)

- Added per-user read receipts in `ss.NotificationRead`, with a composite (`AlertId`, `UserId`) key and UTC read timestamp.
- Added authenticated Owner/Manager/Storekeeper notification routes, antiforgery-protected read actions, and a no-store unread-count endpoint.
- The top-navigation badge refreshes on load, every 30 seconds, and when the tab becomes visible.
- Follow-up code review found and corrected a warehouse-scope parsing defect for product-level stock-reconciliation alerts: their key is `StockReconciliation:Product:{warehouseId}:{productId}`, so the warehouse ID is the third segment, unlike low-stock keys.
- CI passing before this correction does not validate the corrected commit; wait for its new workflow run.
- Remaining verification: apply the migration to a non-production SQL Server database and test Owner, Manager, and Storekeeper accounts with different warehouse assignments.