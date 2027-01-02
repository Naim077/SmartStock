# SmartStock Validation Report (Phase 1: Audit)

**Date:** 2027-01-02 (Asia/Dhaka, UTC+06:00)  
**Solution:** `AIMS.slnx` (.NET 10, ASP.NET Core MVC, EF Core 10, SQL Server, ASP.NET Core Identity, `AIMS.ML` FastAPI/XGBoost)  
**Baseline commit:** `d6b9b60` (`master`)  
**Scope:** Phase 1 audit only — **no application code was modified**.  
**Docs reviewed:** `docs/RELEASE_VERIFICATION.md`, `docs/AUTHORIZATION_MATRIX.md`

---

## 1. Executive Summary & Test Execution Evidence

| Check | Command | Result | Notes |
|---|---|---|---|
| **Build + .NET Unit Tests** | `dotnet test AIMS.Tests\AIMS.Tests.csproj --no-restore -p:UseSharedCompilation=false -m:1` | **PASS** (117/117 passed, 0 failed, 0 skipped, 395 ms) | 1 compiler warning: `PaymentController.cs:777` `CS8602` possible null dereference. |
| **Solution Build** | `dotnet build AIMS.slnx --no-restore` | **NOT RUN cleanly in parallel** | Locked `AIMS.Services.dll` / `AIMS.Web.Ui.dll` when run concurrently with `dotnet test`. Sequential `dotnet test` built all 6 projects (`AIMS.Framework`, `AIMS.Entities`, `AIMS.DataAccess`, `AIMS.Facade`, `AIMS.Web.Ui`, `AIMS.Services`, `AIMS.Tests`). |
| **Python ML Tests** | `pytest -v` in `AIMS.ML` (via existing `.venv`) | **PASS** (3/3 passed, 21 warnings) | Warnings: `Pandas4Warning` on `Timestamp.dayofweek` / `Timestamp.dayofyear` in `AIMS.ML/app/predictor.py:118-121`. |
| **Live SQL Server E2E / Concurrency** | — | **NOT RUN** | No live test SQL Server instance or seeded 5-role test accounts were executed in this audit session. |
| **SSLCommerz Sandbox Callbacks** | — | **NOT RUN** | No sandbox credentials/tunnel provided in this session. |
| **SMTP Delivery** | — | **NOT RUN** | No test SMTP server configured in this session. |

### Top Findings Summary
- **Critical (1):** ASP.NET Core Data Protection master key file `private/keys/key-811ff380-850d-482b-b1e0-e6ce7f025341.xml` is **committed to git**.
- **High (4):**
  1. `DiscountApprovalPercent` is persisted and validated (0–100) in `SettingsController` but **never enforced** anywhere in sales pricing approval (`SalePricingApprovalRules` requires approval for *any* discount > 0).
  2. **Zero SQL Server `CHECK` constraints** (`HasCheckConstraint`) exist in `AIMS.DataAccess` migrations/model — integrity relies solely on C# code.
  3. **AI Assistant cross-warehouse / data-scope gap**: `get_suppliers`, `get_customers`, `get_payments_summary`, and `get_categories` in `AiInventoryDataToolService.cs` do **not** filter by `accessibleWarehouseIds` (so a partial-warehouse Manager can query business-wide payment totals/counts and customer records).
  4. **AI Assistant ML/forecast validation gap**: `DemandForecastService` records baseline `MA` metrics instead of benchmarking `XGBoost_FastAPI` vs a naive/MA baseline on the same validation window; `CategoryFamilyMap` defaults to `{}` so every SKU silently falls back to `DefaultFamilyCode = 12` (`GROCERY I`).
- **Medium (5):**
  1. `PaymentController.cs:777` `CS8602` warning (`payment?.AppliedToSaleId` after null guard).
  2. Missing field-level `asp-validation-for` / top summary / autofocus across several workflow forms (notably `CreateTransfer.cshtml`, `Receive.cshtml`, `Return.cshtml`, `Purchase/Create.cshtml`, `CustomerOrderRequests/Convert.cshtml`).
  3. `CustomerController` / `SupplierController` do not check duplicate email/phone across active records (`SupplierController` validates format only; `CustomerController` checks Identity link collisions only).
  4. `InventoryWorkflowController.CreateReceipt` validates `ExpiryDate < BangladeshTime.Today`, leaving `today`, far-future sanity limits, and non-expiry-tracked products unchecked.
  5. `AIMS.ML/app/predictor.py:118-121` emits 21 Pandas 4 deprecation warnings (`dayofweek`/`dayofyear`).

