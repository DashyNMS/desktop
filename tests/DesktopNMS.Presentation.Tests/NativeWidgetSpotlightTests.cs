using System.Net;
using System.Reflection;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Core.Spotlights;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Native widgets kept to a Spotlight (#762): status, alerts and rankings scoped per widget, never widened.</summary>
public sealed class NativeWidgetSpotlightTests
{
    private static readonly Device[] Fleet =
    {
        new() { DeviceId = 1, Hostname = "north-01.example.net", Status = true, LocationId = 7 },
        new() { DeviceId = 2, Hostname = "shared-01.example.net", Status = true },
        new() { DeviceId = 3, Hostname = "south-01.example.net", Status = false },
        new() { DeviceId = 4, Hostname = "south-02.example.net", Status = true },
    };

    [Fact]
    public async Task Two_status_widgets_count_their_own_overlapping_groups()
    {
        var fixture = new Fixture();
        using var north = fixture.Status(SpotlightTarget.Group(5, "North site"));
        using var south = fixture.Status(SpotlightTarget.Group(6, "South site"));
        using var whole = fixture.Status();
        fixture.PollDevices();
        await fixture.Settled();

        Assert.Equal((2, 0), (north.UpCount, north.DownCount));
        Assert.Equal((2, 1), (south.UpCount, south.DownCount));
        Assert.Equal(4, whole.TotalCount);
        Assert.Equal("North site", north.Spotlight!.Summary);
    }

    [Fact]
    public async Task Membership_is_read_again_after_a_refresh_invalidates_it()
    {
        var fixture = new Fixture();
        using var north = fixture.Status(SpotlightTarget.Group(5, "North site"));
        fixture.PollDevices();
        await fixture.Settled();
        Assert.Equal(2, north.TotalCount);

        fixture.Members[5] = new[] { 1 };
        fixture.Resolver.Invalidate();
        north.Reload();
        await fixture.Settled();

        Assert.Equal(1, north.TotalCount);
    }

    [Fact]
    public async Task An_empty_group_says_so_rather_than_looking_broken()
    {
        var fixture = new Fixture();
        using var empty = fixture.Status(SpotlightTarget.Group(8, "Spare"));
        fixture.PollDevices();
        await fixture.Settled();

        Assert.Equal(0, empty.TotalCount);
        Assert.True(empty.Spotlight!.IsEmpty);
        Assert.False(empty.Spotlight.HasFailure);
        Assert.Equal("Spare has no devices in LibreNMS.", empty.Spotlight.EmptyNote);
    }

    [Fact]
    public async Task A_group_that_cannot_be_read_keeps_the_last_counts_and_never_widens()
    {
        var fixture = new Fixture();
        using var north = fixture.Status(SpotlightTarget.Group(5, "North site"));
        fixture.PollDevices();
        await fixture.Settled();
        Assert.Equal(2, north.TotalCount);

        fixture.Resolver.Invalidate();
        fixture.FailMembers = true;
        fixture.PollDevices();
        await fixture.Settled();

        Assert.Equal(2, north.TotalCount);
        Assert.True(north.Spotlight!.HasFailure);

        // A widget that has never resolved shows nothing rather than the fleet.
        using var fresh = fixture.Status(SpotlightTarget.Group(6, "South site"));
        fixture.PollDevices();
        await fixture.Settled();
        Assert.Equal(0, fresh.TotalCount);
        Assert.True(fresh.Spotlight!.HasFailure);
    }

    [Fact]
    public async Task A_group_this_account_cannot_see_is_unknown_and_covers_nothing()
    {
        var fixture = new Fixture();
        using var hidden = fixture.Status(SpotlightTarget.Group(9, "Restricted"));
        fixture.PollDevices();
        await fixture.Settled();

        Assert.Equal(0, hidden.TotalCount);
        Assert.Contains("Unknown group", hidden.Spotlight!.Summary);
    }

    [Fact]
    public async Task Alert_totals_and_the_alert_list_count_only_their_devices()
    {
        var fixture = new Fixture();
        using var gauge = fixture.Gauge(SpotlightTarget.Group(6, "South site"));
        using var list = fixture.Alerts(SpotlightTarget.Device(1, "north-01"));
        fixture.PollAlerts(
            new Alert { Id = 1, DeviceId = 1, RuleId = 1, SeverityText = "critical", StateValue = 1 },
            new Alert { Id = 2, DeviceId = 3, RuleId = 1, SeverityText = "critical", StateValue = 1 },
            new Alert { Id = 3, DeviceId = 4, RuleId = 2, SeverityText = "warning", StateValue = 1 });
        await fixture.Settled();

        Assert.Equal((1, 1, 2), (gauge.CriticalCount, gauge.WarningCount, gauge.TotalActive));
        var row = Assert.Single(list.Alerts);
        Assert.Equal(1, row.DeviceId);
    }

    [Fact]
    public async Task A_new_Spotlight_that_cannot_be_worked_out_never_shows_the_whole_network()
    {
        var fixture = new Fixture();
        using var list = fixture.Alerts();
        Alert[] alerts =
        [
            new() { Id = 1, DeviceId = 1, RuleId = 1, SeverityText = "critical", StateValue = 1 },
            new() { Id = 2, DeviceId = 3, RuleId = 1, SeverityText = "critical", StateValue = 1 },
        ];
        fixture.PollAlerts(alerts);
        await fixture.Settled();
        Assert.Equal(2, list.Alerts.Count);

        fixture.FailMembers = true;
        list.Spotlight!.Add(new SpotlightOption(SpotlightKind.Group, 5, "North site"));
        fixture.PollAlerts(alerts);
        await fixture.Settled();
        list.ShowCritical = false;
        list.ShowCritical = true;

        Assert.Empty(list.Alerts);
        Assert.True(list.Spotlight.HasFailure);
    }

    [Fact]
    public async Task Top_interfaces_ranks_within_the_Spotlight_before_taking_the_top_rows()
    {
        var fixture = new Fixture();
        fixture.Ports.AddRange(new[]
        {
            new Port { PortId = 10, DeviceId = 3, IfName = "et-0/0/0", IfInOctetsRate = 9_000_000, IfOutOctetsRate = 9_000_000 },
            new Port { PortId = 11, DeviceId = 1, IfName = "et-0/0/1", IfInOctetsRate = 2_000, IfOutOctetsRate = 2_000 },
            new Port { PortId = 12, DeviceId = 2, IfName = "et-0/0/2", IfInOctetsRate = 1_000, IfOutOctetsRate = 1_000 },
        });
        using var north = fixture.TopInterfaces(SpotlightTarget.Group(5, "North site"));
        await fixture.Settled();

        Assert.Equal(new int?[] { 11, 12 }, north.Rows.Select(row => row.PortId));
        Assert.Equal("No traffic on any interface in North site.", north.EmptyText);
    }

    [Fact]
    public async Task Changing_the_Spotlight_saves_it_and_a_duplicate_keeps_its_own()
    {
        var fixture = new Fixture();
        using var status = fixture.Status();
        fixture.PollDevices();
        await fixture.Settled();

        Assert.True(status.Spotlight!.Add(new SpotlightOption(SpotlightKind.Location, 7, "Leeds")));
        await fixture.Settled();

        Assert.Equal(1, status.TotalCount);
        var saved = Assert.Single(fixture.Layout.Widgets.Single(widget => widget.Id == status.Id).Spotlight);
        Assert.Equal(SpotlightKind.Location, saved.Kind);

        var copy = fixture.Layout.DuplicateWidget(status.Id)!;
        Assert.Equal(7, Assert.Single(copy.Spotlight).Id);
        copy.Spotlight.Clear();
        Assert.Single(fixture.Layout.Widgets.Single(widget => widget.Id == status.Id).Spotlight);
    }

    [Fact]
    public async Task A_Sensors_widget_follows_one_class_on_its_Spotlights_devices()
    {
        var fixture = new Fixture();
        var sensors = new[]
        {
            new Sensor { SensorId = 100, DeviceId = 1, SensorClass = "dbm", Description = "Rx", Current = -3 },
            new Sensor { SensorId = 101, DeviceId = 1, SensorClass = "temperature", Description = "Chassis", Current = 30 },
            new Sensor { SensorId = 102, DeviceId = 3, SensorClass = "dbm", Description = "Rx", Current = -4 },
        };
        var model = fixture.Add(DashboardWidgetTypes.Sensors, SpotlightTarget.Group(5, "North site"));
        SensorWidgetViewModel.WriteClass(model, "dbm");
        var widget = new SensorWidgetViewModel(fixture.Layout, model, new RelayCommand(() => { }), fixture.Services);
        widget.ApplyFleet(sensors, id => "device " + id, null, new AppSettings());
        await fixture.Settled();

        Assert.Equal(new[] { 100 }, widget.Sensors.Select(sensor => sensor.SensorId));
        Assert.Equal("dbm", widget.SelectedSensorClass.Key);
    }

    [Fact]
    public void Kinds_that_show_the_fleet_can_be_added_more_than_once()
    {
        var catalog = WidgetPickerViewModel.DefaultCatalog(new WidgetPickerContext(
            new[] { DashboardWidgetTypes.DeviceStatus, DashboardWidgetTypes.Alerts, DashboardWidgetTypes.AlertsGauge, DashboardWidgetTypes.Wireless },
            true, 0, false));

        foreach (var kind in new[] { DashboardWidgetTypes.DeviceStatus, DashboardWidgetTypes.Alerts, DashboardWidgetTypes.AlertsGauge, DashboardWidgetTypes.Wireless })
        {
            Assert.True(catalog.Single(entry => entry.WidgetType == kind).IsAvailable, kind);
        }
    }

    [Fact]
    public async Task Counts_animate_only_when_LibreNMS_changed_them_not_on_first_load_or_a_new_spotlight()
    {
        var fixture = new Fixture();
        using var status = fixture.Status(SpotlightTarget.Group(5, "North site"));
        using var gauge = fixture.Gauge();
        fixture.PollDevices();
        fixture.PollAlerts(new Alert { Id = 1, DeviceId = 1, SeverityText = "critical", StateValue = 1 });
        await fixture.Settled();
        Assert.False(status.AnimatesValues);
        Assert.False(gauge.AnimatesValues);

        fixture.PollDevices();
        fixture.PollAlerts();
        await fixture.Settled();
        Assert.True(status.AnimatesValues);
        Assert.True(gauge.AnimatesValues);
    }

    [Fact]
    public async Task A_refresh_before_the_first_poll_leaves_that_poll_as_the_first_load()
    {
        var fixture = new Fixture();
        using var widget = fixture.Alerts();
        widget.Reload();
        await fixture.Settled();
        fixture.PollAlerts(new Alert { Id = 1, DeviceId = 1, SeverityText = "critical", StateValue = 1 });
        await fixture.Settled();
        Assert.Single(widget.Alerts);
        Assert.False(widget.AnimatesValues);
    }

    [Fact]
    public async Task An_acknowledged_row_in_the_alerts_widget_shows_its_state_before_it_leaves()
    {
        var fixture = new Fixture();
        using var widget = fixture.Alerts();
        widget.IncludeAcknowledged = false;
        var changes = new List<ListChange>();
        widget.Motion.Changed += changes.Add;
        Alert At(int state) => new() { Id = 1, DeviceId = 1, RuleId = 1, SeverityText = "critical", StateValue = state };

        fixture.PollAlerts(At(1));
        await fixture.Settled();
        Assert.Empty(changes);

        fixture.PollAlerts(At(2));
        await fixture.Settled();
        var row = Assert.Single(widget.Alerts);
        Assert.Equal(AlertState.Acknowledged, row.State);
        Assert.NotNull(row.StateChange);
        Assert.Equal((0, 1), (widget.CriticalCount, widget.AcknowledgedCount));

        widget.EndLinger();
        Assert.Empty(widget.Alerts);
        Assert.Contains(row, changes[^1].Removed);

        // Bringing them back is the filter's doing, so nothing is animated.
        changes.Clear();
        widget.IncludeAcknowledged = true;
        Assert.Single(widget.Alerts);
        Assert.Empty(changes);
    }

    private sealed class Fixture
    {
        private readonly AppSettings _settings = new();
        private readonly SettingsStoreStub _store;
        private readonly DeviceMonitor _devices;
        private readonly AlertMonitor _alerts;
        private readonly IFleetPorts _fleetPorts;
        private readonly IDeviceCache _cache;

        public Fixture()
        {
            _store = new SettingsStoreStub(_settings);
            Layout = new DashboardLayoutService(_store);
            var groups = Proxy<IDeviceGroupsApi>((method, args) => method.Name switch
            {
                nameof(IDeviceGroupsApi.ListAsync) => Task.FromResult<IReadOnlyList<DeviceGroup>>(new[]
                {
                    new DeviceGroup { Id = 5, Name = "North site" }, new DeviceGroup { Id = 6, Name = "South site" },
                    new DeviceGroup { Id = 8, Name = "Spare" }, new DeviceGroup { Id = 9, Name = "Restricted" },
                }),
                nameof(IDeviceGroupsApi.GetMemberDeviceIdsAsync) => ReadMembers((int)args![0]!),
                _ => throw new NotSupportedException(method.Name),
            });
            var locations = Proxy<ILocationsApi>((_, _) => Task.FromResult<IReadOnlyList<Location>>(new[] { new Location { Id = 7, Name = "Leeds" } }));
            var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
            {
                "get_DeviceGroups" => groups,
                "get_Locations" => locations,
                _ => throw new NotSupportedException(method.Name),
            });
            _cache = Proxy<IDeviceCache>((method, args) => method.Name switch
            {
                "get_IsLoaded" => true,
                "get_All" => Fleet,
                nameof(IDeviceCache.Get) => Fleet.FirstOrDefault(d => d.DeviceId == (int)args![0]!),
                nameof(IDeviceCache.EnsureCurrentAsync) => Task.CompletedTask,
                _ => throw new NotSupportedException(method.Name),
            });
            _fleetPorts = Proxy<IFleetPorts>((_, _) => Task.FromResult<IReadOnlyList<Port>>(Ports));

            var offline = Proxy<IConnectionState>((_, _) => false);
            var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
            _alerts = new AlertMonitor(client, offline, _store, null!, _cache, NullLogger<AlertMonitor>.Instance);
            _devices = new DeviceMonitor(client, offline, _store, _cache, _alerts, activity, NullLogger<DeviceMonitor>.Instance);
            Resolver = new SpotlightResolver(client);
            Services = new WidgetSpotlightServices(_cache, client, _store, Resolver, NullLogger.Instance);
        }

        public DashboardLayoutService Layout { get; }

        public SpotlightResolver Resolver { get; }

        public WidgetSpotlightServices Services { get; }

        public Dictionary<int, int[]> Members { get; } = new() { [5] = new[] { 1, 2 }, [6] = new[] { 2, 3, 4 }, [8] = Array.Empty<int>() };

        public bool FailMembers { get; set; }

        public List<Port> Ports { get; } = new();

        public DashboardWidget Add(string kind, params SpotlightTarget[] spotlight)
        {
            var model = new DashboardWidget { WidgetType = kind, Title = kind, Spotlight = spotlight.ToList() };
            _settings.DashboardWidgets.Add(model);
            return Layout.Widgets.Single(widget => widget.Id == model.Id);
        }

        public DeviceStatusWidgetViewModel Status(params SpotlightTarget[] spotlight)
            => new(Layout, Add(DashboardWidgetTypes.DeviceStatus, spotlight), _devices, null!, Services);

        public AlertsGaugeWidgetViewModel Gauge(params SpotlightTarget[] spotlight)
            => new(Layout, Add(DashboardWidgetTypes.AlertsGauge, spotlight), _alerts, null!, Services);

        public AlertsWidgetViewModel Alerts(params SpotlightTarget[] spotlight)
            => new(Layout, Add(DashboardWidgetTypes.Alerts, spotlight), _alerts, Proxy<ISessionService>((_, _) => null), _store, _cache, null!, Services);

        public TopInterfacesWidgetViewModel TopInterfaces(params SpotlightTarget[] spotlight)
            => new(Layout, Add(DashboardWidgetTypes.TopInterfaces, spotlight), _fleetPorts, _cache, _store, _devices, NullLogger.Instance, _ => { }, Services);

        public void PollDevices() => Raise(_devices, new DevicePollResult { Succeeded = true, Devices = Fleet, CompletedAt = DateTimeOffset.Now });

        public void PollAlerts(params Alert[] alerts) => Raise(_alerts, new AlertPollResult
        {
            Succeeded = true, Alerts = alerts, Changes = Array.Empty<AlertChange>(), CompletedAt = DateTimeOffset.Now, IsFirstPoll = false,
        });

        /// <summary>Everything here completes at once, but through a few awaits - let them run.</summary>
        public async Task Settled()
        {
            for (var i = 0; i < 8; i++)
            {
                await Task.Yield();
            }
        }

        private Task<IReadOnlyList<int>> ReadMembers(int groupId)
        {
            if (groupId == 9)
            {
                throw new LibreNmsApiException("Forbidden", HttpStatusCode.Forbidden);
            }

            if (FailMembers)
            {
                throw new LibreNmsApiException("Unavailable", HttpStatusCode.ServiceUnavailable);
            }

            return Task.FromResult<IReadOnlyList<int>>(Members.GetValueOrDefault(groupId, Array.Empty<int>()));
        }

        /// <summary>The monitors poll on a background loop; raise their event directly instead.</summary>
        private static void Raise<T>(object monitor, T result)
        {
            var field = monitor.GetType().GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((EventHandler<T>?)field.GetValue(monitor))?.Invoke(monitor, result);
        }
    }

    private sealed class SettingsStoreStub(AppSettings settings) : ISettingsStore
    {
        public AppSettings Current { get; private set; } = settings;

        public event EventHandler<AppSettings>? Changed;

        public AppSettings Load() => Current;

        public void Save() => Changed?.Invoke(this, Current);

        public void SaveQuietly()
        {
        }

        public void Replace(AppSettings settings) => Current = settings;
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
