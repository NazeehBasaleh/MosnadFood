namespace MasnadFood.Api.Infrastructure.Documents.DesignSystem;

/// <summary>
/// A4 portrait page geometry and spacing tokens translated from CSS pixels in
/// <c>_dimensions.scss</c> into PDF typographic points using the standard 0.75 pt/px factor (72pt / 96px).
/// </summary>
public static class PdfLayoutTokens
{
    public const float PxToPt = 0.75f;

    // ISO A4 Portrait (595.28pt x 841.89pt)
    public const float PageWidth = 595.28f;
    public const float PageHeight = 841.89f;

    // Print-safe margins (36pt horizontal, generous 51pt bottom margin for 15pt gap above footer)
    public const float MarginH = 48f * PxToPt;      // 36pt
    public const float MarginTop = 40f * PxToPt;    // 30pt
    public const float MarginBottom = 68f * PxToPt; // 51pt
    public const float FooterDividerBottomOffset = 36f; // Footer rule baseline 36pt from page bottom
    public const float ContentWidth = PageWidth - (MarginH * 2f); // 523.28pt

    // Converted Spacing Scale (p.$num-1..p.$num-11 -> pt)
    public const float Space3 = 4f * PxToPt;        // 3pt
    public const float Space6 = 8f * PxToPt;        // 6pt
    public const float Space9 = 12f * PxToPt;       // 9pt
    public const float Space12 = 16f * PxToPt;      // 12pt
    public const float Space15 = 20f * PxToPt;      // 15pt
    public const float Space18 = 24f * PxToPt;      // 18pt
    public const float Space24 = 32f * PxToPt;      // 24pt

    // Radii & Stroke Widths (d.$radius-8/12 & d.$border-width-thin/thick)
    public const float RadiusSm = 8f * PxToPt;      // 6pt
    public const float RadiusMd = 12f * PxToPt;     // 9pt
    public const float BorderThin = 1f * PxToPt;    // 0.75pt
    public const float BorderHairline = 0.55f;      // Subtle print separator
    public const float AccentBarThickness = 2.25f;  // Subtle brand strip
}
