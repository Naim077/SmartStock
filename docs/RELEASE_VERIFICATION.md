# SmartStock release verification checklist

This checklist covers database-backed and provider-backed workflows. A successful GitHub build and unit-test run do not prove that the production database, identity roles, SMTP provider, or SSLCommerz callbacks are configured correctly.

## 1. Prepare a safe verification environment

- Use a separate test SQL Server database. Do not run the import, reversal, or count scenarios against production data.
- Configure the SQL Server connection through User Secrets locally or protected environment variables on the host. Do not commit connection strings or credentials.
- Pull the current `master` branch and apply its migrations:

```powershell
git switch master
git pull origin master
dotnet restore
dotnet build .\AIMS.slnx --configuration Release
dotnet test .\AIMS.slnx --configuration Release
dotnet ef database update --project .\AIMS.DataAccess\AIMS.DataAccess.csproj --startup-project .\AIMS.Web.Ui\AIMS.Web.Ui.csproj
```

- Confirm the initial Owner exists and that test users have exactly one intended role. Assign Managers and Storekeepers only to the warehouse(s) used in their test.
- Set up a dedicated test customer and supplier with no previous opening balance, plus at least two warehouses and one product/batch in each.

### 1.1 Role and workflow isolation regression

Use separate accounts for Owner, Manager, Sales Staff A, Sales Staff B, Storekeeper A, Storekeeper B, Customer A and Customer B. Assign at least two warehouses, and make sure the Manager and Storekeeper accounts have deliberately different assignments. Test both navigation and direct HTTP requests; hiding a link is not an authorization test.

- **Owner:** verify business-wide access to operational/financial dashboards, warehouse administration, user/role administration, settings, audit log, opening balances and stock reconciliation. Confirm the last active Owner cannot be deactivated or demoted.
- **Manager:** verify operational and financial access only for assigned warehouses. Direct requests to Users, Settings, Audit Log, Opening Balances, Stock Reconciliation and Smart Reorder must be denied. Create a purchase order and a stock adjustment, then confirm the same Manager cannot approve or reject their own documents. A different Manager with the matching warehouse assignment or the Owner may review them.
- **Sales Staff A/B:** each may create and edit their own draft sales, fulfil their own eligible sales, view/print their own posted invoices and record a receipt only against their own posted sale. Attempt to submit Sales Staff B's draft ID to Sales Staff A's Edit POST action; it must be denied. Sales Staff must not reach Purchases, stock controls, approvals, supplier payments or financial reports. Confirm the product catalogue renders availability status, not exact on-hand quantity or reorder point.
- **Storekeeper A/B:** verify all list, detail and write routes are restricted to each account's assigned warehouses. Storekeepers may receive only approved/partially received purchase orders and may create stock adjustment/count drafts. The creator may edit, submit or delete their own draft; another Storekeeper must be denied those operations. Storekeepers cannot approve adjustments, approve/cancel purchase orders, view financial reports, or access purchase costs/inventory valuation.
- **Customer A/B:** verify products, invoices, payments, refunds, return requests, returns and profile are scoped to the signed-in customer. Substitute Customer B's invoice, payment, request or return IDs into Customer A's URLs and POST bodies; the result must not disclose or mutate Customer B's records. Customer accounts must not access the employee dashboard or workspace controllers.
- **Dashboard activity:** Owner/Manager activity must remain within accessible warehouses; Sales Staff must see only their own sales; Storekeepers must see goods receipts and stock adjustments/counts only for assigned warehouses, without sales or purchase financial activity. Confirm Customer accounts are redirected to their portal.

Record the result and evidence for each role/action pair. These tests require actual Identity accounts and a SQL Server database; the code review alone does not mark them passed.

## 2. Opening balance import and settlement

1. As Owner, upload a UTF-8 CSV with the required headers: Type,PartyId,Amount,SourceReference.
2. Preview a valid customer row and a valid supplier row. Confirm that invalid IDs, non-positive amounts, more than two decimal places, duplicate counterparties, and the Walk-in customer are rejected.
3. Confirm the batch once. Verify each row creates a posted OpeningAccountBalance document, a version snapshot, an Owner approval, an account entry, and a source reference.
4. Confirm the same batch again. Verify no second ledger posting occurs. Upload a new batch that repeats a posted customer or supplier and verify confirmation is blocked; the unique filtered indexes should protect against concurrent duplicates too.
5. As Owner, record a partial customer opening-balance counter receipt. Verify the payment allocation points to the OpeningAccountBalance document and the customer due decreases by exactly the receipt amount.
6. As Owner, record a partial supplier settlement. Verify it allocates to the opening payable and the supplier outstanding amount decreases.
7. As Manager, verify unassigned opening balances are not visible or payable. Verify Manager settlement continues to include only receipts in assigned warehouses.
8. Compare the Customer Dues and Supplier Payables reports against the account-entry and allocation ledger totals as of the same business date.

## 3. Physical stock count lifecycle

1. As Storekeeper, create a count session for one assigned warehouse and record expected and counted quantities. Submit it for review; the submission itself must not change stock.
2. Inspect the count details: expected quantity, counted quantity, variance, captured product movement version, and captured bucket movement version should be visible.
3. Before the first count is approved, post another stock movement for one of its counted products/buckets. Reopen the count and verify the snapshot is marked stale.
4. Attempt approval/posting of the stale count. It must be rejected by the posting validation. Reject the stale session and create a fresh count instead.
5. Approve and post the fresh count. Verify stock movement and stock-balance quantities reconcile to the counted quantities, and the posted session remains a historical record rather than becoming stale due to its own posting.
6. As Manager and Storekeeper, attempt to open a count in an unassigned warehouse using a direct URL. It must return Forbidden.