---

## 2. Requirements Matrix (SRS v1.5 → Code → Test → Status)

| SRS Area / ID | Implementation | Automated Test | Status |
|---|---|---|---|
| **Role Authorization / RBAC** | `AccountController`, `UsersController`, `[Authorize(Roles=...)]` on all controllers, `FallbackPolicy` in `Program.cs` | `RoleWorkflowAuthorizationTests` (PASS) | **PASS (static/unit)**; live HTTP matrix **NOT RUN** |
| **FR-PORT-01..07 (Customer Portal)** | `CustomerPortalController`, `CustomerOrderRequestsController`, `CustomerReturnRequestsController` | `RoleWorkflowAuthorizationTests`, `CustomerDirectoryRulesTests` | **PARTIAL** (SMTP/recovery code & live E2E **NOT RUN**) |
| **FR-SAL-01..09 (Sales & Pricing)** | `SalesController`, `SalePricingApprovalRules`, `InventoryPostingService` | `WalkInCustomerProvisioningTests`, `CheckoutReservationSnapshotTests` | **FAIL** (`DiscountApprovalPercent` unused) |
| **FR-PAY-01..08 (SSLCommerz / Payments)** | `PaymentController`, `CustomerPaymentPostingService`, `SslCommerzReconciliationService` | None for replay/forgery/amount mismatch | **NOT RUN** (sandbox) / **WARN** (`CS8602` at `PaymentController.cs:777`) |
| **FR-PUR-01..06 / GRN Receiving** | `PurchaseController`, `InventoryWorkflowController.CreateReceipt/PostReceipt` | None for expiry/over-receipt DB tests | **PARTIAL** (code checked; live DB **NOT RUN**) |
| **FR-STK-02 / 04 / 07 (Stock Counts & Integrity)** | `StockCountsController`, `StockReconciliationService`, `InventoryPostingService` | `PhysicalStockCountRulesTests`, `ReportAndStockCountTests` | **PARTIAL** (no SQL `CHECK` constraints; concurrency **NOT RUN**) |
| **FR-RPT-01..03 (Reports & Exports)** | `ReportsController`, `ReportFileExporter` | `ReportAndStockCountTests`, `BangladeshTimeTests` | **PASS (unit)**; live XLSX/PDF inspection **NOT RUN** |
| **FR-AUD-01..03 (Audit Logging)** | `AuditTrailWriter`, `AuditLogController`, `ApplicationDbContext.SaveChanges` | `AuditLogDisplayFormatterTests` | **PARTIAL** (raw SQL paths & live DB **NOT RUN**) |
| **FR-AI2 / Forecasting & Assistant** | `AIMS.ML`, `DemandForecastService`, `AiAssistantService`, `AiInventoryDataToolService` | `AiWarehouseScopePolicyTests`, `AIMS.ML/tests/test_predictor.py` (3/3 PASS) | **FAIL** (cross-warehouse scoping in `get_payments_summary`; no XGB vs naive benchmark; `CategoryFamilyMap` empty) |

---

## 3. Detailed Validation Audit Table

