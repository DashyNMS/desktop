using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Live custom maps away from and on the Custom maps tab: status colouring
/// and its nesting (#783), menus and screenshot mode (#784), the dashboard
/// widget (#787) and map dashboards (#788). Synthetic maps and devices only.
/// </summary>
public sealed class CustomMapLiveTests : IDisposable
{
    private static readonly IReadOnlySet<int> NoMaintenance = new HashSet<int>();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dashynms-live-maps-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    // ------------------------------------------------------------------ status (#783)

    [Theory]
    [InlineData(true, false, false, 900_000, CustomMapNodeStatus.Up)]
    [InlineData(false, false, false, 0, CustomMapNodeStatus.Down)]
    [InlineData(true, false, false, 3_600, CustomMapNodeStatus.Warning)]
    [InlineData(true, true, false, 900_000, CustomMapNodeStatus.Unknown)]
    [InlineData(true, false, true, 900_000, CustomMapNodeStatus.Unknown)]
    public void A_device_s_state_becomes_its_node_status(bool up, bool disabled, bool ignored, long uptime, CustomMapNodeStatus expected)
    {
        var device = new Device { DeviceId = 1, Status = up, Disabled = disabled, Ignore = ignored, Uptime = uptime };

        Assert.Equal(expected, CustomMapStatus.OfDevice(device, NoMaintenance));
    }

    [Fact]
    public void A_down_device_under_maintenance_is_maintenance_and_a_missing_one_unknown()
    {
        var down = new Device { DeviceId = 1, Status = false };

        Assert.Equal(CustomMapNodeStatus.Maintenance, CustomMapStatus.OfDevice(down, new HashSet<int> { 1 }));
        Assert.Equal(CustomMapNodeStatus.Unknown, CustomMapStatus.OfDevice(null, NoMaintenance));
    }

    [Fact]
    public void Unlinked_nodes_and_opted_out_nodes_or_maps_keep_their_own_colours()
    {
        var map = new CustomMapDocument();
        var linked = new CustomMapNode { DeviceId = 1 };
        var plain = new CustomMapNode();
        var devices = Devices(new Device { DeviceId = 1, Status = false });

        Assert.Equal(CustomMapNodeStatus.Down, CustomMapStatus.OfNode(map, linked, devices, NoMaintenance, _ => null));
        Assert.Equal(CustomMapNodeStatus.None, CustomMapStatus.OfNode(map, plain, devices, NoMaintenance, _ => null));

        linked.Colouring = CustomMapNodeColouring.Custom;
        Assert.Equal(CustomMapNodeStatus.None, CustomMapStatus.OfNode(map, linked, devices, NoMaintenance, _ => null));
        Assert.Equal(CustomMapNodeStatus.Down, CustomMapStatus.Live(map.Id, linked, devices, NoMaintenance, _ => null));

        linked.Colouring = CustomMapNodeColouring.Status;
        map.NodeColouring = CustomMapNodeColouring.Custom;
        Assert.Equal(CustomMapNodeStatus.None, CustomMapStatus.OfNode(map, linked, devices, NoMaintenance, _ => null));
    }

    [Fact]
    public void A_linked_map_shows_the_worst_state_through_nested_maps_and_survives_a_loop()
    {
        // top → site → cabinet → back to site: the down device two maps away still counts, and the loop ends.
        var cabinet = new CustomMapDocument { Id = "cabinet" };
        var site = new CustomMapDocument { Id = "site" };
        var top = new CustomMapDocument { Id = "top" };
        site.Nodes.Add(new CustomMapNode { DeviceId = 1 });
        site.Nodes.Add(new CustomMapNode { LinkedMapId = "cabinet" });
        cabinet.Nodes.Add(new CustomMapNode { DeviceId = 2 });
        cabinet.Nodes.Add(new CustomMapNode { LinkedMapId = "site" });
        var toSite = new CustomMapNode { LinkedMapId = "site" };
        top.Nodes.Add(toSite);
        var maps = new[] { top, site, cabinet }.ToDictionary(m => m.Id);
        CustomMapDocument? Load(string id) => maps.GetValueOrDefault(id);

        var healthy = Devices(new Device { DeviceId = 1, Status = true, Uptime = 900_000 }, new Device { DeviceId = 2, Status = true, Uptime = 900_000 });
        var cabinetDown = Devices(new Device { DeviceId = 1, Status = true, Uptime = 900_000 }, new Device { DeviceId = 2, Status = false });

        Assert.Equal(CustomMapNodeStatus.Up, CustomMapStatus.OfNode(top, toSite, healthy, NoMaintenance, Load));
        Assert.Equal(CustomMapNodeStatus.Down, CustomMapStatus.OfNode(top, toSite, cabinetDown, NoMaintenance, Load));
        Assert.Equal(CustomMapNodeStatus.Maintenance, CustomMapStatus.OfNode(top, toSite, cabinetDown, new HashSet<int> { 2 }, Load));
    }

