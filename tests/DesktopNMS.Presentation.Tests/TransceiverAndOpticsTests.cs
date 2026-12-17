using System.Net;
using System.Reflection;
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
/// Device Details' Transceivers section (#754), the Health tab's optical
/// margin and the At-risk optics widget (#755), against synthetic modules
/// and readings.
/// </summary>
public sealed class TransceiverAndOpticsTests
{
    private const int Device = 7;

    [Fact]
    public async Task Modules_join_to_their_ports_and_readings_worst_first()
    {
        var section = await LoadedSection();

        Assert.True(section.ShowNav);
        Assert.True(section.IsSupported);
        Assert.Equal(new[] { "1/1/49", "1/1/15", "Port 1999 (not found)" }, section.Rows.Select(r => r.PortText));
        var lr4 = section.Rows[0];
        Assert.Equal(AlertSeverity.Critical, lr4.Severity);
        Assert.Equal("Up", lr4.LinkText);
        Assert.Equal("10 km", lr4.ReachText);
        Assert.Equal("1310 nm", lr4.WavelengthText);
        // The weakest lane's receive power, signed.
        Assert.Equal("-15.2 dBm", lr4.ReceiveText);
        Assert.Contains("1 critical", section.SummaryText);
        Assert.Contains("1 not linked to a port", section.SummaryText);
    }

    [Fact]
    public async Task A_multi_lane_module_groups_its_readings_by_lane()
    {
        var section = await LoadedSection();

        var lr4 = section.Rows.Single(r => r.PortText == "1/1/49");

        Assert.Equal(new[] { "Lane 1", "Lane 2", "Lane 3", "Lane 4" }, lr4.Lanes.Select(l => l.Title));
        Assert.Equal("Receive power", lr4.Lanes[0].Readings[0].Measurement);
        // A lane without a reading is kept, as no data.
        Assert.Equal("–", lr4.Lanes[3].Readings[0].ValueText);
        Assert.Equal("device_dbm", lr4.Lanes[0].Readings[0].GraphName);
    }

    [Fact]
    public async Task A_single_lane_module_lists_bias_power_and_units_without_lane_headings()
    {
        var section = await LoadedSection();

        var sr = section.Rows.Single(r => r.PortText == "1/1/15");

        var lane = Assert.Single(sr.Lanes);
        Assert.False(lane.HasTitle);
        Assert.Equal(new[] { "Bias current", "Receive power", "Transmit power" }, lane.Readings.Select(r => r.Measurement));
        Assert.Equal("0.034 A", lane.Readings[0].ValueText);
        Assert.Equal("Supported", sr.DiagnosticsText);
    }

    [Fact]
    public async Task A_module_without_a_listed_port_or_diagnostics_still_shows()
    {
        var section = await LoadedSection();

        var bare = section.Rows.Single(r => !r.IsLinked);

        Assert.Equal("No diagnostics", bare.StatusText);
        Assert.Equal("–", bare.LinkText);
        Assert.Equal("–", bare.VendorText);
        Assert.False(section.OpenPortCommand.CanExecute(bare));
    }

    [Fact]
    public async Task Readings_no_module_claims_are_listed_apart()
    {
        var section = await LoadedSection();

        Assert.True(section.HasUnmatched);
        Assert.Equal(new[] { 531 }, section.Unmatched.Select(r => r.Sensor.SensorId));
    }

    [Fact]
    public async Task Search_matches_port_vendor_model_and_serial()
    {
        var section = await LoadedSection();

        section.SearchText = "example0715";
        Assert.Equal(new[] { "1/1/15" }, section.Rows.Select(r => r.PortText));

        section.SearchText = "QSFP";
        Assert.Equal(new[] { "1/1/49" }, section.Rows.Select(r => r.PortText));

        section.SearchText = "nothing like it";
        Assert.True(section.ShowEmptyMessage);
        Assert.Equal("No transceiver matches your search.", section.EmptyMessageText);
    }

    [Fact]
    public async Task The_csv_has_the_shown_rows_with_signed_values_and_formula_text_neutralised()
    {
        var section = await LoadedSection(vendor: "=HYPERLINK(\"x\")");
        section.SearchText = "1/1/15";

        var csv = section.Csv.ToCsv();

        Assert.StartsWith("Port,Link,Status,Type,Vendor,Model,Serial number,Wavelength (nm),Reach (m),Connector,Lanes,Diagnostics,Receive power (dBm),Transmit power (dBm)", csv);
        Assert.Contains(",-3.2,-2.8", csv);
        Assert.Contains("'=HYPERLINK", csv);
        Assert.DoesNotContain("1/1/49", csv);
    }