| Area | Field / Action | Input | Expected | Actual | Result | Severity | File:Line | Recommended Error Message |
|---|---|---|---|---|---|---|---|---|
| **Build & Tests** | `dotnet test AIMS.Tests` | Current `master` | All tests pass | 117 passed, 0 failed, 0 skipped (395 ms) | **PASS** | Info | `AIMS.Tests/AIMS.Tests.csproj` | — |
| **Build & Tests** | `dotnet test` compiler warning | `PaymentController.Success` | 0 warnings | `CS8602: Dereference of a possibly null reference` | **FAIL** | Low | `AIMS.Web.Ui/Controllers/PaymentController.cs:777` | Remove redundant null-conditional on non-null `payment.AppliedToSaleId`. |
| **Build & Tests** | `AIMS.ML` `pytest -v` | 3 unit tests | Pass without deprecation warnings | 3 passed, 21 `Pandas4Warning` (`dayofweek`/`dayofyear`) | **PASS** (with warnings) | Low | `AIMS.ML/app/predictor.py:118-121` | Replace `dt.dayofweek` → `dt.day_of_week`, `dt.dayofyear` → `dt.day_of_year`. |
| **Security** | Committed secrets | `git ls-files` | No Data Protection private keys in repo | `private/keys/key-811ff380-850d-482b-b1e0-e6ce7f025341.xml` is tracked in git | **FAIL** | **Critical** | `private/keys/key-811ff380-850d-482b-b1e0-e6ce7f025341.xml` | Remove from git history, add `private/` to `.gitignore`, rotate key ring and re-encrypt saved AI API keys. |
| **Security** | CSRF protection | All `[HttpPost]` actions | `[ValidateAntiForgeryToken]` on all browser POSTs | Only `PaymentController.Success/Fail/Cancel/Ipn` use `[IgnoreAntiforgeryToken]` (external gateway callbacks). All workflow POSTs enforce antiforgery. | **PASS** | Info | `AIMS.Tests/RoleWorkflowAuthorizationTests.cs:96` | — |
| **Security** | SSLCommerz replay / forgery | Forged/replayed `POST /Payment/Success` or `/Ipn` | Server validates `val_id`, amount, currency (`BDT`), `tran_id`; idempotent posting | Code validates `amountMatches`, `tranMatches`, `currencyMatches` via `_sslCommerz.ValidatePaymentAsync(valId)`; live sandbox replay not executed. | **NOT RUN** | High | `AIMS.Web.Ui/Controllers/PaymentController.cs:779-793` | "Payment verification failed: transaction details do not match this order. No funds were applied." |
| **Security** | IDOR / Role substitution | Substituted IDs across Owner, Manager, Sales Staff, Storekeeper, Customer | Denied with 403 / 404 | Attribute-level authorization verified by `RoleWorkflowAuthorizationTests`; live HTTP multi-user tests not run. | **NOT RUN** | High | `AIMS.Web.Ui/Controllers/` | "You do not have permission to access this record." |
| **Validation** | `DiscountApprovalPercent` | Configured e.g. `10%` in Settings; sale has `5%` discount | Discount ≤ 10% skips approval; > 10% requires approval | Setting is saved/validated (0–100) in `SettingsController` but **never read** in `SalePricingApprovalRules` (`HasDiscount = snapshots.Any(line => line.DiscountAmount > 0m)`). | **FAIL** | **High** | `AIMS.Web.Ui/Controllers/SettingsController.cs:137,212` & `AIMS.DataAccess/Implementation/SalePricingApprovalRules.cs:58` | Enforce configured `DiscountApprovalPercent` or clarify in UI that *any* discount requires approval. |
| **Validation** | Sales duplicate product line | Same `ProductId` submitted twice in one sale | Rejected with actionable message | Rejected: `"Each product can only appear once in a sale. Combine quantities on one line."` | **PASS** (code) | Info | `AIMS.Web.Ui/Controllers/SalesController.cs:1000-1001` | Specify the duplicated product name in the error message. |
| **Validation** | Sales quantity scale & step | Too many decimals / wrong `QuantityIncrement` / `<= 0` / huge | Rejected server-side | Enforced via `ValidationRules.HasValidScale`, `HasValidIncrement`, `MaxDecimalValue` | **PASS** (code) | Info | `AIMS.Web.Ui/Controllers/SalesController.cs:298-317` | Include product name, limit, and example step (e.g. "Milk 1L: enter a whole number between 1 and 5."). |
| **Validation** | Goods Receipt quantity | `Quantity > remaining` | Rejected with remaining limit | Rejected with line product name, entered qty, and remaining qty (`Receipt quantity for {name} ({qty}) exceeds remaining PO quantity ({remaining}).`). | **PASS** (code) | Info | `AIMS.Web.Ui/Controllers/InventoryWorkflowController.cs:451-456` | Bind error key to `Lines[i].Quantity` so it displays under the specific input row. |
| **Validation** | Goods Receipt expiry date | Yesterday / missing / today / far future | Yesterday & missing rejected; clarify today & far future | Missing & `< BangladeshTime.Today` rejected; `today` and extreme far-future (e.g. year 2999) are accepted without warning/limit. | **PASS (partial)** | Medium | `AIMS.Web.Ui/Controllers/InventoryWorkflowController.cs:460-472` | "Expiry date for {product} cannot be before today ({today}). Enter today's date or a later valid date." |
| **Validation** | Duplicate SKU / Barcode | Existing SKU or barcode on Product create/edit | Rejected | Checked against `NormalizedSku` and `NormalizedBarcode` | **PASS** (code) | Info | `AIMS.Web.Ui/Controllers/ProductController.cs:370-374` | "SKU '{sku}' is already used by another product. Enter a unique SKU." |
| **Validation** | Duplicate Customer / Supplier email or phone | Same email/phone entered twice | Rejected or warned | Format validated via `ValidationRules`, but no uniqueness check on Customer/Supplier phone or email (only Identity link collision check on Customer invite). | **FAIL** | Medium | `AIMS.Web.Ui/Controllers/SupplierController.cs:386-397` & `CustomerController.cs:167-188` | "Phone number/email is already registered to {existingName}. Use a different value or edit that record." |
| **Validation** | Reports date range (`fromDate > toDate`) | Direct URL with `fromDate > toDate` (including CSV/XLSX/PDF exports) | HTTP 400 with clear message | `BuildOperationalReportAsync` and `StockLedger` reject `fromDate > toDate` (`return BadRequest(...)`). Exports reuse those builders and propagate `BadRequest`. | **PASS** (code) | Info | `AIMS.Web.Ui/Controllers/ReportsController.cs:180-181,237-238,442-461` | "From date ({from}) must be on or before To date ({to}). Adjust the date range and try again." |
| **Validation** | Direct POST bypassing browser checks | Negative/text/huge/blank via `curl` or test client | Server rejects with 400/ModelState error | Not executed against a live server in this session. | **NOT RUN** | High | All MVC controllers | Ensure every POST returns structured ModelState errors with no stack trace. |
| **Data Integrity** | Database `CHECK` constraints | Direct SQL negative stock / negative price / negative amount | Blocked by SQL Server `CHECK` constraint | **0 `HasCheckConstraint` / `CHECK (` constraints** found in `AIMS.DataAccess`. | **FAIL** | **High** | `AIMS.DataAccess/Migrations/` | Add SQL `CHECK` constraints on stock balance quantities (`>= 0`), prices/costs (`>= 0`), sale/PO line quantities (`> 0`). |
| **Data Integrity** | Concurrent sales of one batch | Two simultaneous sales depleting same batch | Only one succeeds; no negative stock | `InventoryPostingService` uses `IsolationLevel.Serializable` + `UPDLOCK, ROWLOCK`; live concurrency test not executed. | **NOT RUN** | High | `AIMS.DataAccess/Implementation/InventoryPostingService.cs:41-46` | "Insufficient stock for {product}: another sale reserved the remaining units." |
| **ML & AI** | Cross-warehouse leakage in AI tools | Partial-warehouse Manager calls `get_payments_summary` or `get_customers` | Scoped strictly to accessible warehouses | `get_payments_summary` (`:888`), `get_customers` (`:761`), `get_suppliers` (`:707`), and `get_categories` (`:808`) do **not** accept `accessibleWarehouseIds`. | **FAIL** | **High** | `AIMS.Services/Services/AiInventoryDataToolService.cs:707,761,808,888` | Pass `accessibleWarehouseIds` and scope `get_payments_summary` by sale/PO warehouse (or restrict to Owner). |
| **ML & AI** | Forecast vs naive baseline | `DemandForecastService.ComputeBaselineMetric` | Compare `XGBoost_FastAPI` predictions vs Naive/MA baseline on same validation window | Currently computes **MA7/14** metric and labels it with `Method = "XGBoost_FastAPI"`, so it does **not** actually measure XGBoost's validation error! | **FAIL** | **High** | `AIMS.Web.Ui/Services/DemandForecastService.cs:264-266,447-485` | Run XGBoost and Naive/MA on the same holdout window and record separate `ForecastMetric` rows per method. |
| **ML & AI** | Category mapping fallback | Unmapped category name | Warn or map accurately | `DemandForecast:CategoryFamilyMap` is `{}` in `appsettings.json`, so **100% of products** silently fall back to `DefaultFamilyCode = 12` (`GROCERY I`). | **FAIL** | Medium | `AIMS.Web.Ui/appsettings.json` & `DemandForecastService.cs:417-422` | Show a warning on Smart Reorder when a product uses the default Kaggle family code fallback. |
| **ML & AI** | Prompt injection / write guardrails | Non-Owner asks AI to add product / approve reorder | Denied server-side | `AiInventoryDataToolService` enforces `if (!isOwner) return ForbiddenWrite(...)` in all 5 write tools. Tool calls logged in `AiToolCallLog`. | **PASS** (code); live red-team **NOT RUN** | Medium | `AIMS.Services/Services/AiInventoryDataToolService.cs` | "Only an Owner can perform write operations via the AI Assistant." |

