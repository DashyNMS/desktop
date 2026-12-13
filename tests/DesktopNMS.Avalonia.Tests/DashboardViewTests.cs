using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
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
/// Headless UI tests for #673: Dashboard page header and freshness line,
/// labelled Edit dashboard action, responsive widget column widths with 20 px
/// side gutters at 1280/1920/2560 px (rail collapsed and expanded), accessible
/// names on every icon/widget control, empty-state CTAs and >= 12 px typography.
/// </summary>
public sealed class DashboardViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, double width = 1280, double height = 800, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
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

    [AvaloniaFact]
    public void DashboardView_shows_page_header_freshness_and_labelled_edit_button()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var title = view.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(tb => tb.Classes.Contains("pageTitle"));
            Assert.NotNull(title);
            Assert.Equal("Dashboard", title.Text);

            var freshness = view.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "FreshnessTextBlock");
            Assert.Contains("refreshes every", freshness.Text);

            var editButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "EditDashboardButton");
            Assert.Equal("Edit dashboard", AutomationProperties.GetName(editButton));
            Assert.Contains(
                editButton.GetVisualDescendants().OfType<TextBlock>(),
                tb => tb.Text == "Edit dashboard");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280 - 57, 800)]   // 1280x800, rail collapsed
    [InlineData(1280 - 208, 800)]  // 1280x800, rail expanded
    [InlineData(1920 - 57, 1080)]  // 1920x1080, rail collapsed
    [InlineData(1920 - 208, 1080)] // 1920x1080, rail expanded
    [InlineData(2560 - 57, 1440)]  // 2560x1440, rail collapsed
    [InlineData(2560 - 208, 1440)] // 2560x1440, rail expanded
    public void Dashboard_widgets_never_clip_and_keep_side_gutters_at_every_width(double viewWidth, double viewHeight)
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, viewWidth, viewHeight);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CanvasScroll");
            var host = view.GetVisualDescendants().OfType<ItemsControl>().Single(ic => ic.Name == "WidgetsHost");
            var canvas = Assert.IsType<Canvas>(host.ItemsPanelRoot);

            var maxRight = 0.0;
            var minLeft = double.MaxValue;
            foreach (var widget in harness.ViewModel.Widgets)
            {
                var container = host.ContainerFromItem(widget);
                Assert.NotNull(container);
                var left = Canvas.GetLeft(container);
                var right = left + container.Bounds.Width;
                minLeft = Math.Min(minLeft, left);
                maxRight = Math.Max(maxRight, right);
            }

            // Left/right border padding (14 px) + widget chrome margin (6 px) = 20 px visual gutter.
            // No widget may exceed the available viewport width inside the 14 px gutters.
            var availableWidth = scroll.Viewport.Width - 28;
            Assert.True(minLeft >= 0, $"Expected widgets to start at >= 0, got {minLeft:F1}.");
            Assert.True(maxRight <= availableWidth + 1.0,
                $"Rightmost widget edge ({maxRight:F1}) clipped past available width ({availableWidth:F1}) at view {viewWidth}x{viewHeight} (CellWidth={view.CellWidth:F2}).");
            Assert.True(canvas.Width <= availableWidth + 1.0,
                $"Canvas width ({canvas.Width:F1}) overflowed available width ({availableWidth:F1}) at view {viewWidth}x{viewHeight}.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Dashboard_title_switches_dashboards_and_renames_in_place()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var switcher = view.FindControl<Button>("DashboardSwitcherButton")!;
            var nameBox = view.FindControl<TextBox>("DashboardNameBox")!;
            var more = view.FindControl<Button>("DashboardMoreButton")!;
            Assert.Equal("Dashboard, switch dashboard", AutomationProperties.GetName(switcher));
            Assert.Equal("More for Dashboard", AutomationProperties.GetName(more));
            Assert.False(nameBox.IsEffectivelyVisible);

            harness.ViewModel.NewDashboardCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(nameBox.IsEffectivelyVisible);
            Assert.False(switcher.IsVisible);

            harness.ViewModel.FinishRenamingDashboard(keep: true);
            Dispatcher.UIThread.RunJobs();

            var title = switcher.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Classes.Contains("pageTitle"));
            Assert.Equal("Dashboard 2", title.Text);
            Assert.True(view.FindControl<EmptyState>("EmptyDashboardState")!.IsEffectivelyVisible);
            Assert.Equal(2, harness.ViewModel.DashboardChoices.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DashboardView_every_interactive_control_has_an_accessible_name()
    {
        using var harness = CreateDashboard(DemoWidgets());
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                if (!button.IsEffectivelyVisible || button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed Button (Name='{button.Name}', Classes='{string.Join(" ", button.Classes)}') in DashboardView.");
            }

            foreach (var toggle in view.GetVisualDescendants().OfType<ToggleButton>())
            {
                if (!toggle.IsEffectivelyVisible)
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(toggle);
                Assert.False(string.IsNullOrWhiteSpace(autoName),
                    $"Unnamed ToggleButton (Name='{toggle.Name}', Classes='{string.Join(" ", toggle.Classes)}') in DashboardView.");
            }

            foreach (var combo in view.GetVisualDescendants().OfType<ComboBox>())
            {
                if (!combo.IsEffectivelyVisible)
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(combo);
                Assert.False(string.IsNullOrWhiteSpace(autoName),
                    $"Unnamed ComboBox (Name='{combo.Name}') in DashboardView.");
            }

            // Every widget More button is named "More for <widget>".
            var moreButtons = view.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("more")).ToList();
            Assert.Equal(harness.ViewModel.Widgets.Count, moreButtons.Count);
            foreach (var more in moreButtons)
            {
                var name = AutomationProperties.GetName(more);
                Assert.StartsWith("More for ", name);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EmptyState_renders_meta_and_invokes_single_action_command()
    {
        var clicked = false;
        var empty = new EmptyState
        {
            Title = "No pinned devices",
            Hint = "Pin a device from the Devices page to keep it here.",
            Meta = "Last checked 12:04:31",
            ActionText = "Go to Devices",
            ActionCommand = new RelayCommand(() => clicked = true),
        };

        var window = HostWithTheme(empty, 400, 300);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(empty.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "Last checked 12:04:31");
            var cta = empty.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Go to Devices"));
            Assert.True(cta.IsVisible);
            cta.Command!.Execute(null);
            Assert.True(clicked);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void DashboardView_and_EmptyState_xaml_contain_no_text_below_12px()
    {
        var viewsDir = FindViewsFolder();
        foreach (var file in new[] { "DashboardView.axaml", "EmptyState.axaml", "WidgetPickerDrawer.axaml" })
        {
            var doc = XDocument.Load(Path.Combine(viewsDir, file));
            var tooSmall = doc.Descendants()
                .Where(e => e.Name.LocalName is "TextBlock" or "Run" or "TextBox" or "Button" or "ToggleButton" or "RadioButton" or "CheckBox")
                .Where(e => double.TryParse((string?)e.Attribute("FontSize"), out var size) && size < 12)
                .ToList();
            Assert.Empty(tooSmall);
        }
    }

    [AvaloniaFact]
    public void EditMode_labels_all_toolbar_buttons_and_wraps_instruction_hint()
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1280 - 208, 800);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            foreach (var (name, expectedLabel) in new[]
            {
                ("UndoEditButton", "Undo"),
                ("TidyUpEditButton", "Tidy up"),
                ("AddWidgetsEditButton", "Add widgets"),
            })
            {
                var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(button.IsEffectivelyVisible);
                Assert.Equal(expectedLabel, AutomationProperties.GetName(button));
                Assert.Contains(
                    button.GetVisualDescendants().OfType<TextBlock>(),
                    tb => tb.Text == expectedLabel);
            }

            var hint = view.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "EditBannerHint");
            Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);
            Assert.Equal(600, hint.MaxWidth);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280 - 57, 800)]
    [InlineData(1280 - 208, 800)]
    [InlineData(1920 - 57, 1080)]
    [InlineData(1920 - 208, 1080)]
    public void WidgetPickerDrawer_sits_beside_grid_never_covering_it_and_resets_scroll(double viewWidth, double viewHeight)
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        harness.ViewModel.AddWidgetCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, viewWidth, viewHeight);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            view.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var canvasScroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CanvasScroll");
            var drawer = view.GetVisualDescendants().OfType<WidgetPickerDrawer>().Single();
            Assert.True(drawer.IsEffectivelyVisible);
            Assert.Equal(480, drawer.Bounds.Width, 1);

            // Drawer sits beside the grid in Grid.Column=1; it must not overlap CanvasScroll.
            var scrollOrigin = canvasScroll.TranslatePoint(default, view)!.Value;
            var drawerOrigin = drawer.TranslatePoint(default, view)!.Value;
            Assert.True(scrollOrigin.X + canvasScroll.Bounds.Width <= drawerOrigin.X + 0.5,
                $"Drawer (left={drawerOrigin.X:F1}) overlapped CanvasScroll (right={scrollOrigin.X + canvasScroll.Bounds.Width:F1}).");
            Assert.True(canvasScroll.Bounds.Width > 400,
                $"Expected grid to remain visible beside drawer, got width {canvasScroll.Bounds.Width:F1}.");

            // Scroll starts at the top and resets to 0 from a nonzero offset on filter change.
            var widgetList = drawer.GetVisualDescendants().OfType<ListBox>().Single(lb => lb.Name == "WidgetList");
            var listScroll = widgetList.Scroll as ScrollViewer ?? widgetList.FindDescendantOfType<ScrollViewer>();
            Assert.NotNull(listScroll);
            Assert.Equal(0, listScroll!.Offset.Y, 0.5);
            listScroll.Offset = new Vector(0, 120);
            harness.ViewModel.WidgetPicker!.SearchText = "top";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, listScroll.Offset.Y, 0.5);
            harness.ViewModel.WidgetPicker!.SearchText = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(harness.ViewModel.WidgetPicker!.Widgets.Count, widgetList.ItemCount);

            // Disabled cards must not dim with opacity.
            foreach (var item in widgetList.GetVisualDescendants().OfType<ListBoxItem>())
            {
                Assert.Equal(1.0, item.Opacity, 0.01);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WidgetPickerDrawer_updates_count_aware_primary_button_and_accessible_names()
    {
        using var harness = CreateDashboard(DemoWidgets());
        harness.ViewModel.EditCommand.Execute(null);
        harness.ViewModel.AddWidgetCommand.Execute(null);
        var view = new DashboardView { DataContext = harness.ViewModel };
        var window = HostWithTheme(view, 1440, 900);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var drawer = view.GetVisualDescendants().OfType<WidgetPickerDrawer>().Single();
            var addButton = drawer.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddButton");
            var chosenSummary = drawer.GetVisualDescendants().OfType<TextBlock>().Single(tb => tb.Name == "ChosenSummaryText");

            Assert.Equal("Add widgets", addButton.Content);
            Assert.Equal("Select widgets to add", chosenSummary.Text);
            Assert.False(addButton.IsEffectivelyEnabled);

            var picker = harness.ViewModel.WidgetPicker!;
            var available = picker.Widgets.Where(w => w.IsAvailable).Take(2).ToList();
            picker.Toggle(available[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Add 1 widget", addButton.Content);
            Assert.Equal("1 selected", chosenSummary.Text);
            Assert.True(addButton.IsEffectivelyEnabled);

            picker.Toggle(available[1]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Add 2 widgets", addButton.Content);
            Assert.Equal("2 selected", chosenSummary.Text);

            // Every visible button and search box in the drawer has an accessible name or label.
            foreach (var button in drawer.GetVisualDescendants().OfType<Button>())
            {
                if (!button.IsEffectivelyVisible || button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed Button (Name='{button.Name}') in WidgetPickerDrawer.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static List<DashboardWidget> DemoWidgets() =>
    [
        new() { WidgetType = DashboardWidgetTypes.Alerts, Title = "Active alerts", Column = 0, Row = 0, ColumnSpan = 20, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.AlertsGauge, Title = "Alert totals", Column = 20, Row = 0, ColumnSpan = 12, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.DeviceStatus, Title = "Device status", Column = 32, Row = 0, ColumnSpan = 13, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.PinnedDevices, Title = "Pinned devices", Column = 32, Row = 8, ColumnSpan = 13, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.TopErrors, Title = "Top errors", Column = 0, Row = 8, ColumnSpan = 16, RowSpan = 8 },
        new() { WidgetType = DashboardWidgetTypes.TopDevices, Title = "Top devices", Column = 16, Row = 8, ColumnSpan = 16, RowSpan = 8 },
    ];

    private static DashboardHarness CreateDashboard(List<DashboardWidget> widgets)
    {
        var settings = new AppSettings { PollIntervalSeconds = 15, DashboardWidgets = widgets };
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => Array.Empty<Device>(),
            "get_IsLoaded" => false,
            _ => null,
        });
        var windows = Proxy<IWindowService>((_, _) => null);
        var layout = new DashboardLayoutService(store);
        var fleetPorts = Proxy<IFleetPorts>((method, _) => method.Name == "GetAsync" ? Task.FromResult<IReadOnlyList<Port>>(Array.Empty<Port>()) : null);
        var graylog = Proxy<IGraylogApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var unimus = Proxy<IUnimusApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);

        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        var sensorMonitor = new SensorMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
        var vm = new DashboardViewModel(sensorMonitor, session, store, cache, windows, layout, alertMonitor, deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance);

        return new DashboardHarness(vm, sensorMonitor, alertMonitor, deviceMonitor);
    }

    private sealed class DashboardHarness(
        DashboardViewModel viewModel,
        SensorMonitor sensorMonitor,
        AlertMonitor alertMonitor,
        DeviceMonitor deviceMonitor) : IDisposable
    {
        public DashboardViewModel ViewModel { get; } = viewModel;

        public void Dispose()
        {
            ViewModel.Dispose();
            sensorMonitor.Dispose();
            alertMonitor.Dispose();
            deviceMonitor.Dispose();
        }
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