    [Fact]
    public async Task An_older_server_hides_the_section_and_leaves_inventory_alone()
    {
        var section = Section(Client(transceivers: null));

        await section.LoadAsync();

        Assert.False(section.IsSupported);
        Assert.False(section.ShowNav);
        Assert.Empty(section.Rows);
    }

    [Fact]
    public async Task A_refused_request_keeps_the_section_to_say_why()
    {
        var section = Section(Client(transceivers: null, refuse: true));

        await section.LoadAsync();

        Assert.True(section.HasError);
        Assert.True(section.ShowNav);
    }

    [Fact]
    public async Task A_module_asked_for_before_loading_is_picked_once_it_loads()
    {
        var section = Section(Client(Modules()));
        section.Select(15);

        await section.LoadAsync();
        section.OnPortsLoaded(Ports());

        Assert.Equal("1/1/15", section.SelectedRow?.PortText);
    }

    [Fact]
    public async Task A_new_poll_updates_rows_in_place_rather_than_replacing_them()
    {
        var section = await LoadedSection();
        var row = section.Rows.Single(r => r.PortText == "1/1/15");
        section.SelectedRow = row;

        section.OnSensors(Items(FleetReadings().Where(s => s.DeviceId == Device)));

        Assert.Same(row, section.Rows.Single(r => r.PortText == "1/1/15"));
        Assert.Same(row, section.SelectedRow);
    }

    [Fact]
    public async Task A_jump_to_a_module_clears_the_search_and_one_that_cannot_match_is_dropped()
    {
        var section = await LoadedSection();
        section.SearchText = "QSFP";

        section.Select(15);
        Assert.Equal("1/1/15", section.SelectedRow?.PortText);
        Assert.Equal(string.Empty, section.SearchText);

        section.Select(77);
        section.SelectedRow = section.Rows.Single(r => r.PortText == "1/1/49");
        section.OnPortsLoaded(Ports());
        Assert.Equal("1/1/49", section.SelectedRow?.PortText);
    }

    [Fact]
    public async Task A_jump_on_a_device_with_no_modules_is_dropped_before_a_later_refresh()
    {
        var modules = new List<Transceiver>();
        var section = Section(Client(modules));
        await section.LoadAsync();

        section.Select(15);
        modules.AddRange(Modules());
        await section.LoadAsync();

        Assert.Null(section.SelectedRow);
    }

    [Fact]
    public async Task A_module_without_an_index_keeps_its_row_across_polls()
    {
        var modules = Modules();
        modules.Add(new Transceiver { Id = 30, DeviceId = Device, PortId = 1049, Type = "SFP-T" });
        var section = Section(Client(modules));
        await section.LoadAsync();
        var row = section.Rows.Single(r => r.Module.Transceiver.Id == 30);

        section.OnSensors(Items(FleetReadings().Where(s => s.DeviceId == Device)));

        Assert.Same(row, section.Rows.Single(r => r.Module.Transceiver.Id == 30));
    }

    [Fact]
    public async Task A_history_button_is_off_when_the_server_lists_no_such_graph()
    {
        var section = new TransceiversSectionViewModel(Device, Client(Modules()), NullLogger.Instance, CancellationToken.None, _ => { }, _ => { },
            name => name == "device_dbm");
        await section.LoadAsync();
        section.OnSensors(Items(FleetReadings().Where(s => s.DeviceId == Device)));
        var readings = section.Rows.Single(r => r.PortText == "Port 1015 (not found)").Readings;

        Assert.True(section.OpenGraphCommand.CanExecute(readings.Single(r => r.IsDbm && r.IsReceive)));
        Assert.False(section.OpenGraphCommand.CanExecute(readings.Single(r => r.Sensor.HasClass("current"))));
    }

    [Fact]
    public async Task A_jump_to_an_index_two_modules_share_picks_neither()
    {
        var modules = Modules();
        modules.Add(new Transceiver { Id = 24, DeviceId = Device, PortId = 1049, EntityPhysicalIndex = 15, Type = "SFP+SR" });
        var section = Section(Client(modules));
        await section.LoadAsync();
        section.OnPortsLoaded(Ports());

        section.Select(15);

        Assert.Null(section.SelectedRow);
    }

