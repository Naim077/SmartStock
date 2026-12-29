# SmartStock Role Authorization and SRS Implementation Status

This document records the implementation on `master` and the follow-up `fix/role-workflow-audit` branch against **SmartStock SRS v1.5, Draft for Review, 27 December 2026**. The SRS is a draft, not an approved baseline. A green build is not a substitute for runtime, migration, security, or business acceptance testing.

## Role matrix

| Capability | Owner | Manager | Sales Staff | Storekeeper | Customer |
|---|---:|---:|---:|---:|---:|
| Dashboard | Full business view | Operational/financial view | Own sales view | Stock/receiving view | No employee dashboard |
| Product catalogue | Maintain and view | Maintain and view | Selling price and saleable information | Operational fields | Active products, selling price and availability |
| Product/category maintenance | Yes | Yes | No | No | No |
| Supplier/customer master | Yes | Yes | Select customers for permitted sales | No | Own contact details only |
| Customer portal invitation | Yes | Yes | No | No | No |
| Purchase order create/approve/cancel | Yes | Yes | No | No | No |
| View approved PO/receive goods | Yes | Yes | No | Assigned/authorized receiving work | No |
| Sales | All permitted records/warehouses | Permitted records/warehouses | Own-created sales and assigned warehouses | No | Submit an order request |
| Customer receipts | Yes | Yes | Own-sale scope only | No | Pay own posted invoice due online |
| Supplier payments | Yes | Yes | No | No | No |
| Stock overview/movements | Yes | Yes | No | Assigned warehouses, operational quantities | Availability only |
| Stock adjustment submission | Yes | Yes | No | Yes | No |
| Stock adjustment approval/posting | Yes | Yes | No | No | No |
| Customer return requests | Review/approve/reject | Review/approve/reject | No customer return approval | No | Submit/cancel own request |
| Sales return posting | Yes | Yes | Request only | No | No |
| Financial reports/valuation | Yes | Yes | No cost/margin visibility | No | Own invoices, payment/refund/due views |
| Smart Reorder (current product-wide suggestions) | Yes | No until suggestions are warehouse-scoped | No | No | No |
| AI Assistant (queries constrained to accessible warehouses) | Yes | Yes | No | No | No |
| User/role administration | Yes | No | No | No | No |
| Business settings and audit | Yes | No | No | No | No |

## Server-side enforcement

- ASP.NET Core Identity role authorization is used with an authenticated fallback policy. Public endpoints must opt in using `[AllowAnonymous]`.
- Customer portal actions require the Customer role and derive the customer from the authenticated user ID and one-to-one `Customer.UserId` link. Customer IDs are not accepted as authorization inputs.
- Customer login creation is initiated by public Customer registration or the Owner/Manager invitation flow. Customer identities are visible in the Owner-only User Administration area so the Owner can deactivate an account or promote a reviewed customer identity; public registration never accepts an employee role from the browser.
- An archived customer can still authenticate and view their own historical information; profile updates and new customer transactions are blocked while archived. The account remains read-only until the customer is reactivated.
- Sales Staff sale access, draft edits/deletes, fulfilment, invoices, and payment details are scoped to their own sales. Both the sale-edit GET and POST actions enforce creator ownership. The product catalogue shows Sales Staff selling price and availability status, not exact on-hand quantity or the stock reorder point. Supplier payments, general customer-ledger receipts, stock/adjustment pages, and reports are denied to Sales Staff.
- Storekeeper purchase receiving is restricted to approved/partially received orders and assigned warehouses. Storekeepers may prepare, edit, submit, and delete only their own draft stock adjustments; they cannot approve or post adjustments. The Storekeeper dashboard activity feed contains only goods receipts and stock changes within assigned warehouses.
- Managers are limited to assigned warehouses and may not approve or reject their own purchase orders or stock adjustments. Another authorized Manager or the Owner must review those actions; the Owner retains final override. Sales-pricing approval already prevents a Manager from approving their own sale.
- Smart Reorder suggestions currently have no warehouse key and contain product-level quantities/costs aggregated without a safe Manager warehouse filter. Until the suggestion model and generator persist warehouse-specific snapshots, Smart Reorder is Owner-only. AI Assistant remains available to Owner/Manager because its data tools explicitly receive and enforce the user's accessible warehouse set.
- Customer product responses contain selling price and in-stock status, not stock quantities, purchase cost, WAC, margin, or supplier information. Customer portal pages derive the customer from the authenticated identity and do not accept a customer ID as an access-control input.
- Dashboard activity is role-scoped: Owner/Manager see their permitted sales, purchase and stock activity; Sales Staff see only their own sales activity; Storekeepers see receiving and stock-control activity for assigned warehouses. Customers have no employee dashboard.
- UI navigation is not the security boundary; action-level authorization, ownership checks, and warehouse scope remain enforced server-side. Direct URL and POST regression checks are listed in `docs/RELEASE_VERIFICATION.md`.

