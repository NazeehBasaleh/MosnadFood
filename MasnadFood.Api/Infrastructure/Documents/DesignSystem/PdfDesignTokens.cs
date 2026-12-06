using SkiaSharp;

namespace MasnadFood.Api.Infrastructure.Documents.DesignSystem;

/// <summary>
/// Corporate PDF color tokens derived directly from the authoritative Mosnad Food web design system
/// (<c>MosnadFood.Web/wwwroot/css/design-system/_primitives.scss</c> &amp; <c>_tokens.scss</c>).
/// </summary>
public static class PdfDesignTokens
{
    public const string WebsiteDomain = "mosnad.net";

    // Brand Primary & Accent (p.$brand-600, p.$brand-500, p.$brand-50, p.$brand-200)
    public static readonly SKColor BrandPrimary = SKColor.Parse("#E71467");     // --mf-primary
    public static readonly SKColor BrandPrimaryHover = SKColor.Parse("#C20E55"); // --mf-primary-hover
    public static readonly SKColor BrandAccent = SKColor.Parse("#EC136E");      // --mf-accent / --mf-link
    public static readonly SKColor BrandTintBg = SKColor.Parse("#FFF0F6");      // --mf-primary-50
    public static readonly SKColor BrandTintBorder = SKColor.Parse("#FFC2DA");  // --mf-primary-200 / --mf-border-brand-subtle

    // Secondary Corporate Anchor (p.$gray-900 / --mf-secondary)
    public static readonly SKColor BrandSecondary = SKColor.Parse("#101828");   // --mf-secondary

    // Typography Colors (p.$gray-900, p.$gray-600, p.$gray-500, p.$gray-0)
    public static readonly SKColor TextPrimary = SKColor.Parse("#101828");      // --mf-text-primary
    public static readonly SKColor TextSecondary = SKColor.Parse("#475467");    // --mf-text-secondary
    public static readonly SKColor TextMuted = SKColor.Parse("#667085");        // --mf-text-muted
    public static readonly SKColor TextOnDark = SKColor.Parse("#FFFFFF");       // --mf-text-on-dark

    // Print-Safe Neutral Surfaces (p.$gray-0, p.$gray-25, p.$gray-50, p.$gray-100)
    public static readonly SKColor PageBackground = SKColor.Parse("#FFFFFF");   // --mf-bg-surface
    public static readonly SKColor SurfaceSubtle = SKColor.Parse("#F9FAFB");    // --mf-bg-canvas (document info & zebra rows)
    public static readonly SKColor SurfaceMuted = SKColor.Parse("#F2F4F7");     // --mf-bg-surface-muted

    // Borders & Table Chrome (p.$gray-200, p.$gray-300, --mf-secondary)
    public static readonly SKColor BorderDefault = SKColor.Parse("#EAECF0");    // --mf-border-default
    public static readonly SKColor BorderStrong = SKColor.Parse("#D0D5DD");     // --mf-border-strong
    public static readonly SKColor TableHeaderBg = SKColor.Parse("#101828");    // Derived from --mf-secondary for WCAG AAA grayscale print contrast
}