    [Fact]
    public void A_widget_whose_optics_report_no_values_says_so_with_the_count()
    {
        var widget = Widget();

        widget.ApplyPoll(Poll([Reading(514, 49, "1/1/49 Lane 4 RX Power", null)]), new AppSettings(), id => "sw");

        Assert.False(widget.ShowEmptyMessage);
        Assert.True(widget.ShowNoValues);
        Assert.True(widget.HasOptics);
        Assert.Contains("1 with no data", widget.SummaryText);
    }

    [Fact]
    public void A_reset_widget_keeps_nothing_from_the_last_session()
    {
        var widget = Widget();
        widget.ApplyPoll(Poll(FleetReadings()), new AppSettings(), id => "sw");

        widget.Reset();

        Assert.Empty(widget.Readings);
        Assert.True(widget.ShowLoading);
        Assert.Equal(0, widget.CriticalCount);
    }

    [Fact]
    public void Overridden_limits_are_not_counted_as_missing()
    {
        var settings = new AppSettings { OverrideSensorLimitsWithAppThresholds = true };
        var category = new SensorCategoryViewModel(Proxy<IWindowService>((_, _) => null), SensorCategoryRegistry.Resolve("dbm")!.Thresholds, " dBm", "none", showsHeadroom: true);

        category.Apply([Reading(1, 15, "1/1/15 RX Power", -3.0)], id => "sw-01", null, settings);

        Assert.False(category.HasCoverageText);
    }

    [Fact]
    public void A_dbm_reading_says_how_far_it_is_from_its_limit()
    {
        var settings = new AppSettings();
        var sensor = Reading(512, 49, "1/1/49 Lane 2 RX Power", -11.1);

        var row = new SensorItemViewModel(sensor, "sw-01", null, SensorCategoryRegistry.Resolve("dbm")!.Thresholds(settings, sensor), " dBm", settings);

        Assert.Equal(-0.7, row.Headroom!.Value, 6);
        Assert.Equal(0.7.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " dB past limit", row.HeadroomText);
    }

    [Fact]
    public void The_health_dbm_list_orders_by_margin_within_a_status_and_says_what_only_app_thresholds_judge()
    {
        var settings = new AppSettings();
        var category = new SensorCategoryViewModel(Proxy<IWindowService>((_, _) => null), SensorCategoryRegistry.Resolve("dbm")!.Thresholds, " dBm", "none", showsHeadroom: true);

        category.Apply(
            [
                Reading(1, 15, "1/1/15 RX Power", -3.0),
                Reading(2, 16, "1/1/16 RX Power", -9.9),
                Reading(3, 17, "1/1/17 RX Power", -6.0, ownLimits: false),
            ],
            id => "sw-01", null, settings);

        // All OK, least margin first: -9.9 is 0.5 dB above its -10.4 warning, -3 is 2 dB under its -1 one, and -6 is 6.5 dB above the app's -12.5.
        Assert.Equal(new[] { 2, 1, 3 }, category.Sensors.Select(s => s.SensorId));
        Assert.Equal("1 reading has no limits of its own, so the app's thresholds judge it", category.CoverageText);
    }

    [Fact]
    public void The_widget_lists_at_risk_optics_then_the_nearest_healthy_ones_and_opens_the_module()
    {
        (int Device, int? Module)? opened = null;
        var widget = Widget((device, module) => opened = (device, module));

        widget.ApplyPoll(Poll(FleetReadings()), new AppSettings(), id => "sw-0" + id);

        Assert.Equal(new[] { 513, 512, 502 }, widget.Readings.Take(3).Select(r => r.Reading.Sensor.SensorId));
        Assert.Equal(1, widget.CriticalCount);
        Assert.Equal(1, widget.WarningCount);
        Assert.Contains("with no data", widget.SummaryText);
        Assert.DoesNotContain(widget.Readings, r => r.Severity == AlertSeverity.Unknown);

        widget.OpenCommand.Execute(widget.Readings[0]);
        Assert.Equal((Device, (int?)49), opened);
    }

