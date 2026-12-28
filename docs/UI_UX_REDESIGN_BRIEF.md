# SmartStock UI/UX redesign — implementation brief

## Objective
Redesign the existing SmartStock ASP.NET Core MVC application into a cohesive, polished enterprise inventory SaaS workspace. Apply the UI/UX Pro Max skill and the supplied SRS v1.5. This branch is for interface work only.

## Baseline and constraints
- Work on `feature/smartstock-ui-ux-redesign`, created from `codex/role-authorization-hardening`.
- Read `SRS-SmartStock-v1_5.docx` supplied by the project owner and the repository's `docs/AUTHORIZATION_MATRIX.md`.
- Preserve AIMS.Entities, AIMS.DataAccess, AIMS.Facade, AIMS.Framework, AIMS.Services, AIMS.Web.Ui and their responsibilities.
- Frontend stays ASP.NET Core MVC, Razor, Bootstrap, HTML/CSS, JavaScript and jQuery.
- Preserve server-side authorization and business rules. No React/Next/Tailwind migration.

## SRS requirements to respect
- Five user classes in SRS: Owner, Manager, Sales Staff, Storekeeper and Customer.
- Employee role links and returned data must follow authorization. A separate Customer portal must contain only Products, My Orders, My Invoices, My Returns and Profile.
- Main employee UI includes Dashboard, Products, Purchases, Sales, Stock, Suppliers, Customers, Reports, Smart Reorder, AI Assistant, Users/Roles, Audit Log and Settings as applicable to the authenticated role.
- Stock states must use text/icons as well as color.
- Support keyboard-wedge scanner text entry and standard manual typing.
- Core login, sale, receipt, count and report flows need keyboard operation, visible focus, labels, accessible errors and WCAG 2.2 AA practices.
- Responsive from 360px mobile through 1920px desktop; wide data tables may scroll inside their own region.
- Keep transaction and financial data derived from existing server view models. Do not add mock data or invent metrics.

## Implementation plan
1. Audit all layouts, Razor views, controllers, view models, static CSS/JS, and current auth attributes before changing code.
2. Use UI UX Pro Max searches to select a consistent internal-tool design system: color tokens, typography, spacing, component patterns, motion, iconography and chart guidance. Persist design decisions under `design-system/smartstock/`.
3. Improve the shared authenticated layout: responsive sidebar, role-aware navigation, active states, keyboard accessible mobile drawer, topbar, search, notification affordance, profile menu and workspace footer. Do not expose routes that the role matrix denies.
4. Apply the design system to Dashboard, Products, Categories, Suppliers, Customers, Purchases, Sales, Payments, Stock, Inventory Workflows, Reports, Smart Reorder, AI Assistant, Users, Audit Log, Warehouses and Settings.
5. Standardize data tables, pagination, filter bars, forms, validation, dialogs, toast feedback, empty/loading/error states and print views without breaking the existing Razor bindings.
6. Audit login/register/access-denied views and keep initial Owner bootstrap restrictions unchanged.
7. Test role navigation separately for Owner, Manager, Sales Staff and Storekeeper. Do not expose Customer routes unless their authorized portal exists.
8. Verify reduced-motion, keyboard-only navigation, focus visibility, non-color status, 360px/768px/1024px/1440px/1920px layouts, and table overflow.
9. Run `dotnet restore` and `dotnet build AIMS.slnx`; execute available tests. Report any build/test failures honestly.

## Quality rules
- Subtle purposeful transitions (roughly 150–220ms); no decorative excessive motion.
- Respect `prefers-reduced-motion`.
- Aim for 44x44px touch targets.
- Maintain visible 4.5:1 text contrast for normal text.
- No icon-only controls without accessible labels.
- Do not remove antiforgery tokens, model validation, input names, query parameters, or form actions.
- Do not refactor backend architecture as part of UI work.


## Implementation status — 28 December 2026

Applied to this branch:
- Replaced the ASP.NET starter Home, Privacy and Error pages with branded SmartStock public pages and a public shell whose browser title is "SmartStock".
- Moved Access Denied into the signed-in workspace layout.
- Added shared styles for form-field, form-row, form-stack, form-hint, card-footer, grid-two, grid-2 and grid-3, with responsive breakpoints for narrow screens.
- Added role-aware Inventory Workflows cards and hid approval/posting affordances from Sales Staff and Storekeeper where the role matrix does not authorize them.
- Limited the Customer portal's primary navigation to Products, My Orders, My Invoices, My Returns and Profile; payment/refund records are linked from My Invoices and return requests from My Returns.
- Shared light/dark design tokens and reusable workspace styling in `AIMS.Web.Ui/wwwroot/css/styles.css`.
- Responsive dashboard redesign using `DashboardViewModel` with real ledger-backed metrics, including 30-day gross margin (Owner/Manager), top-five products over 30 days (Owner/Manager), and an accessible 30-day posted sales trend chart with daily data table (Owner/Manager/Sales Staff, role/warehouse scoped).
- Dashboard financial summaries and recent aggregate transaction records restricted in the view to Owner/Manager; server-side authorization remains the security boundary.
- Login/register visual palette aligned with the workspace.
- Customer portal views and navigation implemented under `CustomerPortalController`.
- Page-specific styles aligned for Products, Suppliers, Customers, Purchases, AI Assistant, Opening Balances, Physical Stock Counts, and Owner opening-balance receipts.
- Mobile navigation drawer keyboard handling improved with inert closed state, focus movement, focus wrapping and Escape/backdrop support.
- Added missing `#i-activity` SVG symbol used by the Physical counts navigation link in `_PrivateLayout.cshtml`.
- Design decisions recorded in `design-system/smartstock/MASTER.md`.

Remaining manual/environment verification:
- Run live SQL Server migration/backfill, SMTP mailbox delivery, and SSLCommerz Sandbox callback verification as listed in `docs/RELEASE_VERIFICATION.md`.
- Complete visual and keyboard/screen-reader QA across 360px/768px/1024px/1440px/1920px viewports with real role accounts.