    [Fact]
    public void A_link_to_a_deleted_or_empty_map_is_unknown_not_up()
    {
        var map = new CustomMapDocument();
        var node = new CustomMapNode { LinkedMapId = "gone" };

        Assert.Equal(CustomMapNodeStatus.Unknown, CustomMapStatus.OfNode(map, node, Devices(), NoMaintenance, _ => null));
    }

    // ------------------------------------------------------------------ Custom maps tab (#784, #788)

    [Fact]
    public void Screenshot_mode_names_nodes_by_number_and_drops_link_labels()
    {
        using var app = new App(_folder);
        var map = SampleMap();
        app.Store.Save(map);
        app.Maps.OpenMap(map.Id);

        app.Maps.IsScreenshotMode = true;

        Assert.Equal("Node 1", app.Maps.Visuals.Nodes[map.Nodes[0].Id].Label);
        Assert.Equal("Node 2", app.Maps.Visuals.Nodes[map.Nodes[1].Id].Label);
        Assert.Equal(string.Empty, app.Maps.Visuals.Edges[map.Edges[0].Id].LabelFrom);

        app.Maps.IsScreenshotMode = false;
        Assert.Equal("core-sw1", app.Maps.Visuals.Nodes[map.Nodes[0].Id].Label);
        Assert.Equal("uplink", app.Maps.Visuals.Edges[map.Edges[0].Id].LabelFrom);
    }

    [Fact]
    public void A_node_changes_status_only_when_LibreNMS_says_so()
    {
        using var app = new App(_folder);
        var map = SampleMap();
        app.Store.Save(map);
        app.Maps.OpenMap(map.Id);
        var id = map.Nodes[0].Id;
        CustomMapStatusChange? Change() => app.Maps.Visuals.Nodes[id].Change;

        app.Poll(up: true);
        Assert.Null(Change());

        app.Poll(up: false);
        var down = Change()!;
        Assert.Equal(CustomMapNodeStatus.Down, down.To);
        Assert.Equal(CustomMapStatus.Style(CustomMapNodeStatus.Up), down.From);

        // Neither the next poll nor redrawing the map makes it a new change.
        app.Poll(up: false);
        app.Maps.IsScreenshotMode = true;
        Assert.Same(down, Change());

        // Opened afresh, it's just down.
        app.Maps.EditMapCommand.Execute(null);
        app.Maps.OpenMap(map.Id);
        Assert.Null(Change());
    }

    [Fact]
    public void A_node_s_menu_offers_its_device_pages_linked_map_and_name_but_not_while_editing()
    {
        using var app = new App(_folder);
        var other = new CustomMapDocument { Name = "Site B" };
        app.Store.Save(other);
        var map = SampleMap();
        map.Nodes[1].LinkedMapId = other.Id;
        app.Store.Save(map);
        app.Maps.OpenMap(map.Id);

        Assert.Equal(["Open device", "Open ports", "Open graphs", "", "Copy name"], app.Maps.NodeMenu(map.Nodes[0].Id).Select(i => i.Header));
        Assert.Contains("Open linked map", app.Maps.NodeMenu(map.Nodes[1].Id).Select(i => i.Header));

        // A link whose port hasn't loaded has nothing to open yet.
        Assert.Empty(app.Maps.EdgeMenu(map.Edges[0].Id));

        app.Maps.EditMapCommand.Execute(null);
        Assert.Empty(app.Maps.NodeMenu(map.Nodes[0].Id));
    }

