using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Presentation unit tests for #673: Dashboard header freshness text, distinct
/// alert widget titles ("Alert totals" / "Active alerts"), Pinned devices CTA,
/// Top errors "Last checked" freshness line, and 12 px SVG font-size floor.
/// </summary>
public sealed class DashboardRefreshAndTitlesTests
{
    [Fact]
    public void WidgetPicker_default_catalog_has_distinct_alert_widget_names()
    {
        var catalog = WidgetPickerViewModel.DefaultCatalog(new WidgetPickerContext(Array.Empty<string>(), true, 0, false));

        var alerts = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.Alerts);
        var gauge = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.AlertsGauge);

        Assert.Equal("Active alerts", alerts.Name);
        Assert.Equal("Alert totals", gauge.Name);
        Assert.Equal(catalog.Count, catalog.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void DashboardViewModel_disambiguates_colliding_legacy_Alerts_titles_and_formats_freshness()
    {
        var widgets = new List<DashboardWidget>
        {
            new() { WidgetType = DashboardWidgetTypes.Alerts, Title = "Alerts", Column = 0, Row = 0, ColumnSpan = 16, RowSpan = 8 },
            new() { WidgetType = DashboardWidgetTypes.AlertsGauge, Title = "Alerts", Column = 16, Row = 0, ColumnSpan = 12, RowSpan = 8 },
            new() { WidgetType = DashboardWidgetTypes.Sensors, Title = "Alerts", Column = 28, Row = 0, ColumnSpan = 12, RowSpan = 8 },
        };
        var settings = new AppSettings { PollIntervalSeconds = 15, DashboardWidgets = widgets };
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var windows = Proxy<IWindowService>((_, _) => null);
        var layout = Proxy<IDashboardLayoutService>((method, _) => method.Name switch
        {
            "get_Widgets" => widgets,
            "Snapshot" => widgets.Select(w => w.Clone()).ToList(),
            _ => null,
        });
        var fleetPorts = Proxy<IFleetPorts>((_, _) => null);
        var graylog = Proxy<IGraylogApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var unimus = Proxy<IUnimusApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);

        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        using var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        using var sensorMonitor = new SensorMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
        using var vm = new DashboardViewModel(sensorMonitor, session, store, cache, windows, layout, alertMonitor, deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance);

        Assert.Equal("Active alerts", vm.Widgets.Single(w => w.WidgetType == DashboardWidgetTypes.Alerts).Title);
        Assert.Equal("Alert totals", vm.Widgets.Single(w => w.WidgetType == DashboardWidgetTypes.AlertsGauge).Title);
        Assert.Equal("Alerts", vm.Widgets.Single(w => w.WidgetType == DashboardWidgetTypes.Sensors).Title);
        Assert.Equal("Not yet updated · refreshes every 15 s", vm.FreshnessText);
    }

    [Fact]
    public void PinnedDevicesWidget_exposes_Go_to_Devices_command()
    {
        var navigated = false;
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? false : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        var layout = Proxy<IDashboardLayoutService>((_, _) => null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);

        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        using var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        using var widget = new PinnedDevicesWidgetViewModel(
            layout,
            new DashboardWidget { WidgetType = DashboardWidgetTypes.PinnedDevices, Title = "Pinned devices" },
            store,
            cache,
            deviceMonitor,
            _ => { },
            () => navigated = true);

        Assert.False(widget.HasDevices);
        Assert.NotNull(widget.OpenDevicesCommand);
        widget.OpenDevicesCommand!.Execute(null);
        Assert.True(navigated);
    }

    [Fact]
    public async Task TopErrorsWidget_sets_LastCheckedText_after_loading_clean_ports()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? false : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((_, _) => null);
        var layout = Proxy<IDashboardLayoutService>((_, _) => null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var fleetPorts = Proxy<IFleetPorts>((method, _) => method.Name == "GetAsync"
            ? Task.FromResult<IReadOnlyList<Port>>(Array.Empty<Port>())
            : null);

        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        using var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        using var widget = new TopErrorsWidgetViewModel(
            layout,
            new DashboardWidget { WidgetType = DashboardWidgetTypes.TopErrors, Title = "Top errors" },
            fleetPorts,
            cache,
            store,
            deviceMonitor,
            NullLogger.Instance,
            _ => { });

        // Wait briefly for the initial synchronous-result Task to finish its continuation.
        await Task.Delay(50);

        Assert.True(widget.ShowEmptyMessage);
        Assert.NotNull(widget.LastCheckedText);
        Assert.StartsWith("Last checked ", widget.LastCheckedText);
    }

    [Fact]
    public void GraphSvgTheming_EnforceMinimumFontSize_floors_small_axis_text_at_12px()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 500 220">
              <text y="200" font-size="9">0 G</text>
              <text y="214" font-size="10.5px">12:00</text>
              <text style="fill:#888;font-size:8px">0</text>
              <text font-size="14">Title</text>
            </svg>
            """;

        var result = GraphSvgTheming.EnforceMinimumFontSize(svg, 12);

        Assert.Contains("viewBox=\"0 0 514 226\"", result);
        Assert.Contains("y=\"218\"", result);
        Assert.Contains("font-size=\"12\"", result);
        Assert.Contains("font-size=\"12px\"", result);
        Assert.Contains("font-size:12px", result);
        Assert.Contains("font-size=\"14\"", result);
        Assert.DoesNotContain("font-size=\"9\"", result);
        Assert.DoesNotContain("font-size:8px", result);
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
