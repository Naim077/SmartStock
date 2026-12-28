---
name: ui-ux-pro-max
description: UI/UX design intelligence for web, mobile, and desktop. Use when designing, building, reviewing, or fixing interfaces, components, design systems, accessibility, responsive layout, typography, color, charts, or animation.
---

# UI/UX Pro Max — SmartStock Agent Skill

Use this skill whenever changing the SmartStock interface. Read the full official skill guide and run its bundled searchable design-system workflow after completing the official installation.

Official upstream: https://github.com/nextlevelbuilder/ui-ux-pro-max-skill

## SmartStock implementation guardrails

- Read the root SRS v1.5 before starting. It is a 32-page draft for review dated 27 December 2026, not an approved baseline.
- Preserve the existing AIMS solution architecture and ASP.NET Core MVC / Razor / Bootstrap / JavaScript / jQuery implementation. Do not migrate to React, Next.js, Tailwind, or another UI framework.
- Keep business logic in existing server-side controllers/services/facades. Do not invent routes, properties, view-model fields, fake metrics, sample transaction records, or client-only authorization.
- Keep controller/action routes, form names, input names, validation attributes, antiforgery tokens, model bindings, pagination/filter query parameters, and integration hooks working.
- Server-side authorization is authoritative. Hiding links is only navigation; never weaken authorization attributes, role attributes, policies, controller checks, or field-level data filtering.
- The current hardened role matrix is documented in docs/AUTHORIZATION_MATRIX.md. Keep the Customer role and separate customer portal only if corresponding portal controllers/actions are present and authorized; do not expose employee workspace navigation to Customers.
- SRS v1.5 interface rules require role-based navigation, Customer portal items Products / My Orders / My Invoices / My Returns / Profile, keyboard scanner text input, accessible non-colour-only stock state, and responsive layouts from 360px to 1920px.
- Accessibility: keyboard operation, visible focus, labels, field-level errors, non-colour-only status, meaningful accessible names, reduced-motion support, and WCAG 2.2 AA contrast for core flows.
- Motion must be restrained and purposeful. Respect prefers-reduced-motion. Maintain minimum 44px touch targets where practical.
- Use the existing styles.css and shared Razor layout as the design-system foundation. Avoid duplicate competing component systems and avoid destructive overwrites of module-specific styles.
- Start by auditing the actual hardened branch and mapping each existing Razor view to its controller and view model. Redesign progressively and build/test after each logical slice.
- Do not say that tests pass unless you execute them and inspect their exit status.
