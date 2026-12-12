using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Settings' Theme and Accent colour, applied to the Avalonia app (#250) - the
/// WPF app's ApplyTheme and AccentTheme. Unlike WPF, Avalonia repaints a
/// change of theme straight away, so neither needs a restart.
/// </summary>
public static class ThemeSetup
{
    public static void Apply(Application app, AppSettings settings)
    {
        app.RequestedThemeVariant = settings.Theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.System => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
        ApplyAccent(app, settings.AccentColor);
    }

    private static readonly Color DefaultAccent = Color.Parse("#FF3B82F6");
    private static readonly Color DefaultAccentFill = Color.Parse("#FF2563EB");
    private static readonly Color DefaultAccentFillHover = Color.Parse("#FF1D4ED8");
    private static readonly Color DefaultAccentFillPressed = Color.Parse("#FF1E40AF");
    private static readonly Color DefaultDarkLink = Color.Parse("#FF6CA8FF");
    private static readonly Color DefaultLightLink = Color.Parse("#FF1D4ED8");
    private static readonly Color DarkSurface = Color.Parse("#FF171B23");
    private static readonly Color DarkSurfaceAlt = Color.Parse("#FF1E2430");
    private static readonly Color DarkRaisedSurface = Color.Parse("#FF262E3C");
    private static readonly Color LightSurface = Color.Parse("#FFFFFFFF");
    private static readonly Color LightSurfaceAlt = Color.Parse("#FFEEF1F5");
    private static readonly Color LightRaisedSurface = Color.Parse("#FFE3E7ED");
    private const double SubtleTintOpacity = 0.16;
    private static Color? _lastAccent;
    private static Application? _themeWatchedApp;

    /// <summary>Minimum WCAG 2.1 AA contrast ratio for normal text on a filled accent control or raised surface.</summary>
    public const double MinimumTextContrast = 4.5;

