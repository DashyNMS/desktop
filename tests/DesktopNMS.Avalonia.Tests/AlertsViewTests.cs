using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI tests for #671: Alerts full-contrast severity chips, segmented
/// view toggle, WCAG AA severity pills, middle-ellipsis hostnames, draft-backed
/// filter dropdown (#722) and accessible names on every interactive control.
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
    public void AlertsView_and_its_filter_list_xaml_contain_no_text_below_12px()
    {
        var viewsDir = FindViewsFolder();
        foreach (var file in new[] { "AlertsView.axaml", "DeviceFilterFacetSection.axaml" })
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
    public void Filters_opens_a_dropdown_from_the_keyboard_and_Escape_discards_the_draft()
        => WithFilters((window, view, button, model, facet, refreshes) =>
        {
            button.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            Assert.True(flyout.IsOpen);
            Assert.Equal(["Core (5)", "Edge (3)"], model.AlertFilterPopover.Group.Options.Select(o => o.LabelText));

            model.AlertFilterPopover.Group.Options[0].IsChecked = true;
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(flyout.IsOpen);
            Assert.False(facet.HasActiveFilter);
            Assert.True(button.IsFocused);

            flyout.ShowAt(button);
            Assert.DoesNotContain(model.AlertFilterPopover.Group.Options, o => o.IsChecked);
        });

    [AvaloniaFact]
    public void Filters_dropdown_closes_and_filters_on_Apply_and_clears_on_Reset()
        => WithFilters((window, view, button, model, facet, refreshes) =>
        {
            button.Flyout!.ShowAt(button);
            var content = Assert.IsType<Grid>(((Flyout)button.Flyout).Content);
            Assert.Single(content.GetVisualDescendants().OfType<DeviceFilterFacetSection>());
            var apply = content.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"));
            var reset = content.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Reset"));
            Assert.False(reset.IsEffectivelyEnabled);

            model.AlertFilterPopover.Group.Options[0].IsChecked = true;
            Assert.Equal("Apply (1)", apply.Content);
            apply.Command!.Execute(null);
            Assert.False(button.Flyout.IsOpen);
            Assert.True(facet.HasActiveFilter);
            Assert.Equal("Filters (1 active)", AutomationProperties.GetName(button));
            Assert.Equal(1, refreshes());

            button.Flyout.ShowAt(button);
            Assert.True(model.AlertFilterPopover.Group.Options[0].IsChecked);
            reset.Command!.Execute(null);
            Assert.False(button.Flyout.IsOpen);
            Assert.False(facet.HasActiveFilter);
            Assert.Equal("Filters", AutomationProperties.GetName(button));
            Assert.Equal(2, refreshes());
        });

    [AvaloniaFact]
    public void Enter_in_the_group_search_applies_the_ticked_groups()
        => WithFilters((window, view, button, model, facet, refreshes) =>
        {
            button.Flyout!.ShowAt(button);
            var search = Assert.IsType<Grid>(((Flyout)button.Flyout).Content).GetVisualDescendants().OfType<TextBox>().Single();
            model.AlertFilterPopover.Group.Options[1].IsChecked = true;
            search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.False(button.Flyout.IsOpen);
            Assert.Equal(1, model.ActiveGroupFilterCount);
        });

    /// <summary>
    /// Shows the page with only the filter parts of its view model filled in: the
    /// whole of MainViewModel needs every service in the app, and the dropdown none.
    /// </summary>
    private static void WithFilters(Action<Window, AlertsView, Button, MainViewModel, FilterFacet, Func<int>> check)
    {
        var refreshes = 0;
        var facet = new FilterFacet(() => { });
        facet.Apply(new[] { ("core", "Core", 5), ("edge", "Edge", 3) });
        var model = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        SetProperty(model, nameof(MainViewModel.GroupFilter), facet);
        SetProperty(model, nameof(MainViewModel.AlertFilterPopover), new AlertFilterPopoverViewModel(facet, () => refreshes++));
        var relay = typeof(MainViewModel).GetMethod("OnGroupFilterPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        facet.PropertyChanged += (s, e) => relay.Invoke(model, [s, e]);

        var toastUndo = typeof(MainViewModel).GetField("_actionToastUndo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        toastUndo.SetValue(model, Array.CreateInstance(toastUndo.FieldType.GetGenericArguments()[0], 0));

        var view = new AlertsView { DataContext = model };
        var window = HostWithTheme(view);
        window.Show();
        try
        {
            check(window, view, view.FindControl<Button>("FiltersButton")!, model, facet, () => refreshes);
        }
        finally
        {
            window.Close();
        }
    }

    private static void SetProperty(MainViewModel model, string name, object value)
        => typeof(MainViewModel).GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, value);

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
