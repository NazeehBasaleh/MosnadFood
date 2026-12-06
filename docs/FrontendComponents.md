# Mosnad Food — Frontend Shared UI Components (FE-02 / FE-02.1)

## 1. Folder Structure & Namespaces

All reusable native Razor primitives live under `MosnadFood.Web/Components/UI/` and are globally imported in `Components/_Imports.razor`:

| Folder | Namespace | Components / Types |
| :--- | :--- | :--- |
| `Core/` | `MosnadFood.Web.Components.UI.Core` | `UiEnums.cs` (`ButtonVariant`, `ComponentSize`, `BadgeVariant`, `AlertVariant`, `SkeletonVariant`, `FieldOrientation`, `SeparatorOrientation`, internal `ComponentCss`), `FieldControlBase<TValue>` |
| `Actions/` | `MosnadFood.Web.Components.UI.Actions` | `Button`, `IconButton` |
| `Forms/` | `MosnadFood.Web.Components.UI.Forms` | `FormField`, `Input`, `PasswordInput`, `Textarea`, `Select<TValue>`, `Checkbox` |
| `DataDisplay/` | `MosnadFood.Web.Components.UI.DataDisplay` | `Card`, `Badge`, `Separator` |
| `Feedback/` | `MosnadFood.Web.Components.UI.Feedback` | `Alert`, `Spinner`, `Skeleton`, `EmptyState` |

---

## 2. Naming & Styling Conventions

- **Component Names:** Native PascalCase Blazor names (`Button`, `Input`, `Textarea`, `FormField`, `Separator`, etc.) inside domain-neutral `UI/` folders to stay concise in Razor markup.
- **Design System Binding:** Every component binds exclusively to `.mf-*` classes and `--mf-*` semantic CSS variables from `wwwroot/css/design-system/` (`_primitives.scss`, `_dimensions.scss`, `_tokens.scss`, `_typography.scss`, `_mixins.scss`, `_components.scss`), supporting Arabic RTL (`dir="rtl"`, logical CSS properties) and Light/Dark themes (`.mf-dark` / `[data-theme="dark"]`).
- **Layout Overrides:** Callers pass `Class` (or `class`) strictly for layout/spacing (`mt-2`, `w-100`), never overriding base component colors or fonts. Reserve class conflicts safely via `ComponentCss.WithoutClassAndReserved(...)`.

---

## 3. Composition, Validation & Accessibility Rules

- **DRY Form Infrastructure:** `Input`, `PasswordInput`, `Textarea`, `Select<TValue>`, and `Checkbox` inherit `FieldControlBase<TValue>`, sharing deterministic IDs, `<label for>`, `Hint`/`ErrorMessage` IDs, `EditContext` subscription/notification, `aria-invalid`, `aria-describedby`, and `data-invalid` / `data-disabled` attributes.
- **Composable Grouping:** Use `FormField` (`Vertical` or `Horizontal` orientation) when composing custom or third-party controls with consistent labels, hints, and `EditContext` (`For`) validation messages.
- **Composed Loading States:** `Button` delegates loading indicators cleanly by composing `<Spinner Size="ComponentSize.Sm" DataIcon="inline-start" />` alongside `Disabled="true"`.
- **Mandatory Accessibility:** `IconButton` requires `AriaLabel`; `Alert` selects `role="alert"` (`assertive`) vs `role="status"` (`polite`); `Spinner` exposes `role="status"`; `Separator` exposes `role="separator"` (or `none` when decorative).
- **Development Showcase:** Visual component verification is isolated to `/dev/components` (`ComponentsShowcase.razor`) guarded by `IWebHostEnvironment.IsDevelopment()`.