## Customer workflows now present

| SRS reference | Current implementation | Status |
|---|---|---|
| FR-PORT-01 | Owner/Manager creates a linked Customer Identity account and a single-use Identity password-reset invitation URL. The view presents the URL for secure manual delivery. | Partial: SMTP delivery and the specified short one-time-code fallback are not wired. |
| FR-PORT-02 | Customer searches active products and sees category, unit, selling price, and In Stock/Out of Stock. | Implemented in the portal response. |
| FR-PORT-03 | Customer sees their own posted invoices, payment attempts/receipts, return credits, refund obligations, credit limit and due summary. | Partial: verify invoice print/receipt output and end-to-end ledger balances before acceptance. |
| FR-PORT-04/05 | Customer submits up to 100 line order requests, retries are deduplicated, cancellation is allowed only while Submitted, and staff may convert to one draft sale or reject with a reason. Conversion does not reserve stock or post a sale. | Implemented workflow; browser/runtime and concurrency tests outstanding. |
| FR-PORT-06 | Customer submits a return request against own posted invoice lines, constrained by remaining allocated/returnable quantity. Staff approval creates a draft sales-return document; rejection reason and status are visible to the customer. | Implemented request/review workflow; stock and financial effects occur only when the draft return is posted through the normal posting workflow. |
| FR-PORT-07 | Customer can change password/contact details; credit limit and account state are not customer-editable. Archived records are view-only. | Implemented; verify in runtime tests. |

## Customer collections and supplier settlements

The payment flows are now separated by business purpose:

- **Online customer due payment (FR-PAY-01..08):** the portal derives the customer from the signed-in account, checks invoice ownership and Posted state, enforces BDT 10.00–500,000.00, and prevents a second unexpired checkout attempt for the invoice. The server saves the attempt and unique transaction ID before hosted checkout. Success/IPN callbacks call server-side Order Validation and compare transaction ID, amount and currency. A low-risk validated receipt posts in a serializable transaction with invoice receivable, receipt credit, allocation, idempotency and settlement history. High-risk payments are held until Owner review; rejection/overpayment creates refund obligations. Pending transactions are rechecked by the reconciliation service/worker.
- **Counter customer receipt (FR-SAL-05):** Owner/Manager can record receipts against any posted invoice; Sales Staff can record only against their own created sales. Amount cannot exceed the current invoice due. Cash, bank transfer and cheque are supported; cash tender/change are stored separately. Allocation links the receipt to the invoice debit in one serializable transaction.
- **Supplier payable settlement (FR-SUP-02/FR-PUR-05):** each newly posted goods receipt writes a supplier payable credit entry. Owner/Manager can record cash, bank-transfer or cheque payments, capped at the current posted payable (no supplier advances). The payment is allocated oldest-first to outstanding goods-receipt payable entries. A new Supplier Ledger page shows posted receipts, allocated and outstanding amounts, payment references and allocations.
- SSLCommerz is now used for customer incoming payments only. Legacy SupplierPayment gateway callbacks are held for manual reconciliation rather than falsely marked as a supplier settlement. Refund obligations are recorded and can be marked settled with an external reference; the app does not execute an SSLCommerz refund on its own.

**Not yet acceptance-verified:** sandbox/live callback replay, concurrent requests against a real SQL Server database, scheduled worker behavior in the deployed host, customer invoice/receipt printing, actual ledger balances, old payable backfill, and supplier ledger source drill-down. Supplier balances from receipts posted before the new payable ledger entry change are not automatically backfilled.

## Stock integrity reconciliation

- A daily hosted worker runs stock reconciliation and records a JobRun. The Owner can inspect open discrepancies and recent runs in Administration > Stock integrity, and trigger a fresh run.
- Batch/bucket quantity projections and warehouse/product quantity plus inventory-value projections are compared with the sum of StockMovement rows. A discrepancy opens or refreshes an Alert; once a later run finds the condition cleared, the alert is resolved.
- The service is intentionally read-only with respect to stock and inventory balances. It reports discrepancies and never overwrites the balance projection or invents an adjustment.
- Opening stock without corresponding movement history can appear as a discrepancy until controlled opening-balance/movement posting is implemented. Stock-count capture, approval, version invalidation and approved correction remain outstanding.

