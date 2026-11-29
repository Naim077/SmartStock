# SmartStock Role Authorization Matrix

This matrix describes the server-side MVC access rules applied on branch `codex/role-authorization-hardening`. Role names must match the Identity roles seeded by the application exactly.

| Module / controller | Owner | Manager | Sales Staff | Storekeeper |
|---|---:|---:|---:|---:|
| Dashboard | Yes | Yes | Yes | Yes |
| Product catalogue (Index) | Yes | Yes | Yes | Yes |
| Product Create screen | Yes | Yes | No | No |
| Customers | Yes | Yes | Yes | No |
| Suppliers | Yes | Yes | No | No |
| Purchase orders | Yes | Yes | No | No |
| Sales | Yes | Yes | Yes | No |
| Stock overview and draft adjustments | Yes | Yes | No | Yes |
| Reports | Yes | Yes | No | No |
| Smart Reorder | Yes | Yes | No | No |
| AI Assistant | Yes | Yes | No | No |
| User and role administration | Yes | No | No | No |
| Warehouse administration | Yes | No | No | No |
| Settings | Yes | No | No | No |
| Audit log | Yes | No | No | No |

## Important implementation notes

- These are controller-level authorization checks. Hiding a link or button in Razor is not a security boundary.
- MVC now uses a fallback policy requiring an authenticated principal unless an endpoint explicitly declares `[AllowAnonymous]`.
- The Home controller and Account controller intentionally remain reachable anonymously for sign-in, registration, and public home/error routes.
- Storekeeper is not given Purchase access until a real goods-receipt workflow exists. The current Purchase controller only creates draft purchase orders.
- The feature branch now models warehouses and user assignments. Owner has access to all active warehouses; Manager, Sales Staff and Storekeeper use the active warehouse IDs assigned to their user profile in the stock/purchase/sales/report controller queries currently implemented.
- Storekeeper can access stock overview and draft adjustments only in assigned warehouses. The physical warehouse of adjustment batches is derived from ProductBatch.
- Warehouse administration is Owner-only. The Owner can create/edit/deactivate warehouses and assign warehouses to users.
- Warehouse assignment rules are enforced server-side; non-Owner users with an operational role must have at least one active warehouse assignment.
- Full warehouse-level enforcement still needs to be added to the future purchase receipt, sales posting, return, transfer, and stock-adjustment posting services. A posted movement must reject any batch whose ProductBatch.WarehouseId differs from its document warehouse.
- The AI assistant is restricted to Owner/Manager until it supports role- and warehouse-scoped data retrieval.
- Controller-level authorization does not replace action-level business checks, approval policies, anti-forgery validation, or transaction validation. Those remain required for posting inventory operations.
