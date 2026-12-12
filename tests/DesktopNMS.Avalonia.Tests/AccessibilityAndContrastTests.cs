using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Verifies the shared contrast tokens, accent fill darkening and dialog chrome
/// rules introduced in #666 so every screen inherits AA contrast and consistent
/// modal behaviour.
/// </summary>
public sealed class AccessibilityAndContrastTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    [Fact]
    public void Default_accent_uses_curated_accessible_fill_token()
    {
        var fill = ThemeSetup.EnsureFillContrast(Color.Parse("#FF3B82F6"));

        Assert.Equal(Color.Parse("#FF2563EB"), fill);
        Assert.True(ThemeSetup.ContrastRatio(Colors.White, fill) >= ThemeSetup.MinimumTextContrast);
    }

    [Theory]
    [InlineData("#FF3B82F6")]
    [InlineData("#FF60A5FA")]
    [InlineData("#FFFACC15")]
    [InlineData("#FF10B981")]
    [InlineData("#FF22D3EE")]
    [InlineData("#FFFF6B6B")]
    [InlineData("#FFFFFFFF")]
    [InlineData("#FF1E3A8A")]
    public void Custom_accent_fill_always_meets_wcag_aa_against_white(string hex)
    {
        var fill = ThemeSetup.EnsureFillContrast(Color.Parse(hex));
        var ratio = ThemeSetup.ContrastRatio(Colors.White, fill);

        Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
            $"Expected white on {fill} (from {hex}) to be at least 4.5:1, got {ratio:F2}:1.");
    }

    [AvaloniaFact]
    public void ApplyAccent_sets_accessible_fill_and_hover_brushes()
    {
        var app = Application.Current!;
        ThemeSetup.ApplyAccent(app, "#FACC15");

        var fill = Assert.IsType<SolidColorBrush>(app.Resources["AccentFillBrush"]).Color;
        var hover = Assert.IsType<SolidColorBrush>(app.Resources["AccentFillHoverBrush"]).Color;
        var fg = Assert.IsType<SolidColorBrush>(app.Resources["AccentForegroundBrush"]).Color;

        Assert.Equal(Colors.White, fg);
        Assert.True(ThemeSetup.ContrastRatio(fg, fill) >= ThemeSetup.MinimumTextContrast);
        Assert.True(ThemeSetup.ContrastRatio(fg, hover) >= ThemeSetup.MinimumTextContrast);

        // Restore default accent so subsequent headless tests see the standard palette.
        ThemeSetup.ApplyAccent(app, "#3B82F6");
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void LinkBrush_meets_wcag_aa_on_every_surface_in_both_themes(string themeName)
    {
        var palette = LoadPalette();
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        Assert.True(palette.TryGetResource("LinkBrush", variant, out var linkObj));
        var link = Assert.IsType<SolidColorBrush>(linkObj).Color;

        foreach (var surfaceKey in new[] { "BackgroundBrush", "SurfaceBrush", "SurfaceAltBrush", "SurfaceHoverBrush" })
        {
            Assert.True(palette.TryGetResource(surfaceKey, variant, out var surfaceObj));
            var surface = Assert.IsType<SolidColorBrush>(surfaceObj).Color;
            var ratio = ThemeSetup.ContrastRatio(link, surface);

            Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
                $"Expected {themeName} LinkBrush ({link}) on {surfaceKey} ({surface}) to be >= 4.5:1, got {ratio:F2}:1.");
        }
    }

    [AvaloniaTheory]
    [InlineData("sm", 420.0)]
    [InlineData("md", 560.0)]
    [InlineData("lg", 760.0)]
    public void Shared_dialog_style_sets_width_and_disables_min_max_buttons(string sizeClass, double expectedWidth)
    {
        var window = new Window { Classes = { "dialog", sizeClass } };
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Styles.Add(LoadStyles());
        window.Show();
        try
        {
            Assert.Equal(expectedWidth, window.Width);
            Assert.False(window.CanMinimize);
            Assert.False(window.CanMaximize);
            Assert.False(window.CanResize);
            Assert.False(window.ShowInTaskbar);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData("#FF3B82F6", false)]
    [InlineData("#FF3B82F6", true)]
    [InlineData("#FF10B981", false)]
    [InlineData("#FF10B981", true)]
    [InlineData("#FFFACC15", false)]
    [InlineData("#FFFACC15", true)]
    [InlineData("#FF1E3A8A", false)]
    [InlineData("#FF1E3A8A", true)]
    public void Custom_accent_link_always_meets_wcag_aa_on_raised_surfaces(string hex, bool isLight)
    {
        var link = ThemeSetup.EnsureLinkContrast(Color.Parse(hex), isLight);
        var raisedSurface = isLight ? Color.Parse("#FFE3E7ED") : Color.Parse("#FF262E3C");
        var ratio = ThemeSetup.ContrastRatio(link, raisedSurface);

        Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
            $"Expected {(isLight ? "light" : "dark")} link {link} (from {hex}) on {raisedSurface} to be >= 4.5:1, got {ratio:F2}:1.");
    }

    [AvaloniaTheory]
    [InlineData(AlertSeverity.Critical)]
    [InlineData(AlertSeverity.Warning)]
    [InlineData(AlertSeverity.Ok)]
    [InlineData(AlertSeverity.Unknown)]
    public void Severity_pill_foreground_always_meets_wcag_aa(AlertSeverity severity)
    {
        var bg = Assert.IsAssignableFrom<ISolidColorBrush>(
            Converters.SeverityToBrush.Convert(severity, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)).Color;
        var fg = Assert.IsAssignableFrom<ISolidColorBrush>(
            Converters.SeverityToForegroundBrush.Convert(severity, typeof(IBrush), null, System.Globalization.CultureInfo.InvariantCulture)).Color;
        var ratio = ThemeSetup.ContrastRatio(fg, bg);

        Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
            $"Expected {severity} pill foreground {fg} on {bg} to be >= 4.5:1, got {ratio:F2}:1.");
    }
}