    [Fact]
    public void After_a_failed_refresh_the_widget_keeps_its_readings_and_says_how_old_they_are()
    {
        var widget = Widget();

        widget.ApplyPoll(new SensorPollResult
        {
            Succeeded = false,
            Sensors = FleetReadings(),
            CompletedAt = DateTimeOffset.Now,
            ObservedAt = DateTimeOffset.Now.AddMinutes(-10),
            ErrorMessage = "timed out",
        }, new AppSettings(), id => "sw");

        Assert.True(widget.HasReadings);
        Assert.StartsWith("Couldn't refresh. Showing readings from", widget.NoticeText);
    }

    [Fact]
    public void An_account_that_cannot_read_sensors_is_told_so_not_shown_an_empty_fleet()
    {
        var widget = Widget();

        widget.ApplyPoll(SensorPollResult.Failed("denied", isPermissionDenied: true), new AppSettings(), id => "sw");

        Assert.False(widget.HasReadings);
        Assert.False(widget.ShowEmptyMessage);
        Assert.Equal("This account can't read sensors, so optical readings can't be shown.", widget.NoticeText);
    }

    [Fact]
    public void The_dashboard_feeds_the_widget_and_offers_it_in_the_picker()
    {
        var widgets = new List<DashboardWidget>
        {
            new() { WidgetType = AtRiskOpticsWidgetViewModel.Kind, Title = "At-risk optics", Column = 0, Row = 0, ColumnSpan = 10, RowSpan = 7 },
        };
        var settings = new AppSettings { PollIntervalSeconds = 15, DashboardWidgets = widgets };
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        using var alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
        using var deviceMonitor = new DeviceMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
        using var sensorMonitor = new SensorMonitor(client, session, store, cache, alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
        using var vm = new DashboardViewModel(sensorMonitor, session, store, cache, Proxy<IWindowService>((_, _) => null), new DashboardLayoutService(store),
            alertMonitor, deviceMonitor, client, Proxy<IFleetPorts>((_, _) => null), Proxy<IGraylogApi>((m, _) => m.Name == "get_IsConfigured" ? false : null),
            Proxy<IUnimusApi>((m, _) => m.Name == "get_IsConfigured" ? false : null), NullLogger<DashboardViewModel>.Instance);

        vm.ApplyPollResult(Poll(FleetReadings()));

        var widget = Assert.IsType<AtRiskOpticsWidgetViewModel>(Assert.Single(vm.Widgets));
        Assert.Equal(1, widget.CriticalCount);
        Assert.Equal("At-risk optics", WidgetCapability.For(AtRiskOpticsWidgetViewModel.Kind)!.Name);
    }

    // ------------------------------------------------------------ helpers

    private static async Task<TransceiversSectionViewModel> LoadedSection(string vendor = "Example Optics")
    {
        var section = Section(Client(Modules(vendor)));
        await section.LoadAsync();
        section.OnPortsLoaded(Ports());
        section.OnSensors(Items(FleetReadings().Where(s => s.DeviceId == Device)));
        return section;
    }

    private static TransceiversSectionViewModel Section(ILibreNmsClient client) =>
        new(Device, client, NullLogger.Instance, CancellationToken.None, _ => { }, _ => { });

    private static IReadOnlyList<SensorItemViewModel> Items(IEnumerable<Sensor> sensors)
    {
        var settings = new AppSettings();
        return sensors.Select(s =>
        {
            var entry = SensorCategoryRegistry.Resolve(s.SensorClass);
            IThresholdEvaluator evaluator = entry?.Thresholds(settings, s)
                ?? new HybridThresholdEvaluator(default, new ThresholdBounds(s.LimitLow, s.LimitLowWarn, s.LimitHighWarn, s.LimitHigh), false);
            return new SensorItemViewModel(s, "sw-07", null, evaluator, entry?.UnitSuffix ?? (s.HasClass("current") ? " A" : string.Empty));
        }).ToList();
    }

    private static List<Transceiver> Modules(string vendor = "Example Optics") =>
    [
        new() { Id = 21, DeviceId = Device, PortId = 1015, EntityPhysicalIndex = 15, Type = "SFP+SR", Vendor = vendor, Model = "EX-SFP-10G-SR", Serial = "EXAMPLE0715", Distance = 300, Wavelength = 850, Connector = "LC", Channels = 1, Ddm = true },
        new() { Id = 22, DeviceId = Device, PortId = 1049, EntityPhysicalIndex = 49, Type = "QSFP28 100G LR4", Vendor = "Example Optics", Model = "EX-QSFP-100G-LR4", Serial = "EXAMPLE0749", Distance = 10000, Wavelength = 1310, Connector = "LC", Channels = 4, Ddm = true },
        new() { Id = 23, DeviceId = Device, PortId = 1999, EntityPhysicalIndex = 50, Type = "LC (SFP_LR)" },
    ];

    private static List<Port> Ports() =>
    [
        new() { PortId = 1015, DeviceId = Device, IfIndex = 15, IfName = "1/1/15", IfOperStatus = "up" },
        new() { PortId = 1049, DeviceId = Device, IfIndex = 49, IfName = "1/1/49", IfOperStatus = "up" },
    ];

    private static Sensor Reading(int id, int index, string description, double? current, bool ownLimits = true, int device = Device, string cls = "dbm") => new()
    {
        SensorId = id,
        DeviceId = device,
        SensorClass = cls,
        Description = description,
        Current = current,
        Group = "transceiver",
        EntityPhysicalIndex = index,
        EntityPhysicalIndexMeasured = "ports",
        LimitHigh = ownLimits ? (index == 15 ? 0 : 4.5) : null,
        LimitHighWarn = ownLimits ? (index == 15 ? -1 : 3.5) : null,
        LimitLow = ownLimits ? (index == 15 ? -16 : -14.4) : null,
        LimitLowWarn = ownLimits ? (index == 15 ? -15 : -10.4) : null,
    };

    /// <summary>A four-lane module with a critical and a warning lane, a single-lane SR with bias, a reading no module has, and another device's.</summary>
    private static List<Sensor> FleetReadings() =>
    [
        Reading(501, 15, "1/1/15 RX Power", -3.2),
        Reading(502, 15, "1/1/15 TX Power", -2.8),
        new() { SensorId = 503, DeviceId = Device, SensorClass = "current", Description = "1/1/15 TX Bias", Current = 0.0337, Group = "transceiver", EntityPhysicalIndex = 15, LimitHigh = 0.09, LimitHighWarn = 0.08, LimitLow = 0.001, LimitLowWarn = 0.002 },
        Reading(511, 49, "1/1/49 Lane 1 RX Power", -1.9),
        Reading(512, 49, "1/1/49 Lane 2 RX Power", -11.1),
        Reading(513, 49, "1/1/49 Lane 3 RX Power", -15.2),
        Reading(514, 49, "1/1/49 Lane 4 RX Power", null),
        Reading(531, 77, "1/1/77 RX Power", -40, ownLimits: false),
        Reading(551, 15, "1/1/15 RX Power", -6.0, ownLimits: false, device: 8),
    ];

    private static SensorPollResult Poll(IReadOnlyList<Sensor> sensors) => new()
    {
        Succeeded = true,
        Sensors = sensors,
        CompletedAt = DateTimeOffset.Now,
        ObservedAt = DateTimeOffset.Now,
    };

    private static AtRiskOpticsWidgetViewModel Widget(Action<int, int?>? open = null)
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        return new AtRiskOpticsWidgetViewModel(new DashboardLayoutService(store),
            new DashboardWidget { WidgetType = AtRiskOpticsWidgetViewModel.Kind, Title = "At-risk optics" }, open ?? ((_, _) => { }));
    }

