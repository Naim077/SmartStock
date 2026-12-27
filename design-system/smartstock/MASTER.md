# SmartStock Design System

**Source:** UI UX Pro Max design intelligence, applied to SmartStock SRS v1.5 and the existing ASP.NET Core MVC application.
**Product match:** Inventory & Stock Management (official product catalog match 102), supported by Analytics Dashboard (match 7) and B2B Service (match 5).
**Status:** Initial design-system implementation committed on `feature/smartstock-ui-ux-redesign`. The whole application has not yet completed its page-by-page visual QA.

## 1. Design direction

- **Pattern:** Operational app shell with persistent role-aware sidebar, contextual topbar, data-dense dashboard and task-focused module pages.
- **Style:** Flat Design + Minimalism & Swiss Style. Prioritize hierarchy, useful whitespace, legible tables and predictable controls over decorative effects.
- **Dashboard:** Real-time monitoring + data-dense KPI cards. Only display figures supplied by existing server-side view models.
- **Color:** Trust blue actions with neutral slate surfaces. Functional status colors reinforce labels and icons rather than replace them.
- **Typography:** Inter for UI text, using system fallbacks so the app remains readable if the web font is unavailable.
- **Motion:** Short transform/color/shadow transitions for navigation, cards and buttons. Respect `prefers-reduced-motion`; do not animate layout dimensions or delay navigation.

## 2. Tokens

| Token | Light value | Purpose |
|---|---|---|
| Primary | `#2563EB` | Main actions, links and focus |
| Primary hover | `#1D4ED8` | Hover and pressed action |
| Primary soft | `#EFF6FF` | Selected/quiet blue surface |
| Background | `#F8FAFC` | Workspace canvas |
| Surface | `#FFFFFF` | Cards, forms and panels |
| Surface soft | `#F1F5F9` | Table heads and control surfaces |
| Text | `#172033` | Primary text |
| Muted | `#64748B` | Supporting text |
| Border | `#E2E8F0` | Dividers and controls |
| Danger | `#B91C1C` | Error / out-of-stock |
| Warning | `#92400E` | Low-stock attention |
| Success | `#166534` | Positive completion |

Dark mode tokens are defined alongside light tokens in `AIMS.Web.Ui/wwwroot/css/styles.css`.

- Radius: 9px controls, 12–14px cards/panels.
- Elevation: soft shadow on cards; stronger shadow only for overlays and hover.
- Spacing: multiples of 4px; use consistent 8–20px component gaps and 20–36px page gutters.
- Responsive target: 360px–1920px; wide data tables scroll inside their own region.
- Focus: visible 3px focus outline; never remove focus without an equivalent replacement.

## 3. Component rules

1. Preserve Razor routes, controller/action names, model bindings, form input names, anti-forgery tokens, validation messages, pagination/filter query parameters and integration hooks.
2. Keep shared styles in `wwwroot/css/styles.css` for buttons, cards, tables, badges, controls, dialogs and feedback. Avoid a second competing component system.
3. Every stock state must use readable text and optionally an icon; never rely on color alone.
4. Forms show persistent labels and field-level errors. Rejected requests retain safe entered values.
5. Empty/loading/error/success states must not shift the page unnecessarily or invent business records.
6. The mobile navigation drawer is keyboard operable: closed navigation is inert and hidden from assistive technology; opening moves focus into the drawer; Tab remains inside; Escape/backdrop closes and focus returns to the trigger.
7. Use restrained motion and respect `prefers-reduced-motion`.
8. Server-side authorization remains authoritative. Razor link visibility is only a convenience and is not a security boundary.
9. Do not create customer portal navigation until authenticated customer portal controllers/actions and authorization exist.
10. Do not add charts or KPI values unless backed by actual server-side data.

## 4. SRS v1.5 alignment and current gaps

SRS v1.5 defines five intended roles: Owner, Manager, Sales Staff, Storekeeper and Customer. The current hardened MVC authorization matrix covers four employee roles. The supplied branch currently has no customer portal controller or corresponding Customer role, so a portal was not fabricated.

The current dashboard view model exposes inventory value, active products, units on hand, low/out-of-stock counts, today's sales/invoice count, open/draft purchase orders, stock-alert rows and recent activity. The dashboard redesign uses those values only. It does not invent gross margin, top-five product aggregates or a transaction-derived 30-day sales trend, which the SRS specifies but the current view model does not supply.

Financial summaries and recent aggregate transaction records are shown only to Owner/Manager. Sales Staff and Storekeeper retain operational stock/product views. This UI restriction supplements rather than replaces controller authorization.

## 5. Implemented in this branch

- Shared workspace palette, typography, navigation, cards, KPI surfaces, tables, status treatments, controls, modal and responsive refinements.
- Dashboard layout redesigned using existing server view model properties only.
- Dashboard financial cards and recent transaction activity gated to Owner/Manager; stock overview link shown to Owner/Manager/Storekeeper; Sales Staff retains allowed sale action.
- Login/register branding aligned to the blue workspace palette.
- Mobile drawer now applies `inert` and `aria-hidden` while closed, moves focus on open, wraps keyboard focus and handles Escape/backdrop close.

## 6. Remaining validation

- Build `AIMS.slnx` with the repository's .NET 10 SDK and inspect the exit code.
- Test Owner, Manager, Sales Staff and Storekeeper navigation with real accounts.
- Inspect customer portal requirements before implementing Customer role/routes.
- Visually verify 360, 390, 768, 1024, 1440 and 1920px widths.
- Review all remaining module views (Products, Categories, Suppliers, Customers, Purchases, Sales, Payments, Stock, Workflows, Reports, Smart Reorder, AI Assistant, Users, Audit Log, Warehouses and Settings) for layout and component consistency.
- Run keyboard-only and screen-reader smoke tests on login, sale, receiving, stock count and reports.