    [Fact]
    public void Hide_names_also_hides_the_name_of_a_linked_map()
    {
        using var app = new App(_folder);
        var other = new CustomMapDocument { Name = "Site B" };
        app.Store.Save(other);
        var map = SampleMap();
        map.Nodes[1].LinkedMapId = other.Id;
        app.Store.Save(map);
        app.Maps.OpenMap(map.Id);

        Assert.Contains("Opens Site B", app.Maps.Describe(map.Nodes[1].Id, null)!.Detail);

        app.Maps.IsScreenshotMode = true;
        var masked = app.Maps.Describe(map.Nodes[1].Id, null)!;

        Assert.Equal("Node 2", masked.Title);
        Assert.DoesNotContain("Site B", masked.Detail);
    }

    [Fact]
    public void A_warning_from_a_linked_map_is_not_described_as_the_device_s_own_reboot()
    {
        Assert.Equal("Up, rebooted in the last day", CustomMapStatus.Describe(CustomMapNodeStatus.Warning, new Device { DeviceId = 1, Status = true }));
        Assert.Equal("A device on the linked map rebooted in the last day", CustomMapStatus.Describe(CustomMapNodeStatus.Warning, null));
    }

    [Fact]
    public void Adding_a_map_to_dashboards_makes_one_map_dashboard_and_opens_it()
    {
        using var app = new App(_folder);
        var map = SampleMap();
        app.Store.Save(map);
        app.Maps.OpenMap(map.Id);

        app.Maps.PinToDashboardsCommand.Execute(null);
        app.Maps.PinToDashboardsCommand.Execute(null);

        var dashboard = Assert.Single(app.Layout.Dashboards, d => d.IsCustomMap);
        Assert.Equal(map.Id, dashboard.CustomMapId);
        Assert.Equal("Core network", dashboard.Name);
        Assert.Equal(dashboard.Id, app.Layout.Current.Id);
        Assert.Equal(2, app.Tabs.Count(tab => tab == MainTab.Dashboard));
    }

    // ------------------------------------------------------------------ dashboard (#787, #788)

    [Fact]
    public void A_map_widget_follows_its_map_and_says_when_it_was_deleted()
    {
        using var app = new App(_folder);
        var map = SampleMap();
        app.Store.Save(map);
        var model = app.Layout.AddWidget(DashboardWidgetTypes.CustomMap, "Custom map");
        using var widget = new CustomMapWidgetViewModel(app.Layout, model, app.Viewers);

        Assert.True(widget.ShowSetupPrompt);

        widget.SelectedMap = widget.Maps.Single();
        widget.ShowLabels = false;
        widget.ShowLegend = false;

        var saved = app.Layout.Widgets.Single();
        Assert.Equal(map.Id, saved.CustomMapId);
        Assert.False(saved.CustomMapShowLabels);
        Assert.False(saved.CustomMapShowLegend);
        Assert.Equal("Core network", widget.Title);
        Assert.Equal(string.Empty, widget.Viewer.Visuals.Nodes[map.Nodes[0].Id].Label);
        Assert.False(widget.Viewer.ShowLegend);

        app.Store.Delete(map.Id);

        Assert.True(widget.Viewer.IsMissing);
        Assert.False(widget.Viewer.HasMap);
    }

    [Fact]
    public void A_map_widget_made_while_its_dashboard_is_hidden_stays_inactive()
    {
        using var app = new App(_folder);
        var model = app.Layout.AddWidget(DashboardWidgetTypes.CustomMap, "Custom map");

        using var hidden = new CustomMapWidgetViewModel(app.Layout, model, app.Viewers, active: false);
        using var shown = new CustomMapWidgetViewModel(app.Layout, model, app.Viewers);

        Assert.False(hidden.Viewer.IsActive);
        Assert.True(shown.Viewer.IsActive);
    }

