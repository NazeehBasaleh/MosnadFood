# Mosnad Food — Corporate PDF Design System (`API-11.1`)

## 1. Authoritative Design System Inspection

All files inside `MosnadFood.Web/wwwroot/css/design-system/` were recursively inspected and resolved before building the PDF design system:
- [\_primitives.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_primitives.scss): Raw spacing numbers (`$num-0`..`$num-11`), Mosnad Brand Magenta (`$brand-600: #E71467`, `$brand-500: #EC136E`), Gray neutral scale (`$gray-0: #FFFFFF`, `$gray-50: #F9FAFB`, `$gray-200: #EAECF0`, `$gray-300: #D0D5DD`, `$gray-500: #667085`, `$gray-600: #475467`, `$gray-900: #101828`), and semantic statuses.
- [\_dimensions.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_dimensions.scss): Border widths, spacing tokens (`$space-0`..`$space-64`), radii (`$radius-8/12/16/24`), layout dimensions, shadows, motion, and z-index.
- [\_tokens.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_tokens.scss): Semantic CSS custom properties (`--mf-*`) and dark-mode overrides.
- [\_typography.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_typography.scss): Unified `--mf-font-sans` (`'Readex Pro'`), type scale (`--mf-text-base: 0.9375rem`), line heights (`1.6`), weights (`300..700`), and `tabular-nums`.
- [\_mixins.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_mixins.scss), [\_components.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/_components.scss), [mosnadfood.scss](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/mosnadfood.scss), and [mosnadfood.css](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MosnadFood.Web/wwwroot/css/design-system/mosnadfood.css).

## 2. Website Brand & Asset Verification (`https://mosnad.net/`)

- Live inspection of `https://mosnad.net/` (`HTTP 200`, `app-BFzIXDzV.css`) confirmed:
  - Accent/primary magenta (`#EC136E`), clean canvas (`#F9FAFB`), dark navy logo wordmark, and `'Readex Pro'` Arabic+Latin font family.
  - Official high-resolution corporate logo retrieved directly from `https://mosnad.net/images/mosnad-logo.png` (`753 x 331 px`, preserved aspect ratio `2.2749:1`) and embedded in `MasnadFood.Api/Infrastructure/Documents/Assets/mosnad-logo.png`.
  - Workspace `MosnadFood.Web/wwwroot/favicon.png` was identified as the default Blazor icon and excluded.
- No separate vector SVG version of the corporate logo was present in the repository or public HTML asset list; raster `mosnad-logo.png` (`753 x 331 px`) renders above 750 effective DPI when scaled into `30pt`-high (`~68pt`-wide) PDF headers using Mitchell cubic resampling.

## 3. Token Mapping & Layout System

Full mapping is recorded in [design-token-mapping.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/artifacts/pdf-review/design-token-mapping.md) and implemented in C# without adding any project reference to `MosnadFood.Web`:
- [PdfDesignTokens.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/DesignSystem/PdfDesignTokens.cs): Exact hex colors (`#E71467`, `#EC136E`, `#FFF0F6`, `#FFC2DA`, `#101828`, `#475467`, `#667085`, `#FFFFFF`, `#F9FAFB`, `#EAECF0`, `#D0D5DD`), deriving `TableHeaderBg = #101828` from semantic `--mf-secondary` + `--mf-text-on-dark` (`#FFFFFF`) for crisp grayscale print contrast.
- [PdfLayoutTokens.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/DesignSystem/PdfLayoutTokens.cs): ISO A4 portrait (`595.28 x 841.89 pt`), print-safe `36pt` (`0.5 in`) horizontal margins, and systematic `0.75 pt/px` conversion from CSS spacing/radius tokens.
- [PdfTypography.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/DesignSystem/PdfTypography.cs) & [EmbeddedArabicFontProvider.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/EmbeddedArabicFontProvider.cs): Embedded SIL OFL 1.1 **Readex Pro** weights (`400 Regular`, `500 Medium`, `600 SemiBold`, `700 Bold`) with UAX #9 BiDi and HarfBuzz Arabic glyph shaping.
- [PdfBrandAssets.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/DesignSystem/PdfBrandAssets.cs): Embedded lazy-loaded official logo asset.

## 4. Reusable Corporate PDF Components

Inside `MasnadFood.Api/Infrastructure/Documents/Components/`:
1. [BrandedHeader.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/Components/BrandedHeader.cs): Corporate magenta accent strip, official Mosnad logo, document date & reference, Arabic heading («طلب تجهيز وجبات الغداء» + «كشف الأصناف والكميات المطلوبة للتجهيز والتسليم.»), and continuation-page strips with mini logo.
2. [DocumentInformation.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/Components/DocumentInformation.cs): Two-column RTL card displaying **اسم المطعم**, **تاريخ الطلب**, **الرقم المرجعي**, **عدد الطلبات المؤكدة**, and **عدد الأصناف** (never mixing heterogeneous unit quantities).
3. [PdfDataTable.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/Components/PdfDataTable.cs): Reusable 6-column RTL table (`م | الصنف | الوحدة | الكمية | سعر الوحدة | الإجمالي`), clean horizontal hairlines, automatic wrapping measurement, smart decimal formatting without trailing `.00` clutter while keeping exact fractional values, and repeated column headers across page breaks.
4. [FinancialSummary.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/Components/FinancialSummary.cs): Prominent «إجمالي قيمة الوجبات» panel anchored cleanly without page splitting (`#FFF0F6` surface, `#E71467` accent stripe and bold total in `ريال يمني`).
5. [BrandedFooter.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Documents/Components/BrandedFooter.cs): Consistent bottom separator with `mosnad.net`, stable document reference, and RTL pagination (`صفحة X من Y`).

## 5. Historical Regeneration Limitation, Privacy & Sample QA

- **Historical Regeneration**: Because V1 does not store rendered PDF binaries in SQL Server, `GET /api/v1/daily-sessions/{id:int}/export/pdf` regenerates the PDF deterministically from immutable historical snapshots (`DailySession.RestaurantName`, `OrderItem` snapshots). While all business quantities, items, and prices remain immutable, future upgrades to shared PDF layout templates or embedded brand logos alter the visual presentation of re-downloaded documents rather than delivering byte-identical archived bytes.
- **Privacy**: Renderer remains strictly isolated from `DbContext`/`HttpContext`; employee PII, phone numbers, individual budgets, excess shares, collection notes, and `OperationId`s are completely excluded.
- **Sample Artifacts & Visual QA**: Three synthetic samples and all rendered `200 DPI` PNG previews reside in `artifacts/pdf-review/`:
  - `artifacts/pdf-review/01-standard-order.pdf` -> `previews/01-standard-order-page-1.png` (1 page)
  - `artifacts/pdf-review/02-complex-arabic-order.pdf` -> `previews/02-complex-arabic-order-page-1.png` (1 page; mixed Arabic/English wrapping, large quantities, fractional values)
  - `artifacts/pdf-review/03-multipage-order.pdf` -> `previews/03-multipage-order-page-1..3.png` (3 pages; verified logo quality, Readex Pro weights, RTL alignment, repeated headers, no clipped cells, and continuation header spacing).
