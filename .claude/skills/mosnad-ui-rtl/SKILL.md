---
name: mosnad-ui-rtl
description: >
  Arabic RTL UI standards, Interactive Server Blazor styling conventions, design tokens,
  accessible focus/contrast rules, and clear Arabic copy patterns for MosnadFood.Web.
  USE WHEN designing or editing Razor components, pages, modals, CSS isolation files,
  design tokens, or Arabic microcopy in MosnadFood.Web.
---

# Mosnad Arabic RTL UI & Design System

UI, RTL, typography, accessibility, and token standards for **MosnadFood.Web** (Blazor Web App with **Interactive Server** on .NET 10).

## Stack Boundaries

- **Framework:** Blazor Web App (`InteractiveServer` render mode) — **not** Blazor WebAssembly.
- **Styling:** Bootstrap 5 RTL (as shipped in `wwwroot/lib/bootstrap`), CSS Custom Properties (`tokens.css`), and Blazor CSS Isolation (`.razor.css`).
- **Do NOT introduce:** React, Tailwind CSS, Vue, or unapproved third-party component suites.

## RTL & Arabic Typography Rules

1. **Root Direction & Logical CSS:**
   - Enforce `dir="rtl"` and `lang="ar"` at the document root (`App.razor`).
   - Use CSS logical properties (`margin-inline-start`, `padding-inline-end`, `inset-inline-start`) and Bootstrap RTL utilities (`ms-*`, `me-*`, `ps-*`, `pe-*`, `text-start`). Never hardcode `left`/`right` for layout spacing.
   - Mirror directional icons (chevrons, back/next arrows) in RTL.

2. **Numbers, Currency, and Cutoff Times:**
   - Display prices, budgets, delivery fees, and times clearly with tabular alignment (`font-variant-numeric: tabular-nums`) and explicit units (e.g., `ر.س` / `10:50 صباحاً`).
   - Wrap technical codes, order references, or mixed Latin/numeric IDs in `<span dir="ltr">...</span>`.

3. **Arabic Microcopy Standards:**
   - Use concise, polite, unambiguous Arabic action labels (e.g., `تأكيد طلب الغداء`, `جاري تأكيد الطلب...`, `تم إغلاق الطلبات الساعة 10:50 صباحاً`).
   - Always separate meal cost from company-covered delivery fee in copy (e.g., `رسوم التوصيل: تتحملها الشركة (خارج ميزانيتك)`).

## Required Component & Interactive States

Every interactive screen and button must define:
- **Loading (`جاري التحميل`)** — skeleton or spinner with `aria-busy="true"` and disabled submit action.
- **Empty (`لا توجد وجبات متاحة حالياً`)** — informative message and next step.
- **Error (`تعذّر إتمام الطلب`)** — accessible `role="alert"` banner preserving user selection so they can retry if still open.
- **Success (`تم تأكيد طلبك بنجاح`)** — confirmation state after verified server response only.
- **Disabled / Closed (`مغلق`)** — distinct visual state and `aria-disabled` / `disabled` with clear reason (`يفتح عند...` or `أُغلق الساعة 10:50 صباحاً`).

## Keyboard, Focus, and Contrast

- Preserve logical DOM/tab order matching RTL visual flow.
- Every button, link, meal card action, and input must have a visible `:focus-visible` indicator.
- Maintain WCAG AA contrast (`>= 4.5:1` for normal text, `>= 3:1` for large text and UI controls/borders).
- Modals/drawers must support `Escape` dismissal, return focus to the trigger on close, and prevent background scroll.

## Design Tokens

Keep a single three-layer token source (`Primitive -> Semantic -> Component`) in CSS custom properties before writing component-specific `.razor.css` rules. Reuse existing UI components rather than duplicating markup.