## Request throttling and response security

- Account endpoints are limited to 10 requests per minute per remote-IP/account partition.
- Customer portal endpoints are limited to 90 requests per minute per remote-IP/account partition.
- Payment and gateway callback endpoints are limited to 120 requests per minute per remote-IP/account partition. Throttled requests receive HTTP 429 and a Retry-After header.
- The web application sets Content-Security-Policy, frame protection, MIME-sniffing protection, Referrer-Policy, and Permissions-Policy headers. HSTS remains enabled outside Development.
- Reverse-proxy deployments must configure trusted forwarded headers so rate-limit partitions use the real client address; untrusted X-Forwarded-For values must not be accepted.

## Audit implementation

- EF Core SaveChanges now creates redacted audit rows for tracked business-entity additions, edits, and deletes in the same SaveChanges/transaction. If the audit insert fails, the corresponding tracked entity changes are not committed.
- Audit rows are append-only through the ApplicationDbContext SaveChanges API.
- Failed login attempts are recorded using a one-way hash of the entered email; the raw email and password are not stored in that event.
- Before/after JSON snapshots recursively redact password, token, secret, API key, connection string, email, phone, address, contact, payment-card, bank-account, and gateway transaction-reference fields.
- HTTP 403 authorization denials are recorded with path and method, without query strings.
- Authentication, customer portal and payment controller endpoints have fixed-window rate-limit policies; the response includes a Retry-After header. Security response headers include CSP, nosniff, frame denial, referrer policy and permissions policy. Rate-limit correctness behind the production reverse proxy depends on configuring trusted forwarded headers; otherwise users may share the proxy IP partition.
- Owner audit-log viewing and CSV export are recorded; the CSV neutralizes spreadsheet formulas.
- This is application-level append-only behavior, not protection against privileged database operators. The audit implementation still needs a test suite and a full review of non-EF/raw-SQL paths, logout/security events, all exports, and integration/job events before FR-AUD-01..03 can be marked fully accepted.

## Operational reporting added

- Customer Dues reports open posted invoice debit entries after customer receipt, return-credit and other allocations as of the chosen date. Manager access is limited to assigned warehouses.
- Supplier Payables reports open posted goods-receipt credit entries after allocated supplier settlements as of the chosen date. Manager access is limited to assigned warehouses.
- Stock Ledger shows dated stock movement rows with product, batch, warehouse, bucket, quantity delta and inventory-value delta. It is date/product/warehouse filtered, limits a query to 5,000 rows, and can be exported to CSV.
- CSV values are quoted and formula-leading values are neutralized. These reports read posted ledger/movement records and do not change balances.

## Implemented stock-control follow-up

- Stock adjustments now follow Draft → Submitted → Approved/Rejected. Submission stores an immutable payload hash and server-captured bucket/product movement versions; approval refuses stale or modified payloads. Physical-count entry accepts the counted quantity and computes variance on the server. The count snapshot is currently captured when the count form is submitted, not at the start of a long-running physical count; a persisted count-session start/finish workflow is still required for that exact SRS control.

- Posted sales receive a configured-prefix, year-scoped sequence while the serializable posting transaction holds the settings row lock. Sales Staff can open and print only their own posted invoices within assigned warehouses; Owner/Manager access is warehouse-scoped.

## Additional report coverage

- The report controller provides Sales / Gross Margin, Purchases / Goods Receipts, Expiry, Dead Stock, Customer Dues, Supplier Payables and Stock Ledger reports with CSV export; the report hub includes KPI summaries and a detailed product/warehouse Stock Summary. Sales / Gross Margin nets posted return credits and the inventory value restored through those returns up to the report end date.
- Employee and customer password creation/change now enforce the SRS 12-character minimum. This does not yet provide SMTP delivery or the documented short recovery-code fallback.

## Remaining SRS gaps

The following items are still incomplete or have not been demonstrated against acceptance tests:

1. **FR-AUTH-05 / FR-PORT-01:** automatic SMTP invitation/reset delivery; a documented Owner-issued short one-time recovery code when SMTP is unavailable.
2. **FR-AUD-01..03:** full event coverage and atomic audit verification for every required mutation, raw SQL path, logout/recovery/security event, report/export, scheduled job, and integration event. Application-level append-only does not prevent privileged database tampering.
3. **FR-CUS-02 / FR-SUP-02 / FR-PUR-05:** backfill supplier payable entries for historical goods receipts; add approved opening supplier balances; add explicit supplier-to-receipt drill-down and reversal/reallocation handling for erroneous GRNs and supplier payments.
4. **FR-SAL-04..05 / FR-SAL-09:** sequential invoice numbering and a printable posted-invoice view are now present. Manual counter receipts support partial payments against posted invoices, including cash tender/change, bank transfer and cheque. Still missing or not accepted: split tender during initial sale confirmation, payment reversal/void with linked ledger reversal, and a complete refund pending/approved/settled lifecycle. Customer refund obligations are tracked but actual SSLCommerz refunds are not initiated by the application.
5. **FR-STK-02 / FR-STK-04 / FR-STK-07:** daily stock reconciliation compares bucket quantities and warehouse/product quantity plus inventory value with movement history, opens/resolves Owner-visible alerts, and records JobRun history. Physical count adjustments now capture counted quantity plus expected quantities and product/bucket movement versions, require submission and Owner/Manager approval or reasoned rejection, derive variance server-side, and reject stale snapshots at approval. Stock is changed only by the approved posting transaction. Owner-only opening stock posting is now supported only for a warehouse/product with zero quantity/value, no bucket history and no prior stock movements; a positive default purchase cost is required. Opening customer/supplier account-balance posting and formal handling of stock/account baselines that pre-date movement history remain incomplete. Reconciliation/count workflows need database-backed concurrency and acceptance tests.
6. **FR-RPT-01..03:** report actions and views now cover Sales, Purchases/Goods Receipts, Gross Margin (posted sales less posted return credits), Stock Summary, Stock Ledger, Expiry, Dead Stock, Customer Dues and Supplier Payables. Date/as-of and warehouse filters are available where relevant, and the operational reports can export CSV. Remaining: pagination instead of the 5,000-row cap, richer product/customer/supplier filters, XLSX/PDF export, and runtime reconciliation of report totals to ledger/source documents.
7. **FR-AI2-07..09 / FR-CFG-03..04:** verify complete AI audit/rate-limit/monthly-budget enforcement, job status/freshness and retry visibility, and backup health against the SRS.
8. **FR-PRD-06 / FR-PUR-06 / FR-RPT-03:** catalog import preview/validation/commit and automated XLSX/PDF report exports remain incomplete; CSV exports exist for operational reports and audit logs.
9. **Verification:** no dedicated automated test project has been verified for positive/negative role, customer ownership, warehouse scope, ledger, callback idempotency, stock concurrency, and migration scenarios. No production database migration or deployed browser/payment end-to-end test has been run in this review.

## Scope decision to resolve

The SRS v1.5 describes a single-business, single-location system and excludes warehouse transfers. The current implementation contains multi-warehouse and stock-transfer concepts. This differs from earlier project requirements that requested multiple warehouses. The intended release scope should be formally confirmed before removing or accepting those capabilities; this status document does not silently change the product scope.


## Inventory notification centre

- The authenticated employee notification centre is available to Owner, Manager and Storekeeper at `/Notifications`.
- Owner can view active inventory alerts across warehouses. Manager and Storekeeper can view alerts only for assigned warehouses. Low-stock alert scope is derived from its warehouse-qualified condition key; expiry alerts are scoped through the related product batch.
- Mark as read and Mark all as read are POST-only and require antiforgery validation. Each employee's read receipt is stored separately in `ss.NotificationRead`; these actions do not change the shared operational acknowledgement fields on `ss.Alert`. The feature does not expose customer notifications or email-delivery controls.
- Notification delivery tracking remains separate from this in-app inventory alert centre. Purchase/sales event notifications and per-user read state are follow-up work, not implied by this first release.


## Per-user notification read state

- Active inventory alerts have a separate `ss.NotificationRead` row for each employee who has read them. The composite key (`AlertId`, `UserId`) guarantees one read receipt per alert/account; the timestamp is stored in UTC.
- Mark as read and Mark all as read affect only the signed-in Owner, Manager or Storekeeper. They do not modify the shared operational acknowledgement fields on `ss.Alert`.
- Alert visibility remains warehouse-scoped for Managers and Storekeepers. A read receipt cannot be created through the notification endpoints for an alert outside the account's permitted warehouses.


- The notification bell's authenticated `GET /Notifications/UnreadCount` endpoint returns only the signed-in employee's unread count and applies the same Owner-wide / Manager-Storekeeper assigned-warehouse scope as the notification list. Responses are marked no-store; the UI refreshes every 30 seconds while the page is visible.
