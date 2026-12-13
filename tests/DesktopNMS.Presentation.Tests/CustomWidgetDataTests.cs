using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class CustomWidgetDataTests
{
    private readonly DeviceCache _devices = new(null!, null!, NullLogger<DeviceCache>.Instance);
    private readonly Membership _groups = new();

    public CustomWidgetDataTests()
    {
        _devices.UpdateFrom([
            new Device { DeviceId = 1, Hostname = "edge-01", Display = "West", Location = "HQ", Os = "ios" },
            new Device { DeviceId = 2, Hostname = "core", Location = "HQ", Os = "eos" },
            new Device { DeviceId = 3, Hostname = "edge-02", Location = "Depot", Os = "IOS" },
            new Device { DeviceId = 4, Hostname = "edge-03", Location = "HQ", Os = "ios" },
        ]);
    }

    [Fact]
    public void Honeycomb_pages_all_matching_readings_with_units_and_worst_first()
    {
        var definition = new CustomWidgetDefinition("sensors", "honeycomb", "current", "any", "", "", "", "HQ", 1, "dbm");
        Sensor[] readings = [
            new() { DeviceId = 1, Description = "Transmit", SensorClass = "dbm", Current = -2.5 },
            new() { DeviceId = 1, SensorClass = "temperature", Current = 90 },
            new() { DeviceId = 3, SensorClass = "dbm", Current = -3 },
            new() { DeviceId = 2, Description = "Receive", SensorClass = "dbm", Current = -14, LimitLow = -12 },
        ];
        var first = CustomWidgetFields.Query(definition, _devices, _groups, [], readings, [], new AppSettings());
        Assert.Equal(2, first.Count);
        Assert.Equal(2, first.Pages);
        var critical = Assert.Single(first.Rows);
        Assert.Equal(AlertSeverity.Critical, critical.Severity);
        Assert.Equal(2, critical.DeviceId);
        Assert.Equal("-14 dBm", critical.Value);
        Assert.Contains("Receive", critical.Description);
        var last = CustomWidgetFields.Query(definition, _devices, _groups, [], readings, [], new AppSettings(), page: 9);
        Assert.Equal(1, last.Page);
        Assert.Equal(first.Summary, last.Summary);
        Assert.Equal(1, Assert.Single(last.Rows).DeviceId);
    }

    [Fact]
    public void Honeycomb_distinguishes_maintenance_and_disabled_from_unreachable_devices()
    {
        _devices.UpdateFrom([
            new Device { DeviceId = 1, Disabled = true },
            new Device { DeviceId = 2, Disabled = false, Ignore = false, Status = false },
            new Device { DeviceId = 3, Disabled = false, Ignore = false, Status = false },
        ]);
        var definition = new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "", 10);
        var result = CustomWidgetFields.Query(definition, _devices, _groups, [], [], [], maintenance: new HashSet<int> { 3 });
        Assert.Equal("Down", result.Rows[0].Value);
        Assert.Contains("1 Maintenance", result.Summary);
        Assert.Contains("1 Disabled", result.Summary);
    }

    [Fact]
    public void Device_names_and_ids_are_alternatives_within_group_and_location()
    {
        var definition = new CustomWidgetDefinition("devices", "table", "name", "any", "", " EDGE, 2", "routers", "hq", 10);
        var result = CustomWidgetFields.Query(definition, _devices, _groups, [], [], []);
        Assert.Equal(["West", "core"], result.Rows.Select(row => row.Value));
    }

    [Theory]
    [InlineData(">", 1)]
    [InlineData(">=", 2)]
    [InlineData("<", 1)]
    [InlineData("<=", 2)]
    [InlineData("equals", 1)]
    public void Stat_counts_all_matching_readings_without_treating_missing_as_zero(string condition, int expected)
    {
        var definition = new CustomWidgetDefinition("sensors", "stat", "current", condition, "2.50", "", "", "", 1);
        Sensor[] sensors = [new() { Current = -10 }, new() { Current = 2.5 }, new() { Current = 12 }, new(), new() { Current = double.NaN }];
        Assert.Equal(expected, CustomWidgetFields.Query(definition, _devices, _groups, [], sensors, []).Count);
    }

    [Fact]
    public void Numeric_bars_rank_live_bit_rates_before_limiting_and_skip_deleted_ports()
    {
        var definition = new CustomWidgetDefinition("ports", "bars", "inbps", ">", "6", "", "", "", 2);
        Port[] ports = [new() { IfInOctetsRate = 1 }, new() { IfInOctetsRate = 3 }, new() { IfInOctetsRate = 6 },
            new() { IfInOctetsRate = 9, Deleted = true }];
        var result = CustomWidgetFields.Query(definition, _devices, _groups, [], [], ports);
        Assert.Equal(3, result.Count);
        Assert.Equal(["48", "24"], result.Rows.Select(row => row.Value));
        Assert.Equal([100d, 50d], result.Rows.Select(row => row.Percent));
    }

    [Fact]
    public void Text_bars_count_values_case_insensitively()
    {
        var definition = new CustomWidgetDefinition("devices", "bars", "os", "contains", "OS", "", "", "", 1);
        var bar = Assert.Single(CustomWidgetFields.Query(definition, _devices, _groups, [], [], []).Rows);
        Assert.Equal("ios", bar.Label);
        Assert.Equal("3", bar.Value);
    }

    [Fact]
    public void Alert_tiles_match_open_rule_names_without_recovered_alerts()
    {
        var definition = new CustomWidgetDefinition("alerts", "tiles", "name", "equals", "fan", "1", "", "", 10);
        Alert[] alerts = [new() { DeviceId = 1, RuleName = "Fan", StateValue = 1 },
            new() { DeviceId = 1, RuleName = "Fan", StateValue = 0 }, new() { DeviceId = 2, RuleName = "Fan", StateValue = 1 }];
        Assert.Equal("Fan", Assert.Single(CustomWidgetFields.Query(definition, _devices, _groups, alerts, [], []).Rows).Value);
    }

    [Theory]
    [InlineData(" Routers , SWITCHES ", " hq , missing ", "1,2,4")]
    [InlineData("Routers", " Depot , edge ", "1,3")]
    [InlineData("Edge, Routers", "HQ, Switches", "1,2")]
    [InlineData("", "HQ, Depot", "1,2,3,4")]
    [InlineData("", " hQ ", "1,2,4")]
    [InlineData("", "unknown, missing", "")]
    [InlineData("unknown, missing", "", "")]
    [InlineData("", ", ,", "")]
    [InlineData(" Edge, Switches ", "", "2")]
    [InlineData("", " Edge, Switches ", "2")]
    public void Ports_match_any_name_per_scope_and_require_both_scopes(string group, string location, string expected)
    {
        var definition = new CustomWidgetDefinition("ports", "tiles", "status", "any", "", "", group, location, 10);
        Port[] ports = [new() { DeviceId = 1 }, new() { DeviceId = 2 }, new() { DeviceId = 3 }, new() { DeviceId = 4 }];
        var result = CustomWidgetFields.Query(definition, _devices, _groups, [], [], ports);
        Assert.Equal(expected, string.Join(",", result.Rows.Select(row => row.DeviceId).Order()));
    }

    [Fact]
    public void Literal_location_wins_over_individual_names_and_group()
    {
        _devices.UpdateFrom([new Device { DeviceId = 1, Location = "Edge" }, new Device { DeviceId = 3, Location = "Edge, Switches" }]);
        var definition = new CustomWidgetDefinition("devices", "tiles", "name", "any", "", "", "", " edge, SWITCHES ", 10);
        Assert.Equal(3, Assert.Single(CustomWidgetFields.Query(definition, _devices, _groups, [], [], []).Rows).DeviceId);
    }

    [Fact]
    public void Scope_edits_and_group_changes_reuse_loaded_ports_and_stop_after_disposal()
    {
        var client = Proxy<ILibreNmsClient>();
        var session = Proxy<ISessionService>(method => method == "get_IsConnected" ? false : null);
        var settings = new AppSettings { PollIntervalSeconds = 60 };
        var store = Proxy<ISettingsStore>(method => method == "get_Current" ? settings : null);
        var activity = Proxy<IAppActivity>(method => method == "get_IsInBackground" ? false : null);
        using var alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>(), _devices, NullLogger<AlertMonitor>.Instance);
        using var devices = new DeviceMonitor(client, session, store, _devices, alerts, activity, NullLogger<DeviceMonitor>.Instance);
        using var sensors = new SensorMonitor(client, session, store, _devices, alerts, activity, NullLogger<SensorMonitor>.Instance);
        var ports = new Fleet();
        var definition = new CustomWidgetDefinition("ports", "stat", "status", "any", "", "", "", "HQ", 1);
        using var widget = new CustomWidgetViewModel(new DashboardLayoutService(store), definition.Create("Ports"), devices,
            alerts, sensors, _devices, ports, _groups, NullLogger.Instance, store);
        Assert.Equal(2, widget.Display.Count);
        Assert.False(_groups.Started);
        widget.SyncFrom((definition with { Location = "Edge" }).Create("Ports"));
        Assert.True(_groups.Started);
        Assert.Equal(1, widget.Display.Count);
        _groups.Change(false);
        Assert.Equal(0, widget.Display.Count);
        _groups.Change(true);
        Assert.Equal(1, widget.Display.Count);
        definition = definition with { Location = "", Group = "Routers" };
        widget.SyncFrom((definition with { Devices = "2" }).Create("Ports"));
        Assert.Equal(1, widget.Display.Count);
        _groups.Change(false);
        Assert.Equal(0, widget.Display.Count);
        Assert.Equal(1, ports.Loads);
        ports.Pending = new();
        widget.Reload();
        widget.Reload();
        Assert.Equal(2, ports.Loads);
        widget.SyncFrom((definition with { Source = "devices", Group = "" }).Create("Ports"));
        Assert.True(ports.Token.IsCancellationRequested);
        Assert.False(ports.Pending.Task.IsCanceled);
        Assert.Equal(4, widget.Display.Count);
        widget.Dispose();
        _groups.Change(true);
        widget.Reload();
        Assert.Equal(4, widget.Display.Count);
        Assert.Equal(2, ports.Loads);
    }

    [Theory]
    [InlineData("Routers", "")]
    [InlineData("", "Routers")]
    public void Reload_retries_failed_group_scopes_and_distinguishes_empty_membership(string group, string location)
    {
        IReadOnlyDictionary<int, IReadOnlyList<string>>? membership = null;
        var requests = 0;
        var api = Proxy<IDeviceGroupsApi>(method =>
        {
            if (method != nameof(IDeviceGroupsApi.GetMembershipByDeviceAsync)) return null;
            requests++;
            return membership == null ? throw new InvalidOperationException() : Task.FromResult(membership);
        });
        var client = Proxy<ILibreNmsClient>(method => method == "get_DeviceGroups" ? api : null);
        var connected = Proxy<ISessionService>(method => method == "get_IsConnected" ? true : null);
        var session = Proxy<ISessionService>(method => method == "get_IsConnected" ? false : null);
        var settings = new AppSettings { PollIntervalSeconds = 60 };
        var store = Proxy<ISettingsStore>(method => method == "get_Current" ? settings : null);
        var activity = Proxy<IAppActivity>(method => method == "get_IsInBackground" ? false : null);
        using var alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>(), _devices, NullLogger<AlertMonitor>.Instance);
        using var devices = new DeviceMonitor(client, session, store, _devices, alerts, activity, NullLogger<DeviceMonitor>.Instance);
        using var sensors = new SensorMonitor(client, session, store, _devices, alerts, activity, NullLogger<SensorMonitor>.Instance);
        var groups = new DeviceGroupMembershipService(client, connected, store, NullLogger<DeviceGroupMembershipService>.Instance);
        var definition = new CustomWidgetDefinition("devices", "stat", "name", "any", "", "", group, location, 1);
        using var widget = new CustomWidgetViewModel(new DashboardLayoutService(store), definition.Create("Devices"), devices,
            alerts, sensors, _devices, new Fleet(), groups, NullLogger.Instance, store);
        Assert.Equal("Could not refresh device groups.", widget.Display.Message);
        membership = new Dictionary<int, IReadOnlyList<string>>();
        widget.Reload();
        Assert.True(widget.Display.IsStat);
        Assert.Equal(0, widget.Display.Count);
        membership = new Dictionary<int, IReadOnlyList<string>> { [1] = ["Routers"] };
        widget.Reload();
        Assert.Equal(1, widget.Display.Count);
        membership = null;
        widget.Reload();
        Assert.Equal("Could not refresh device groups.", widget.Display.Message);
        widget.SyncFrom((definition with { Group = "", Location = "HQ" }).Create("Devices"));
        widget.Reload();
        Assert.Equal(3, widget.Display.Count);
        Assert.Equal(4, requests);
    }

    private sealed class Fleet : IFleetPorts
    {
        public int Loads { get; private set; }
        public TaskCompletionSource<IReadOnlyList<Port>>? Pending { get; set; }
        public CancellationToken Token { get; private set; }

        public Task<IReadOnlyList<Port>> GetAsync(bool refresh = false, CancellationToken cancellationToken = default)
        {
            Loads++;
            Token = cancellationToken;
            if (Pending != null) return Pending.Task.WaitAsync(cancellationToken);
            return Task.FromResult<IReadOnlyList<Port>>([new() { DeviceId = 1 }, new() { DeviceId = 2 }]);
        }
    }

    private sealed class Membership : IDeviceGroupMembershipService
    {
        public event EventHandler? Changed;
        public bool HasLoaded => true;
        public bool LastRefreshFailed => false;
        public bool Started { get; private set; }
        public IReadOnlyList<string> GroupNames => Enumerable.Range(1, 4).SelectMany(GroupsFor).Distinct().ToArray();
        private bool _active = true;
        public IReadOnlyList<string> GroupsFor(int deviceId) => !_active ? [] : deviceId switch
        {
            1 => ["Routers", "Edge"],
            2 => ["Routers", "Edge, Switches"],
            3 => ["Routers", "HQ"],
            4 => ["Switches"],
            _ => [],
        };
        public void EnsureStarted() => Started = true;
        public Task RefreshAsync() => Task.CompletedTask;
        public void Clear() => Change(false);
        public void Change(bool active)
        {
            _active = active;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<string, object?>? Handler { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler?.Invoke(method!.Name);
    }

    private static T Proxy<T>(Func<string, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