    [Fact]
    public void A_custom_map_is_a_built_in_widget_several_of_which_fit_a_dashboard()
    {
        var capability = WidgetCapability.For(DashboardWidgetTypes.CustomMap);

        Assert.NotNull(capability);
        Assert.True(capability.AllowsSeveral);
        Assert.Equal(["mapId"], capability.Requires);
        Assert.Contains(DashboardWidgetTypes.CustomMap, WidgetCapability.Available(graylogConfigured: false, pinnedDevicesEnabled: false).Select(c => c.Kind));
    }

    private static CustomMapDocument SampleMap()
    {
        var map = new CustomMapDocument { Name = "Core network" };
        var a = new CustomMapNode { Label = "core-sw1", DeviceId = 12, X = 100, Y = 100 };
        var b = new CustomMapNode { Label = "core-sw2", DeviceId = 13, X = 400, Y = 100 };
        map.Nodes.AddRange([a, b]);
        map.Edges.Add(new CustomMapEdge { Node1Id = a.Id, Node2Id = b.Id, Label = "uplink", MidX = 250, MidY = 100 });
        return map;
    }

    private static Dictionary<int, Device> Devices(params Device[] devices) => devices.ToDictionary(d => d.DeviceId);

    /// <summary>The Custom maps tab, the dashboards and a viewer factory over one temporary map folder, signed out.</summary>
    private sealed class App : IDisposable
    {
        private readonly AlertMonitor _alerts;
        private readonly DeviceMonitor _devices;

        public App(string folder, bool isConnected = false)
        {
            var settings = new AppSettings();
            var settingsStore = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
            var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? isConnected : null);
            var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
            var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
            var client = Proxy<ILibreNmsClient>((_, _) => null);
            var windows = Proxy<IWindowService>((method, args) =>
            {
                if (method.Name == nameof(IWindowService.ShowMainTab))
                {
                    Tabs.Add((MainTab)args![0]!);
                }

                return method.Name == nameof(IWindowService.Confirm) ? true : null;
            });

            Store = new CustomMapStore(folder, NullLogger<CustomMapStore>.Instance);
            Layout = new DashboardLayoutService(settingsStore);
            _alerts = new AlertMonitor(client, session, settingsStore, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
            _devices = new DeviceMonitor(client, session, settingsStore, cache, _alerts, activity, NullLogger<DeviceMonitor>.Instance);
            var source = new CustomMapLiveSource(_devices, session);
            var tiles = Proxy<IMapTiles>((_, _) => null);
            Maps = new CustomMapsViewModel(Store, source, client, tiles, session, settingsStore, windows, Layout, NullLogger<CustomMapsViewModel>.Instance);
            Viewers = new CustomMapViewers(source, Store, client, tiles, windows, settingsStore, Maps, NullLogger<CustomMapViewers>.Instance);
        }

        public List<MainTab> Tabs { get; } = [];

        /// <summary>The monitor polls on a background loop, so its event is raised directly.</summary>
        public void Poll(bool up)
        {
            var field = typeof(DeviceMonitor).GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var devices = new[] { 12, 13 }.Select(id => new Device { DeviceId = id, Status = up || id != 12, Uptime = 900_000 }).ToList();
            ((EventHandler<DevicePollResult>?)field.GetValue(_devices))?.Invoke(_devices, new DevicePollResult { Succeeded = true, Devices = devices, CompletedAt = DateTimeOffset.Now });
        }

        public CustomMapStore Store { get; }

        public DashboardLayoutService Layout { get; }

        public CustomMapsViewModel Maps { get; }

        public CustomMapViewers Viewers { get; }

        public void Dispose()
        {
            Maps.Dispose();
            _devices.Dispose();
            _alerts.Dispose();
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Handler(targetMethod!, args);
            if (result is null && targetMethod!.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void))
            {
                return Activator.CreateInstance(targetMethod.ReturnType);
            }

            return result;
        }
    }
}
