using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for the Devices screen tokens, contrast rules, compact
/// filter tabs and Add device progressive disclosure added in #667.
/// </summary>
public sealed class DevicesViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void State_tag_foregrounds_meet_wcag_aa_on_soft_tints_in_both_themes(string themeName)
    {
        var palette = LoadPalette();
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        Assert.True(palette.TryGetResource("BackgroundBrush", variant, out var bgObj));
        Assert.True(palette.TryGetResource("DataGridRowSelectedBackgroundBrush", variant, out var selObj));
        var rowBg = Assert.IsType<SolidColorBrush>(bgObj).Color;
        var selectedBg = Assert.IsType<SolidColorBrush>(selObj).Color;

        var pairs = new[]
        {
            ("OkTagForegroundBrush", "OkSoftBrush"),
            ("CriticalTagForegroundBrush", "CriticalSoftBrush"),
            ("MaintenanceTagForegroundBrush", "MaintenanceSoftBrush"),
        };

        foreach (var (fgKey, softKey) in pairs)
        {
            Assert.True(palette.TryGetResource(fgKey, variant, out var fgObj));
            Assert.True(palette.TryGetResource(softKey, variant, out var softObj));
            var fg = Assert.IsType<SolidColorBrush>(fgObj).Color;
            var soft = Assert.IsType<SolidColorBrush>(softObj).Color;

            foreach (var baseBg in new[] { rowBg, selectedBg })
            {
                var composite = CompositeOver(soft, baseBg);
                var ratio = ThemeSetup.ContrastRatio(fg, composite);
                Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
                    $"Expected {themeName} {fgKey} ({fg}) on {softKey} over {baseBg} ({composite}) to be >= 4.5:1, got {ratio:F2}:1.");
            }

            // Also verify selected rows tinted with AccentSubtleBrush (16% custom accent over rowBg) across edge accents.
            foreach (var accentHex in new[] { "#FF3B82F6", "#FF000000", "#FFFFFFFF", "#FFFACC15", "#FFDA3633" })
            {
                var accent = Color.Parse(accentHex);
                var subtleAccent = Color.FromArgb((byte)Math.Round(255 * 0.16), accent.R, accent.G, accent.B);
                var selectedRowBg = CompositeOver(subtleAccent, rowBg);
                var composite = CompositeOver(soft, selectedRowBg);
                var ratio = ThemeSetup.ContrastRatio(fg, composite);
                Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
                    $"Expected {themeName} {fgKey} ({fg}) on {softKey} over selected row with accent {accentHex} ({composite}) to be >= 4.5:1, got {ratio:F2}:1.");
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Selected_row_primary_text_meets_wcag_aa_in_both_themes(string themeName)
    {
        var palette = LoadPalette();
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        Assert.True(palette.TryGetResource("TextPrimaryBrush", variant, out var fgObj));
        Assert.True(palette.TryGetResource("DataGridRowSelectedBackgroundBrush", variant, out var bgObj));

        var fg = Assert.IsType<SolidColorBrush>(fgObj).Color;
        var bg = Assert.IsType<SolidColorBrush>(bgObj).Color;
        var ratio = ThemeSetup.ContrastRatio(fg, bg);

        Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
            $"Expected {themeName} TextPrimaryBrush ({fg}) on selected row ({bg}) to be >= 4.5:1, got {ratio:F2}:1.");
    }

    [AvaloniaFact]
    public void Compact_filter_tabs_use_13px_font_instead_of_24px_default()
    {
        var tabItem = new TabItem { Header = "Type" };
        var tabs = new TabControl { Classes = { "compactTabs" } };
        tabs.Items.Add(tabItem);

        var window = new Window { Content = tabs };
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["BodyFont"] = FontFamily.Default;
        window.Resources["DisplayFont"] = FontFamily.Default;
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Styles.Add(LoadStyles());
        window.Show();
        try
        {
            Assert.Equal(13.0, tabItem.FontSize);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DeviceAddOptionsView_keeps_advanced_options_collapsed_by_default()
    {
        var view = new DeviceAddOptionsView();
        var window = new Window { Content = view };
        window.Resources.MergedDictionaries.Add(LoadPalette());
        window.Resources["BodyFont"] = FontFamily.Default;
        window.Resources["DisplayFont"] = FontFamily.Default;
        window.Resources["MonoFont"] = FontFamily.Default;
        window.Styles.Add(LoadStyles());
        window.Show();
        try
        {
            var expander = view.FindControl<Expander>("AdvancedExpander");
            Assert.NotNull(expander);
            Assert.False(expander.IsExpanded);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(DeviceState.Up)]
    [InlineData(DeviceState.Down)]
    [InlineData(DeviceState.Maintenance)]
    [InlineData(DeviceState.Disabled)]
    [InlineData(DeviceState.Ignored)]
    public void DeviceStateToIcon_returns_a_symbol_for_every_state(DeviceState state)
    {
        var symbol = Converters.DeviceStateToIcon.Convert(
            state, typeof(FluentIcons.Common.Symbol), null, System.Globalization.CultureInfo.InvariantCulture);

        Assert.IsType<FluentIcons.Common.Symbol>(symbol);
    }

    private static Color CompositeOver(Color overlay, Color background)
    {
        var alpha = overlay.A / 255.0;
        var r = (byte)Math.Round((overlay.R * alpha) + (background.R * (1 - alpha)));
        var g = (byte)Math.Round((overlay.G * alpha) + (background.G * (1 - alpha)));
        var b = (byte)Math.Round((overlay.B * alpha) + (background.B * (1 - alpha)));
        return Color.FromArgb(255, r, g, b);
    }
}