## 4. Reports

- Download each available report as CSV, Excel and PDF: operational, Customer Dues, Supplier Payables, Stock Ledger, Sales, Purchase Receipts, Expiring Stock, and Dead Stock.
- Open the .xlsx files in Excel or LibreOffice and ensure the workbook loads. Values beginning with =, +, - or @ must remain text and must not execute as formulas.
- Open the PDFs and check page breaks, totals, date ranges and displayed labels. The simple PDF layout uses a monospaced text table and substitutes unsupported characters; verify whether that meets the business presentation expectation.
- Repeat with Owner and Manager accounts. Verify the selected warehouse filters and the permitted report scope are identical across CSV, Excel and PDF.

## 5. Customer invitations and SMTP

- Configure SMTP as documented in docs/SMTP_CONFIGURATION.md using a test sender and test customer mailbox.
- Create a new customer invitation and resend an existing pending invitation. Verify that the message reaches the mailbox, the link is valid for its stated period and only once, and the account remains locked before acceptance.
- Accept the link, set a password, and verify the account can sign in only after acceptance.
- Disable SMTP or use an invalid test endpoint. Verify the page shows delivery failure, keeps the account pending/locked, and exposes the manual one-time link fallback. No credentials or invitation token should appear in application logs.

## 6. SSLCommerz Sandbox

- Configure Sandbox Store ID and Store Password only in protected User Secrets/environment variables. Keep the configured mode set to Sandbox.
- Complete a test customer checkout and verify the application validates the gateway response server-side before posting the customer receipt.
- Test success, failed/cancelled, duplicate callback/IPN, amount mismatch, currency mismatch, and transaction-ID mismatch cases. Duplicate notifications must not create duplicate ledger entries or allocations.
- Verify the posted payment, settlement event, allocation, customer due and payment details agree. Test Owner reversal only after all reversal preconditions are met, then verify the compensating ledger posting and restored due.
- Do not switch to Live mode until the merchant has completed its own onboarding and sandbox reconciliation checks.

## Verification status

As of this branch update, the repository changes can be validated by GitHub Actions and the automated tests in AIMS.Tests. Live SQL Server execution, mailbox delivery through a real SMTP provider, and SSLCommerz Sandbox callbacks have not been run from this session because deployment credentials and an accessible test environment were not provided. Record the date, test database, role used, outcome, and evidence for each checklist item before release.

## 7. Inventory notification centre

- Sign in as Owner and open the bell in the private top bar. Verify active low-stock, out-of-stock, and expiring-batch alerts are listed and resolved alerts are hidden.
- Sign in as Manager and Storekeeper with assignments to different warehouses. Verify each account sees only alerts for its assigned warehouses; attempt to POST an alert ID from an unassigned warehouse and verify access is denied.
- Verify Mark as read and Mark all as read are POST requests with antiforgery tokens, update only the signed-in user's read receipts, and do not change shared alert acknowledgement state or stock balances.
- Verify a user with Sales Staff or Customer role cannot access `/Notifications`.
- Confirm the page remains usable when there are no active alerts and when the alert list is large.
- Note: personal read receipts are separate from the shared operational acknowledgement metadata. This version does not yet send email or generate purchase/sales workflow notifications.


### 7.1 Per-user read/unread regression

- Sign in as two employees who can see the same active alert. Mark it as read as Employee A; verify it remains unread for Employee B until B reads it.
- Use Mark all as read as Employee A and verify only A's visible alerts are marked read. Confirm Employee B's unread count is unchanged.
- Verify read timestamps are stored in UTC and the composite key prevents duplicate receipts for the same alert/account.
- Verify Mark as read and Mark all as read are POST-only with antiforgery tokens and do not modify `Alert.AcknowledgedByUserId`, `Alert.AcknowledgedUtc`, stock balances, or alert resolution.
- Verify Manager and Storekeeper cannot create read receipts for alerts belonging to unassigned warehouses; Sales Staff and Customer remain denied access.


### 7.2 Live notification badge

- Sign in as Owner, Manager and Storekeeper. Verify the bell badge displays each account's own unread count, capped visually at `99+`, and is hidden at zero.
- Create or resolve an inventory alert within the user's visible warehouse scope. Verify the badge refreshes within 30 seconds without a page reload; switching back to a visible browser tab triggers an immediate refresh.
- Mark an alert read and verify the count falls after the redirected page loads. Mark all as read and verify the badge disappears when the count reaches zero.
- Verify the unread-count endpoint is not cached and is inaccessible to anonymous, Sales Staff and Customer accounts. Verify a Manager/Storekeeper cannot infer unread alerts from unassigned warehouses.
- Simulate a temporary network failure and verify the badge retains its last known value without breaking navigation.

## 8. AI warehouse-scope regression

- Run `AiWarehouseScopePolicyTests` in the automated test suite.
- Create a Manager assigned to one warehouse and another active warehouse containing different low-stock and reconciliation alerts. Ask the AI Assistant for an inventory summary and reorder suggestions; it must not count or disclose alerts from the unassigned warehouse.
- Verify batch-expiry alerts are visible only when the related batch belongs to an assigned warehouse.
- Verify unknown alert condition-key formats fail closed rather than becoming visible to a partial-warehouse user.
- Verify business-wide reorder suggestions are shown only when the user's accessible warehouse set covers every active warehouse. Until `ReorderSuggestion` stores a warehouse key, scoped users should receive an explicit unavailable-scope explanation rather than aggregated suggestions.
- Repeat with Owner access and confirm business-wide results remain available.