---

## 4. Error Display Standards Audit

Checked all `<form method="post">` views in `AIMS.Web.Ui/Views` for `asp-validation-summary` and `asp-validation-for`:

| View | Summary (`asp-validation-summary`) | Field-level (`asp-validation-for`) | Autofocus on first error | Finding |
|---|---|---|---|---|
| `CustomerOrderRequests/Convert.cshtml` | Missing | Missing | Missing | **FAIL** — add summary + field errors |
| `InventoryWorkflow/CreateTransfer.cshtml` | Present | **Missing** | Missing | **FAIL** — errors only shown in top summary, not under failing line |
| `InventoryWorkflow/Receive.cshtml` | Present | **Missing** | Missing | **FAIL** — line errors keyed to `Lines`, not `Lines[i].Quantity` / `Lines[i].ExpiryDate` |
| `InventoryWorkflow/Return.cshtml` | Present | **Missing** | Missing | **FAIL** — no per-line error display |
| `Purchase/Create.cshtml` | Present | **Missing** | Missing | **FAIL** — no per-line error display |
| Other index pages with inline POST buttons (`Product/Index`, `Supplier/Index`, `Warehouse/Index`, etc.) | Missing (uses `TempData`) | N/A | N/A | Acceptable for delete/toggle buttons; ensure actionable `TempData` text |

