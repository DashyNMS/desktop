using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #671: Alerts full-contrast severity chips, segmented
/// view toggle, WCAG AA severity pills, middle-ellipsis hostnames, draft-backed
/// filter dialog and accessible names on every interactive control.
/// </summary>
public sealed class AlertsViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = 1280,
            Height = 800,
            RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            Content = content,
        };
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return window;
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Warning_and_critical_severity_pills_meet_wcag_aa_in_both_themes(string themeName)
    {
        var palette = LoadPalette();
        var variant = themeName == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;

        Assert.True(palette.TryGetResource("BackgroundBrush", variant, out var bgObj));
        Assert.True(palette.TryGetResource("SurfaceBrush", variant, out var surfaceObj));
        var rowBg = Assert.IsType<SolidColorBrush>(bgObj).Color;
        var surfaceBg = Assert.IsType<SolidColorBrush>(surfaceObj).Color;

        var pairs = new[]
        {
            ("CriticalTagForegroundBrush", "CriticalSoftBrush"),
            ("WarningTagForegroundBrush", "WarningSoftBrush"),
        };

        foreach (var (fgKey, softKey) in pairs)
        {
            Assert.True(palette.TryGetResource(fgKey, variant, out var fgObj));
            Assert.True(palette.TryGetResource(softKey, variant, out var softObj));
            var fg = Assert.IsType<SolidColorBrush>(fgObj).Color;
            var soft = Assert.IsType<SolidColorBrush>(softObj).Color;

            foreach (var baseBg in new[] { rowBg, surfaceBg })
            {
                var composite = CompositeOver(soft, baseBg);
                var ratio = ThemeSetup.ContrastRatio(fg, composite);
                Assert.True(ratio >= ThemeSetup.MinimumTextContrast,
                    $"Expected {themeName} {fgKey} ({fg}) on {softKey} over {baseBg} ({composite}) to be >= 4.5:1, got {ratio:F2}:1.");
            }
        }
    }

    [AvaloniaFact]
    public void Unchecked_severity_filter_chips_stay_at_full_opacity()
    {
        var chip = new ToggleButton
        {
            Classes = { "statusFilter" },
            IsChecked = false,
            Content = "Warning",
        };
        var window = HostWithTheme(chip);
        window.Show();
        try
        {
            Assert.Equal(1.0, chip.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AlertsView_interactive_controls_have_accessible_names_and_no_sub_12px_text()
    {
        var view = new AlertsView();
        var window = HostWithTheme(view);
        window.Show();
        try
        {
            // No ToggleButton in AlertsView uses the legacy dimmed countBadge style.
            var legacyDimmed = view.GetVisualDescendants()
                .OfType<ToggleButton>()
                .Where(tb => tb.Classes.Contains("countBadge"))
                .ToList();
            Assert.Empty(legacyDimmed);

            // Every TextBox and Button/ToggleButton/CheckBox/RadioButton must have visible text or AutomationProperties.Name.
            foreach (var box in view.GetVisualDescendants().OfType<TextBox>())
            {
                var name = AutomationProperties.GetName(box);
                Assert.False(string.IsNullOrWhiteSpace(name), $"Unnamed TextBox (PlaceholderText='{box.PlaceholderText}') in AlertsView.");
            }

            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                if (button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed {button.GetType().Name} (Name='{button.Name}', Classes='{string.Join(",", button.Classes)}') in AlertsView.");
            }

            foreach (var toggle in view.GetVisualDescendants().OfType<ToggleButton>())
            {
                var autoName = AutomationProperties.GetName(toggle);
                var hasText = toggle.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || toggle.GetVisualDescendants().OfType<TextBlock>().Any(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed ToggleButton (Name='{toggle.Name}') in AlertsView.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void AlertsView_and_AlertFiltersWindow_xaml_contain_no_text_below_12px()
    {
        var viewsDir = FindViewsFolder();
        foreach (var file in new[] { "AlertsView.axaml", "AlertFiltersWindow.axaml" })
        {
            var doc = XDocument.Load(Path.Combine(viewsDir, file));
            var tooSmall = doc.Descendants()
                .Where(e => e.Name.LocalName is "TextBlock" or "TextBox" or "Button" or "ToggleButton" or "RadioButton" or "CheckBox")
                .Where(e => double.TryParse((string?)e.Attribute("FontSize"), out var size) && size < 12)
                .ToList();
            Assert.Empty(tooSmall);
        }
    }

    [AvaloniaFact]
    public void MiddleEllipsisTextBlock_truncates_middle_when_narrow_and_preserves_accessible_name()
    {
        const string fqdn = "dc1-core-aggregation-switch-04.prod.example.net";
        var control = new MiddleEllipsisTextBlock
        {
            FullText = fqdn,
            FontSize = 13,
            Width = 140,
        };

        var window = HostWithTheme(control);
        window.Show();
        try
        {
            Assert.Equal(fqdn, AutomationProperties.GetName(control));
            Assert.NotNull(control.Text);
            Assert.Contains("…", control.Text);
            Assert.StartsWith("dc1", control.Text);
            Assert.EndsWith("net", control.Text);
            Assert.True(control.Text.Length < fqdn.Length);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void MiddleEllipsis_FormatMiddleEllipsis_keeps_head_and_tail()
    {
        const string fqdn = "access-switch-14.building-b.example.net";
        Assert.Equal(fqdn, MiddleEllipsisTextBlock.FormatMiddleEllipsis(fqdn, fqdn.Length));

        var trimmed = MiddleEllipsisTextBlock.FormatMiddleEllipsis(fqdn, 22);
        Assert.Equal(22, trimmed.Length);
        Assert.Contains("…", trimmed);
        Assert.StartsWith("access-sw", trimmed);
        Assert.EndsWith("example.net"[^9..], trimmed);
    }

    [AvaloniaFact]
    public void AlertFiltersWindow_has_reset_cancel_and_apply_buttons()
    {
        var dialog = new AlertFiltersWindow();
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        dialog.Resources.MergedDictionaries.Add(palette);
        dialog.Styles.Add(LoadStyles());
        dialog.Show();
        try
        {
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Contains(buttons, b => Equals(b.Content, "Reset"));
            Assert.Contains(buttons, b => Equals(b.Content, "Cancel") && b.IsCancel);
            Assert.Contains(buttons, b => b.Classes.Contains("primary") && b.IsDefault);
        }
        finally
        {
            dialog.Close();
        }
    }

    private static Color CompositeOver(Color foreground, Color background)
    {
        var alpha = foreground.A / 255.0;
        var inv = 1.0 - alpha;
        return Color.FromArgb(
            255,
            (byte)Math.Round((foreground.R * alpha) + (background.R * inv)),
            (byte)Math.Round((foreground.G * alpha) + (background.G * inv)),
            (byte)Math.Round((foreground.B * alpha) + (background.B * inv)));
    }

    private static string FindViewsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var views = Path.Combine(dir.FullName, "src", "DesktopNMS.Avalonia", "Views");
            if (Directory.Exists(views))
            {
                return views;
            }
        }

        throw new DirectoryNotFoundException("Could not locate src/DesktopNMS.Avalonia/Views.");
    }
}