    /// <summary>The accent, its low-strength tint, AA-accessible fill and link brushes, and white text that reads on the fill.</summary>
    public static void ApplyAccent(Application app, string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex, out var color))
        {
            return;
        }

        _lastAccent = color;
        EnsureThemeWatcher(app);

        var isDefault = Color.FromArgb(255, color.R, color.G, color.B) == DefaultAccent;
        var fill = EnsureFillContrast(color);
        var hoverFill = isDefault ? DefaultAccentFillHover : Mix(fill, Colors.Black, 0.14);
        var pressedFill = isDefault ? DefaultAccentFillPressed : Mix(hoverFill, Colors.Black, 0.12);

        app.Resources["AccentBrush"] = new SolidColorBrush(color);
        app.Resources["AccentSubtleBrush"] = new SolidColorBrush(color, SubtleTintOpacity);
        app.Resources["AccentFillBrush"] = new SolidColorBrush(fill);
        app.Resources["AccentFillHoverBrush"] = new SolidColorBrush(hoverFill);
        app.Resources["AccentFillPressedBrush"] = new SolidColorBrush(pressedFill);
        app.Resources["AccentForegroundBrush"] = new SolidColorBrush(Colors.White);
        ApplyLinkBrush(app, color);

        // Fluent's own controls draw focus, ticks and selection in SystemAccentColor
        // and its lighter and darker steps; without these they'd use the OS's accent.
        app.Resources["SystemAccentColor"] = color;
        for (var step = 1; step <= 3; step++)
        {
            app.Resources[$"SystemAccentColorLight{step}"] = Mix(color, Colors.White, 0.15 * step);
            app.Resources[$"SystemAccentColorDark{step}"] = Mix(color, Colors.Black, 0.15 * step);
        }
    }

    private static void EnsureThemeWatcher(Application app)
    {
        if (ReferenceEquals(_themeWatchedApp, app))
        {
            return;
        }

        _themeWatchedApp = app;
        app.ActualThemeVariantChanged += (_, _) =>
        {
            if (_lastAccent is { } accent)
            {
                ApplyLinkBrush(app, accent);
            }
        };
    }

    private static void ApplyLinkBrush(Application app, Color accent)
    {
        var isLight = Effective(app) == AppTheme.Light;
        app.Resources["LinkBrush"] = new SolidColorBrush(EnsureLinkContrast(accent, isLight));
    }

    /// <summary>
    /// Returns a link/accent-text colour derived from <paramref name="accent"/> that meets at least
    /// <paramref name="minimumContrast"/> on every neutral and accent-tinted surface in the active
    /// theme, preserving the curated tokens (#6CA8FF dark, #1D4ED8 light) for the default blue accent (#666).
    /// </summary>
    public static Color EnsureLinkContrast(Color accent, bool isLight, double minimumContrast = MinimumTextContrast)
    {
        var opaque = Color.FromArgb(255, accent.R, accent.G, accent.B);
        var surfaces = isLight
            ? new[]
            {
                LightSurface,
                LightSurfaceAlt,
                LightRaisedSurface,
                Mix(LightSurface, opaque, SubtleTintOpacity),
                Mix(LightSurfaceAlt, opaque, SubtleTintOpacity),
                Mix(LightRaisedSurface, opaque, SubtleTintOpacity),
            }
            : new[]
            {
                DarkSurface,
                DarkSurfaceAlt,
                DarkRaisedSurface,
                Mix(DarkSurface, opaque, SubtleTintOpacity),
                Mix(DarkSurfaceAlt, opaque, SubtleTintOpacity),
                Mix(DarkRaisedSurface, opaque, SubtleTintOpacity),
            };

        static double WorstContrast(Color foreground, Color[] backgrounds)
        {
            var worst = double.MaxValue;
            foreach (var bg in backgrounds)
            {
                var ratio = ContrastRatio(foreground, bg);
                if (ratio < worst)
                {
                    worst = ratio;
                }
            }

            return worst;
        }

        if (opaque == DefaultAccent)
        {
            var curated = isLight ? DefaultLightLink : DefaultDarkLink;
            if (WorstContrast(curated, surfaces) >= minimumContrast)
            {
                return curated;
            }
        }

        if (WorstContrast(opaque, surfaces) >= minimumContrast)
        {
            return opaque;
        }

        var target = minimumContrast + 0.05;
        var towards = isLight ? Colors.Black : Colors.White;
        var low = 0.0;
        var high = 1.0;
        var best = towards;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) * 0.5;
            var candidate = Mix(opaque, towards, mid);
            if (WorstContrast(candidate, surfaces) >= target)
            {
                best = candidate;
                high = mid;
            }
            else
            {
                low = mid;
            }
        }

        return best;
    }

    /// <summary>
    /// Returns a filled-control colour derived from <paramref name="accent"/> that meets at least
    /// <paramref name="minimumContrast"/> against white text, preserving the default palette's
    /// curated fill token (#2563EB) for the default blue accent (#666).
    /// </summary>
    public static Color EnsureFillContrast(Color accent, double minimumContrast = MinimumTextContrast)
    {
        var opaque = Color.FromArgb(255, accent.R, accent.G, accent.B);
        if (opaque == DefaultAccent && minimumContrast <= ContrastRatio(Colors.White, DefaultAccentFill))
        {
            return DefaultAccentFill;
        }

        if (ContrastRatio(Colors.White, opaque) >= minimumContrast)
        {
            return opaque;
        }

        // Binary-search a luminance scale toward black to find the lightest shade that passes AA.
        var target = minimumContrast + 0.05;
        var low = 0.0;
        var high = 1.0;
        var best = Colors.Black;
        for (var i = 0; i < 20; i++)
        {
            var mid = (low + high) * 0.5;
            var candidate = ScaleRgb(opaque, mid);
            if (ContrastRatio(Colors.White, candidate) >= target)
            {
                best = candidate;
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return best;
    }

    /// <summary>WCAG 2.1 contrast ratio between two opaque colours (1.0 to 21.0).</summary>
    public static double ContrastRatio(Color first, Color second)
    {
        var l1 = RelativeLuminance(first);
        var l2 = RelativeLuminance(second);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>WCAG 2.1 relative luminance for an sRGB colour.</summary>
    public static double RelativeLuminance(Color color)
    {
        static double Linearise(byte channel)
        {
            var s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearise(color.R))
             + (0.7152 * Linearise(color.G))
             + (0.0722 * Linearise(color.B));
    }

    private static Color ScaleRgb(Color color, double factor) => Color.FromArgb(
        255,
        (byte)Math.Floor(color.R * factor),
        (byte)Math.Floor(color.G * factor),
        (byte)Math.Floor(color.B * factor));

    private static Color Mix(Color from, Color to, double amount) => Color.FromArgb(
        from.A,
        (byte)Math.Round(from.R + ((to.R - from.R) * amount)),
        (byte)Math.Round(from.G + ((to.G - from.G) * amount)),
        (byte)Math.Round(from.B + ((to.B - from.B) * amount)));

    /// <summary>The theme in effect: Dark or Light, with Match the system resolved.</summary>
    public static AppTheme Effective(Application? app)
        => app?.ActualThemeVariant == ThemeVariant.Light ? AppTheme.Light : AppTheme.Dark;
}
