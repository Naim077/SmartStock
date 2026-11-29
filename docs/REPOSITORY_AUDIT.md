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

### 1. The current stock schema is single-location/global

- There is no `Warehouse` entity or `WarehouseId` field in the tracked source.
- `ProductStockBalance` uses `ProductId` as its primary key, so it can hold only one global balance row per product.
- `StockBalance` is keyed by `ProductBatchId` and `Bucket`, not by warehouse.
- Purchase orders, goods receipts, sales, stock-change lines, and stock movements do not identify a warehouse.

**Impact:** the current schema cannot safely represent independent stock by warehouse or restrict Storekeepers to assigned warehouses. This requires a coordinated domain-model, EF configuration, migration, query, and workflow change. It must not be simulated by adding a warehouse dropdown to the UI.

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

The tracked tree contains no test project and no `.github/workflows` pipeline. Core inventory invariants therefore need an automated test suite before release, especially duplicate-operation, transaction rollback, negative-stock, and concurrency cases.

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

## Role and workflow decisions

The public Register endpoint is now intended only for first-time Owner bootstrap. Once an Identity user exists, Register redirects to Login; subsequent users are created by the Owner through Users administration. Existing accounts created by earlier versions should be reviewed for valid roles before rollout.

The role matrix is documented in [AUTHORIZATION_MATRIX.md](AUTHORIZATION_MATRIX.md). Storekeeper access to purchases is intentionally not granted yet: the existing Purchase controller has no goods-receipt operation, so granting access would expose purchase-order creation rather than the intended receiving workflow.

## Verification status and limitations

- Repository tree, project files, EF context, key entities, controllers, views, and JavaScript were inspected through the repository connection.
- The branch changes were submitted through GitHub's file API.
- **No local `dotnet build` or automated test run is claimed.** The .NET CLI is not installed in this environment, and a local Git clone could not be completed because it could not resolve `github.com`; the application was not executed against SQL Server.
- The role changes are source-level changes and still need build, sign-in, role-matrix, and integration testing in a real checkout.

## Recommended implementation order

1. Add warehouse and user-to-warehouse assignment entities; extend stock/batch, purchase receipt, sale, movement, and adjustment records to carry warehouse identity. Add unique constraints and safe migrations.
2. Move business workflows into transaction-aware Facade/application services. Implement purchase approval and receipt, sale posting/stock deduction, adjustment approval/posting, returns, and transfer dispatch/receipt.
3. Replace browser-local demo data and local mutations with database-backed MVC view models and POST actions. Remove hardcoded demo KPI values from operational screens.
4. Add warehouse scoping and audit-event enforcement inside the server-side services, not only in views.
5. Implement actual forecasting/replenishment/recommendation services with data-quality gates and human approval.
6. Add unit, integration, authorization, idempotency, and concurrency tests plus CI build/test automation.

**Current assessment:** useful domain-model foundation and a targeted first security patch are in place on this branch, but the platform remains incomplete. Do not deploy or describe it as production-ready until the warehouse, posting, approval, and test gaps above are closed.
