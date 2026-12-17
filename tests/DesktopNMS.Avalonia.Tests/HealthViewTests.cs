using System;
using System.IO;
using System.Linq;
using System.Reflection;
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
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #672: Health alerting-first defaults, full-contrast
/// status filter chips, one-click All, Healthy range column, final-size table
/// skeleton, accessible names and >= 12 px typography floor.
/// </summary>
public sealed class HealthViewTests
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
    public void Status_pills_meet_wcag_aa_in_both_themes(string themeName)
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
            ("OkTagForegroundBrush", "OkSoftBrush"),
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
    public void HealthView_interactive_controls_have_accessible_names_and_full_contrast_chips()
    {
        var view = new HealthView();
        var window = HostWithTheme(view);
        window.Show();
        try
        {
            // No ToggleButton in HealthView uses the legacy dimmed countBadge style.
            var legacyDimmed = view.GetVisualDescendants()
                .OfType<ToggleButton>()
                .Where(tb => tb.Classes.Contains("countBadge"))
                .ToList();
            Assert.Empty(legacyDimmed);

            // Every TextBox, Button, ToggleButton and RadioButton has a clear accessible name.
            foreach (var box in view.GetVisualDescendants().OfType<TextBox>())
            {
                var name = AutomationProperties.GetName(box);
                Assert.False(string.IsNullOrWhiteSpace(name), $"Unnamed TextBox (PlaceholderText='{box.PlaceholderText}') in HealthView.");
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
                    $"Unnamed {button.GetType().Name} (Name='{button.Name}') in HealthView.");
            }

            foreach (var toggle in view.GetVisualDescendants().OfType<ToggleButton>())
            {
                var autoName = AutomationProperties.GetName(toggle);
                var hasText = toggle.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || toggle.GetVisualDescendants().OfType<TextBlock>().Any(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed ToggleButton (Name='{toggle.Name}') in HealthView.");
            }

            var clearBtn = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ClearFiltersButton");
            Assert.Equal("Clear search and filters", AutomationProperties.GetName(clearBtn));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SensorCategoryView_exposes_healthy_range_column_and_shows_skeleton_while_loading()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        using var monitor = new SensorMonitor(null!, session, store, cache, null!, activity, NullLogger<SensorMonitor>.Instance);
        using var health = new HealthViewModel(monitor, session, store, cache, null!);

        var view = new HealthView { DataContext = health };
        var window = HostWithTheme(view);
        window.Show();
        try
        {
            var grid = view.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == "SensorsGrid");
            var skeleton = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SkeletonView");

            var headers = grid.Columns.Select(c => c.Header?.ToString()).ToList();
            Assert.Equal(["Status", "Device", "Sensor", "Value", "Healthy range", "Margin", "Last update"], headers);

            // Optical power shows its margin to a limit (#755); the other categories don't have one.
            Assert.True(grid.Columns.Single(c => Equals(c.Header, "Margin")).IsVisible);

            // Initially loading: skeleton is shown, grid is hidden.
            Assert.True(skeleton.IsVisible);
            Assert.False(grid.IsVisible);

            // Once sensors arrive with a critical reading, grid appears and skeleton hides.
            health.Dbm.Apply(
                [new Sensor { SensorId = 1, DeviceId = 1, SensorClass = "dbm", Description = "Eth1/5 Rx power", Current = -15.2 }],
                _ => "dist-sw-01.example.net",
                null,
                settings);

            Assert.False(skeleton.IsVisible);
            Assert.True(grid.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void HealthView_and_SensorCategoryView_xaml_contain_no_text_below_12px()
    {
        var viewsDir = FindViewsFolder();
        foreach (var file in new[] { "HealthView.axaml", "SensorCategoryView.axaml" })
        {
            var doc = XDocument.Load(Path.Combine(viewsDir, file));
            var tooSmall = doc.Descendants()
                .Where(e => e.Name.LocalName is "TextBlock" or "TextBox" or "Button" or "ToggleButton" or "RadioButton" or "CheckBox")
                .Where(e => double.TryParse((string?)e.Attribute("FontSize"), out var size) && size < 12)
                .ToList();
            Assert.Empty(tooSmall);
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

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