    private static ILibreNmsClient Client(IReadOnlyList<Transceiver>? transceivers, bool refuse = false)
    {
        var devices = new Devices(transceivers, refuse);
        return Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Devices" ? devices : null);
    }

    private sealed class Devices(IReadOnlyList<Transceiver>? transceivers, bool refuse) : IDevicesApi
    {
        public Task<IReadOnlyList<Transceiver>?> GetTransceiversAsync(int deviceId, CancellationToken cancellationToken = default)
            => refuse
                ? throw new LibreNmsApiException("Insufficient permissions", HttpStatusCode.Forbidden, "Insufficient permissions")
                : Task.FromResult(transceivers);

        public Task<IReadOnlyList<Device>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Device?> GetAsync(string idOrHostname, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> IsUnderMaintenanceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> ScheduleMaintenanceAsync(int deviceId, DeviceMaintenanceRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AvailabilityWindow>> GetAvailabilityAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DeviceOutage>> GetOutagesAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InventoryEntry>> GetInventoryAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WirelessSensor>> GetWirelessSensorsAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> DiscoverAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AddDeviceResult> AddAsync(AddDeviceRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> DeleteAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateFieldsAsync(int deviceId, IReadOnlyDictionary<string, string?> fields, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RenameAsync(int deviceId, string newHostname, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
