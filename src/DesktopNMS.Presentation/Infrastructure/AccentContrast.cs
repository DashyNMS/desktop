using System;
using System.Collections.Generic;
using System.Globalization;

namespace DesktopNMS.Infrastructure;

/// <summary>A curated accent colour choice shown as a swatch in Settings → Theme (#681).</summary>
public sealed record AccentSwatchOption(string Name, string Hex);

/// <summary>
/// WCAG 2.1 contrast helpers for Settings' accent colour picker (#681),
/// mirroring <c>ThemeSetup.EnsureFillContrast</c> without depending on Avalonia
/// so Presentation view models and tests can compute guaranteed AA button fills.
/// </summary>
public static class AccentContrast
{
    public const double MinimumAaContrast = 4.5;
    public const double MinimumAaaContrast = 7.0;

    private const string DefaultAccentHex = "#3B82F6";
    private const string DefaultAccentFillHex = "#2563EB";

    /// <summary>Curated accent swatches covering cool, warm and neutral palettes.</summary>
    public static IReadOnlyList<AccentSwatchOption> Swatches { get; } = new AccentSwatchOption[]
    {
        new("Blue (Default)", "#3B82F6"),
        new("Indigo", "#6366F1"),
        new("Violet", "#8B5CF6"),
        new("Teal", "#14B8A6"),
        new("Emerald", "#10B981"),
        new("Amber", "#F59E0B"),
        new("Rose", "#F43F5E"),
        new("Slate", "#64748B"),
    };

    /// <summary>
    /// Returns a filled-button colour derived from <paramref name="hex"/> whose
    /// contrast against white text is at least <paramref name="minimumContrast"/>.
    /// </summary>
    public static string EnsureButtonFillHex(string? hex, double minimumContrast = MinimumAaContrast)
    {
        if (!TryParseRgb(hex, out var r, out var g, out var b))
        {
            return DefaultAccentFillHex;
        }

        var canonical = FormatHex(r, g, b);
        if (string.Equals(canonical, DefaultAccentHex, StringComparison.OrdinalIgnoreCase)
            && minimumContrast <= ContrastRatioWithWhite(0x25, 0x63, 0xEB))
        {
            return DefaultAccentFillHex;
        }

        if (ContrastRatioWithWhite(r, g, b) >= minimumContrast)
        {
            return canonical;
        }

        var target = minimumContrast + 0.05;
        var low = 0.0;
        var high = 1.0;
        byte bestR = 0, bestG = 0, bestB = 0;

        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) * 0.5;
            var cr = (byte)Math.Floor(r * mid);
            var cg = (byte)Math.Floor(g * mid);
            var cb = (byte)Math.Floor(b * mid);

            if (ContrastRatioWithWhite(cr, cg, cb) >= target)
            {
                bestR = cr;
                bestG = cg;
                bestB = cb;
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return FormatHex(bestR, bestG, bestB);
    }

    /// <summary>WCAG 2.1 contrast ratio of white text (#FFFFFF) on <paramref name="hex"/>.</summary>
    public static double ContrastRatioWithWhite(string? hex) =>
        TryParseRgb(hex, out var r, out var g, out var b)
            ? ContrastRatioWithWhite(r, g, b)
            : ContrastRatioWithWhite(0x25, 0x63, 0xEB);

    public static double ContrastRatioWithWhite(byte r, byte g, byte b)
    {
        var lum = RelativeLuminance(r, g, b);
        return (1.0 + 0.05) / (lum + 0.05);
    }

    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linearise(byte channel)
        {
            var s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearise(r))
             + (0.7152 * Linearise(g))
             + (0.0722 * Linearise(b));
    }

    public static bool TryParseRgb(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var s = hex.Trim().TrimStart('#');
        if (s.Length == 8)
        {
            s = s[2..];
        }

        if (s.Length != 6)
        {
            return false;
        }

        return byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static string FormatHex(byte r, byte g, byte b) =>
        string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
}
