# SmartStock Role Authorization Matrix

This document describes the role rules implemented on `feature/smartstock-ui-ux-redesign` and compares them with the five-role matrix in the supplied **SmartStock SRS v1.5 (Draft for Review, 27 December 2026)**. It is an implementation status record, not a claim that every SRS requirement is complete.

## Employee and customer roles

| Capability | Owner | Manager | Sales Staff | Storekeeper | Customer |
|---|---:|---:|---:|---:|---:|
| Dashboard | Full business view | Operational and financial view | Own sales view | Stock/receiving view | No employee dashboard |
| Product catalogue | View and maintain | View and maintain | View, selling price only | Operational fields only | Active catalogue, selling price and availability only |
| Product/category maintenance | Yes | Yes | No | No | No |
| Supplier master | Yes | Yes | No | No | No |
| Customer master | Yes | Yes | Select for own sales only | No | Own contact details only |
| Customer portal invitation | Yes | Yes | No | No | No |
| Purchase order create/approve/cancel | Yes | Yes | No | No | No |
| View approved PO/receive goods | Yes | Yes | No | Approved receiving information only | No |
| Sales | All authorized warehouses | All assigned warehouses | Own-created sale documents and assigned warehouses | No | Submit order request (not implemented yet) |
| Customer receipts | Yes | Yes | Only against own-created sale | No | Own due payment online (not implemented yet) |
| Supplier payments | Yes | Yes | No | No | No |
| Stock overview and operational movements | Yes | Yes | No | Yes, assigned warehouses | Availability only |
| Stock adjustment submission | Yes | Yes | No | Yes | No |
| Stock adjustment approval/posting | Yes | Yes | No | No | No |
| Sales return request creation | Yes | Yes | Request against permitted sale | No | Customer return requests (not implemented yet) |
| Sales return approval/posting | Yes | Yes | No | No | No |
| Reports and financial valuation | Yes | Yes | Own sales only, no cost/margin reports | No financial reports or valuation | Own invoices, receipts and due summary |
| Smart Reorder and AI Assistant | Yes | Yes | No | No | No |
| User/role administration | Yes | No | No | No | No |
| Business settings, warehouses and audit | Yes | No | No | No | No |

## Server-side enforcement

- Controllers use ASP.NET Core Identity role authorization. The application has a fallback authorization policy, so newly added endpoints require an authenticated user unless explicitly marked anonymous.
- Customer routes use `[Authorize(Roles = "Customer")]`. Each portal query derives the customer record from the authenticated User ID and the optional one-to-one `Customer.UserId` link. No portal action accepts a caller-selected CustomerId.
- Customer login creation is limited to the Owner/Manager invitation action. Employee User Administration excludes Customer-role accounts and rejects attempts to create or assign that role without a Customer link.
- Customer archival is separate from login deactivation. An archived customer keeps a usable linked Identity account and can sign in to read invoices, payments, returns/credits, credit limit and due balance; the portal profile is read-only. Owner/Manager can reactivate the customer record. Manual login security revocation remains an Identity/Profile operation.
- Sales Staff sale lists, draft edit/delete actions, fulfilment, returns, and payment details are restricted to documents they created. Sales Staff payments must reference one of their own sales; supplier payments and general customer-ledger receipts are denied.
- Storekeeper can view and receive only approved/partially received purchase orders. Purchase approval and sales-return posting are Owner/Manager operations.
- Stock, product, and dashboard responses omit purchase cost, WAC/inventory valuation, or business-wide purchase/financial metrics from roles that must not see them. Storekeeper receives operational quantities; Customer sees availability only.
- Non-Owner operational inventory access is scoped to assigned warehouses in the relevant controllers. Owner has business-wide warehouse access.
- The UI hides links that are not relevant to a role, but server-side authorization and action-level ownership/warehouse checks remain the security boundary.

## Customer account lifecycle

1. Owner/Manager selects an active, registered customer with a unique email and generates a single-use Identity reset link.
2. The Customer Identity account is created with the Customer role, a UserProfile, and a one-to-one Customer.UserId link. It is initially locked until the recipient sets a password.
3. The token provider is configured for a 30-minute token lifetime. When SMTP is not configured, the current view exposes the one-time link for the Owner/Manager to deliver securely; automatic email delivery is not yet wired.
4. Customer login redirects to the customer portal. Customer details are not exposed to employee routes through the portal navigation.
5. Deactivating a linked customer deactivates the UserProfile, locks the Identity account, and rotates the security stamp. Reactivating restores access.

## Verification and remaining SRS gaps

The .NET 10 GitHub Actions build passes for the current role/customer invitation changes. This does not constitute a runtime permission test, database migration test, or end-to-end browser test.

The following SRS workflows are **not yet implemented** and must not be treated as available:
- Customer order requests, cancellation while Submitted, staff conversion/rejection with a reason, and deduplication (FR-PORT-04/05).
- Customer-initiated return requests with staff approval/rejection state (FR-PORT-06). Current customer Returns page displays existing sale-return records only.
- Customer online due payments and verified SSLCommerz payment allocation into the customer ledger (FR-PAY-01..08). Current Customer Payments page is read-only history; the existing gateway callback records settlement status but does not implement the complete customer due allocation/reconciliation workflow specified by the SRS.
- Authentication cookies expire after 30 minutes of inactivity and now carry a protected session-start timestamp that enforces a 12-hour absolute lifetime even when sliding renewal occurs. Security-stamp revalidation is 45 seconds; deactivation, role changes and password changes rotate the security stamp.
- SRS audit requirements for privileged denials, all security events, exports and atomic audit persistence.
- Stock-count capture/approval and several financial reports/dashboard metrics listed in FR-STK-04 and FR-RPT-01..03.
- Automated tests for positive and negative role/warehouse/ownership cases; the repository currently has no dedicated test project.

Any additional SRS requirements should be implemented as explicit transactional workflows and migrations, not approximated with navigation visibility or browser-only state.