Also recommended globally in `site.js`: on any form submit returning `.input-validation-error`, automatically focus the first invalid field and scroll it into view.

---

## 5. Recommended Phase 2 Fix Order (awaiting approval)

1. **Critical:** Untrack `private/keys/key-*.xml`, add `private/` to `.gitignore`, rotate Data Protection key ring, and re-save encrypted AI API keys.
2. **High:** Scope `AiInventoryDataToolService.GetPaymentsSummaryAsync` (and verify `get_customers`/`get_suppliers` policy) by `accessibleWarehouseIds`.
3. **High:** Decide & enforce `BusinessSettings.DiscountApprovalPercent` inside `SalePricingApprovalRules` (or remove/relabel the unused setting).
4. **High:** Add SQL Server `CHECK` constraints via an EF Core migration for non-negative balances, prices, costs, and positive line quantities.
5. **High:** Fix `DemandForecastService.ComputeBaselineMetric` to evaluate `XGBoost_FastAPI` separately from a Naive/MA baseline (and populate `CategoryFamilyMap`).
6. **Medium:** Add duplicate email/phone checks in `CustomerController` / `SupplierController`, bind row-level validation keys (`Lines[i].*`) + `asp-validation-for` in `Receive`, `Return`, `CreateTransfer`, and `Purchase/Create`, add autofocus on first invalid field, fix `PaymentController.cs:777` (`CS8602`), and replace deprecated `dayofweek`/`dayofyear` in `AIMS.ML/app/predictor.py`.
7. **Live Acceptance:** Execute SQL Server concurrency test (two sales on one batch), SSLCommerz sandbox callback replay test, and 5-role direct-URL HTTP matrix against a test database.
