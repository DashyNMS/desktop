using System.Net;
using System.Reflection;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Ports → All ports (#129) and Health → Wireless (#130).</summary>
public sealed class FleetPagesTests
{
    private readonly List<string> _opened = [];
    private readonly List<int> _asked = [];
    private readonly HashSet<int> _refused = [];
    private readonly Dictionary<int, IReadOnlyList<WirelessSensor>> _sensors = [];
    private readonly Dictionary<int, string[]> _groups = [];
    private List<Device> _devices = [];
    private IReadOnlyList<Port> _ports = [];
    private LibreNmsApiException? _error;
    private int _statisticsReads;
    private Task<IReadOnlyList<Device>>? _listing;
    private LibreNmsConnection _connection = new(new Uri("https://librenms.example.net/"), "token");
    private EventHandler? _stateChanged;

    [Fact]
    public void Ports_with_errors_come_first_then_down_ones_then_the_busiest()
    {
        LoadPorts();
        var vm = Ports();

        vm.OnShown();

        Assert.Equal(["sw-a Gi1", "sw-a Gi2", "sw-down Gi1", "sw-b Gi1", "sw-a Gi3", "sw-a Gi4"], Shown(vm));
        Assert.Equal(["Up · errors", "Down", "Device down", "Up", "Up", "Disabled"], vm.PortsView.OfItems<FleetPortItemViewModel>().Select(p => p.StatusText));
        Assert.Equal("6 ports on 3 devices · 2 up · 2 down · 1 with errors · 1 other", vm.SummaryText);
        Assert.Equal([6, 2, 2, 1, 1], vm.States.Options.Select(o => o.Count));
        Assert.Equal("6 shown", vm.StatusBarText);
    }

    [Fact]
    public void A_port_shows_its_figures_and_never_a_made_up_zero()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();

        var errored = Row(vm, "sw-a", "Gi1");
        Assert.Equal(("1 Gbps", "556 Mbps", "80 Mbps", "56%", "3.5/s"), (errored.SpeedText, errored.InText, errored.OutText, errored.UsedText, errored.ErrorsText));
        Assert.Equal("In 3.5/s, out 0", errored.ErrorsToolTip);
        Assert.Equal("uplink", errored.Description);

        // LibreNMS keeps the last rates of a port that has gone down, and of a device it can't reach.
        var down = Row(vm, "sw-a", "Gi2");
        Assert.Equal(("–", "–", "–", "0"), (down.InText, down.OutText, down.UsedText, down.ErrorsText));
        var unreachable = Row(vm, "sw-down", "Gi1");
        Assert.Equal(("–", "–", "–", "–"), (unreachable.InText, unreachable.OutText, unreachable.UsedText, unreachable.ErrorsText));

        // Up without error readings isn't called healthy.
        var unread = Row(vm, "sw-a", "Gi3");
        Assert.False(unread.IsUp);
        Assert.Equal(("Up", "–", "LibreNMS has no error readings for this port"), (unread.StatusText, unread.ErrorsText, unread.StatusToolTip));
    }

    [Theory]
    [InlineData(0, "0 bps")]
    [InlineData(1_250_000_000, "1.25 Gbps")]
    [InlineData(124_999, "125 kbps")]
    [InlineData(999_700, "1 Mbps")]
    [InlineData(45_670_000, "45.7 Mbps")]
    public void Traffic_is_three_figures(double bps, string expected) =>
        Assert.Equal(expected, new FleetPortItemViewModel(Port(1, 1, "Gi1", bpsIn: bps), Device(1, "sw"), DeviceNameStyle.Hostname, []).InText);

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void A_port_nobody_watches_is_not_called_down(bool ignored, bool portDisabled, bool deviceDisabled)
    {
        var port = Port(1, 1, "Gi1", oper: "down");
        (port.Ignore, port.Disabled) = (ignored, portDisabled);
        var device = Device(1, "sw", up: false);
        device.Disabled = deviceDisabled;

        var row = new FleetPortItemViewModel(port, device, DeviceNameStyle.Hostname, []);

        Assert.Equal((PortCondition.NotMonitored, "Not monitored"), (row.Condition, row.StatusText));
        Assert.Equal("–", row.ErrorsText);
    }

    [Fact]
    public void Chips_search_group_and_location_narrow_the_ports()
    {
        LoadPorts();
        _groups[2] = ["Branch"];
        var vm = Ports();
        vm.OnShown();

        vm.States.Options.Single(o => o.Choice == PortStateChoice.Up).IsSelected = true;
        Assert.Equal(["sw-b Gi1", "sw-a Gi3"], Shown(vm));
        Assert.Equal("2 of 6 shown", vm.StatusBarText);

        vm.SearchText = "UPLINK";
        Assert.True(vm.LoadState.IsNoMatches);

        vm.ClearFiltersCommand.Execute(null);
        vm.SearchText = "uplink";
        Assert.Equal(["sw-a Gi1"], Shown(vm));
        vm.SearchText = "sw-b.example.net";
        Assert.Equal(["sw-b Gi1"], Shown(vm));
        vm.ClearFiltersCommand.Execute(null);

        // The chips say how many rows each would show within the group.
        vm.Scope.SelectedGroup = vm.Scope.Groups.Single(g => g.GroupName == "Branch");
        Assert.Equal(["sw-b Gi1"], Shown(vm));
        Assert.Equal([1, 1, 0, 0, 0], vm.States.Options.Select(o => o.Count));

        vm.ClearFiltersCommand.Execute(null);
        vm.Scope.SelectedLocation = vm.Scope.Locations.Single(l => l.GroupName == "Leeds");
        Assert.Equal(5, vm.PortsView.Count);
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasAnyFilterApplied);
        Assert.Equal(6, vm.PortsView.Count);
    }

    [Fact]
    public void The_chosen_port_shows_its_graphs_and_survives_a_refresh_and_a_search()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();
        Assert.False(vm.PortGraphs.HasPort);

        vm.Selected = Row(vm, "sw-a", "Gi1");
        Assert.True(vm.PortGraphs.HasPort);
        Assert.Equal(("Gi1", " on sw-a · uplink"), (vm.PortGraphs.Title, vm.PortGraphs.Subtitle));

        vm.RefreshCommand.Execute(null);
        Assert.Same(Row(vm, "sw-a", "Gi1"), vm.Selected);

        vm.SearchText = "sw-b";
        Assert.Equal("Gi1", vm.PortGraphs.Title);
        Assert.True(vm.PortGraphs.HasPort);

        // Gone from LibreNMS, so there's nothing left to graph.
        _ports = _ports.Where(p => p.PortId != 1).ToList();
        vm.RefreshCommand.Execute(null);
        Assert.Null(vm.Selected);
        Assert.False(vm.PortGraphs.HasPort);
    }

    [Fact]
    public void A_device_that_goes_down_takes_its_ports_figures_with_it()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();
        vm.Selected = Row(vm, "sw-a", "Gi1");
        var values = vm.PortGraphs.Graphs[0].Facts;
        Assert.DoesNotContain("down", values.Message ?? string.Empty);

        // The page reads the device list itself, so it shows on the next refresh.
        _devices = _devices.Select(d => d.DeviceId == vm.Selected.DeviceId ? Device(d.DeviceId, "sw-a", up: false) : d).ToList();
        vm.RefreshCommand.Execute(null);

        Assert.Equal(("Device down", "–", "–"), (vm.Selected.StatusText, vm.Selected.InText, vm.Selected.ErrorsText));
        Assert.Equal("The device is down, so there are no current values.", values.Message);

        // Even one that is switched off, whose own status stands.
        Assert.Equal("–", Row(vm, "sw-a", "Gi4").ErrorsText);
    }

    [Fact]
    public void Values_under_the_graphs_are_read_again_with_each_refresh()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();
        vm.Selected = Row(vm, "sw-b", "Gi1");
        Assert.Equal(1, _statisticsReads);

        vm.RefreshCommand.Execute(null);
        Assert.Equal(2, _statisticsReads);

        // Nothing newer to read for a search, or another size of graph.
        vm.SearchText = "sw-b";
        vm.PortGraphs.SetCanvas(800, 150);
        Assert.Equal(2, _statisticsReads);
    }

    [Fact]
    public async Task A_failure_by_a_device_nobody_knows_to_be_wireless_is_told_apart()
    {
        List<Device> fleet = [Device(1, "sw-a", os: "ios"), Device(2, "sw-b", os: "eos")];
        var reader = new WirelessReader(Client(), NullLogger.Instance);
        _refused.Add(2);
        Assert.True((await reader.ReadAsync(fleet)) is { Error: not null, IsUncertain: true });

        // Only the one that failed is asked again, and it still says nothing about the rest.
        Assert.True((await reader.ReadAsync(fleet)) is { Error: not null, IsUncertain: true });

        reader.Forget();
        _refused.Add(1);
        Assert.True((await reader.ReadAsync(fleet)) is { Error: not null, IsUncertain: false });
    }

    [Fact]
    public void A_row_opens_its_port_or_its_device()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();
        var row = Row(vm, "sw-b", "Gi1");

        vm.OpenPortCommand.Execute(row);
        vm.OpenDeviceCommand.Execute(row);

        Assert.Equal(["ShowDevicePort 2 5", "ShowDeviceDetail 2"], _opened);
    }

    [Fact]
    public void A_port_says_what_it_is_connected_to_and_opens_it()
    {
        LoadPorts();
        _neighbourLinks = [Link(1, "sw-b", "Gi1"), Link(1, "phone", "eth0"), Link(1, "old-sw", active: false), Link(2, "printer", active: false)];
        var vm = Ports();
        vm.OnShown();

        // One that has gone is only worth naming where nothing has taken its place.
        var uplink = Row(vm, "sw-a", "Gi1");
        Assert.Equal(("phone +1", "phone · eth0\nsw-b · Gi1"), (uplink.ConnectedText, uplink.ConnectedToolTip));
        var gone = Row(vm, "sw-a", "Gi2");
        Assert.Equal(("Was printer", "LibreNMS no longer sees this here:\nprinter", ""), (gone.ConnectedText, gone.ConnectedToolTip, gone.ConnectedNames));
        var empty = Row(vm, "sw-b", "Gi1");
        Assert.Equal((false, "", ""), (empty.HasNeighbour, empty.ConnectedText, empty.ConnectedNote));

        vm.SearchText = "PHONE";
        Assert.Equal(["sw-a Gi1"], Shown(vm));

        vm.OpenNeighbourCommand.Execute(empty);
        Assert.Empty(_opened);
        vm.OpenNeighbourCommand.Execute(uplink);
        Assert.StartsWith("ShowNeighbour Neighbour { Name = phone", Assert.Single(_opened));
    }

    [Fact]
    public void Ports_still_show_when_what_they_are_connected_to_cannot_be_read()
    {
        LoadPorts();
        _neighbourLinks = null;
        var vm = Ports();
        vm.OnShown();

        Assert.Equal(6, vm.PortsView.Count);
        Assert.Equal(PageProblem.None, vm.Problem);
        Assert.Equal(("Unknown", "Unknown"), (vm.Ports[0].ConnectedNote, vm.Ports[0].ConnectedNames));
    }

    [Fact]
    public void Another_server_never_shows_the_last_ones_neighbours()
    {
        LoadPorts();
        var vm = Ports();
        vm.OnShown();
        vm.RefreshCommand.Execute(null);

        _connection = new(new Uri("https://other.example.net/"), "token");
        _stateChanged!(this, EventArgs.Empty);
        vm.RefreshCommand.Execute(null);
        vm.RefreshCommand.Execute(null);

        Assert.Equal([false, false, true, false], _linkReads);
    }

    [Fact]
    public void Ports_export_as_numbers()
    {
        LoadPorts();
        _neighbourLinks = [Link(1, "sw-b"), Link(1, "phone")];
        var vm = Ports();
        vm.OnShown();
        vm.SearchText = "uplink";

        Assert.Equal("Up · errors,sw-a,Gi1,uplink,phone; sw-b,1000000000,555680000,80000000,55.568,3.5,0,Leeds", vm.Csv.ToCsv().Split('\n')[1].Trim());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public void A_failed_first_load_says_why(HttpStatusCode code, bool notAllowed)
    {
        _devices = [Device(1, "wlc", os: "arubaos")];
        _error = new LibreNmsApiException("no", code);

        foreach (var vm in new RefreshingPageViewModel[] { Ports(), Wireless() })
        {
            vm.OnShown();

            Assert.Equal((notAllowed, !notAllowed, false, false), (vm.ShowNotAllowed, vm.ShowFailed, vm.ShowServerTooOld, vm.ShowEmpty));
        }
    }

    [Fact]
    public void What_the_last_server_had_does_not_hide_the_new_ones_wireless_devices()
    {
        // Leaves while the old server is still listing its devices, whose APs report nothing.
        var listing = new TaskCompletionSource<IReadOnlyList<Device>>();
        _listing = listing.Task;
        var vm = Wireless();
        vm.OnShown();
        _connection = new LibreNmsConnection(new Uri("https://other.example.net/"), "token");
        _stateChanged?.Invoke(this, EventArgs.Empty);
        listing.SetResult([Device(1, "old-ap", os: "arubaos")]);
        Assert.Empty(vm.Devices);

        _listing = null;
        LoadWireless();
        _devices = _devices.Take(2).Select(d => Device(d.DeviceId, "ap", os: "arubaos")).ToList();
        vm.RefreshCommand.Execute(null);

        Assert.Equal(2, vm.Devices.Count);
    }

    [Fact]
    public void Another_servers_rows_go_at_once()
    {
        LoadPorts();
        LoadWireless();
        var (ports, wireless) = (Ports(), Wireless());
        ports.OnShown();
        wireless.OnShown();
        ports.Selected = ports.Ports[0];
        wireless.Selected = wireless.Devices[0];

        _connection = new LibreNmsConnection(new Uri("https://other.example.net/"), "token");
        _stateChanged?.Invoke(this, EventArgs.Empty);

        Assert.Empty(ports.Ports);
        Assert.False(ports.PortGraphs.HasPort);
        Assert.Empty(wireless.Devices);
        Assert.False(wireless.HasSelection);
        Assert.Null(wireless.Graph);
    }

    [Fact]
    public void Wireless_devices_that_need_a_look_come_first()
    {
        LoadWireless();
        var vm = Wireless();

        vm.OnShown();

        Assert.Equal(["ap-down", "ap-weak", "ap-warm", "wlc", "ap-ok"], ShownWireless(vm));
        Assert.Equal(["Down", "Below limit", "Above limit", "Up", "Up"], vm.DevicesView.OfItems<WirelessDeviceItemViewModel>().Select(d => d.StateText));
        Assert.Equal("5 wireless devices · 29 APs · 167 clients · 1 down · 2 outside their limits", vm.SummaryText);
        Assert.Equal((5, 1, 2), (vm.AllCount, vm.DownCount, vm.OutsideLimitsCount));

        var controller = vm.Devices.Single(d => d.Name == "wlc");
        Assert.Equal(("29", "131", "–"), (controller.ApsText, controller.ClientsText, controller.SignalText));
        var warm = vm.Devices.Single(d => d.Name == "ap-warm");
        Assert.Equal((true, false), (warm.IsWarning, warm.IsCritical));
    }

    [Fact]
    public void The_signal_is_the_weakest_received_never_what_the_radio_sends()
    {
        var row = Row(Sensor("power", -60, "5 GHz"), Sensor("power", -79, "2.4 GHz"), Sensor("power", 20, "Power"), Sensor("power", -90, "Tx power"));
        Assert.Equal(("-79 dBm", "The weakest signal it reports: 2.4 GHz"), (row.SignalText, row.SignalToolTip));

        Assert.Equal("-50 dBm", Row(Sensor("power", -79, "a"), Sensor("rssi", -50, "b")).SignalText);
        Assert.Equal("–", Row(Sensor("power", 20, "Power")).SignalText);

        static WirelessDeviceItemViewModel Row(params WirelessSensor[] sensors) => new(Device(1, "ap"), sensors, DeviceNameStyle.Hostname);
    }

    [Fact]
    public void Only_devices_that_could_have_wireless_readings_are_asked_again()
    {
        LoadWireless();
        _devices.AddRange([Device(20, "sw-1", os: "ios"), Device(21, "sw-2", os: "ios"), Device(22, "sw-3", os: "ios")]);
        var vm = Wireless();
        vm.OnShown();
        Assert.Contains(20, _asked);
        Assert.DoesNotContain(21, _asked);

        _asked.Clear();
        vm.RefreshCommand.Execute(null);

        Assert.Equal([1, 2, 3, 4, 5], _asked.Order());
    }

    [Fact]
    public void A_wireless_device_is_found_though_every_device_of_its_os_is_down()
    {
        _devices = [Device(1, "ap", os: "unifi", up: false, type: "wireless"), Device(2, "ap-quiet", os: "airos", up: false, type: "wireless")];
        _sensors[1] = [Sensor("clients", 4, "Clients")];
        var vm = Wireless();

        vm.OnShown();

        Assert.Equal(["ap"], ShownWireless(vm));

        // One that answered with nothing isn't asked for it at every refresh.
        _asked.Clear();
        vm.RefreshCommand.Execute(null);
        Assert.Equal([1], _asked);
    }

    [Fact]
    public void A_device_that_cannot_be_read_is_mentioned_and_the_rest_still_show()
    {
        LoadWireless();
        var vm = Wireless();
        vm.OnShown();
        _refused.Add(2);

        var before = vm.Devices.Single(d => d.DeviceId == 2);
        vm.Selected = before;
        vm.RefreshCommand.Execute(null);

        // It keeps its last readings and stays chosen, rather than taking its clients out of the total.
        Assert.Equal(5, vm.Devices.Count);
        Assert.NotSame(before, vm.Selected);
        Assert.Equal((2, before.Clients, true), (vm.Selected!.DeviceId, vm.Selected.Clients, vm.Selected.IsUnread));
        Assert.Equal(("Not read", false), (vm.Selected.StateText, vm.Selected.IsUp));
        Assert.EndsWith("1 couldn't be read", vm.SummaryText);
        Assert.Equal(PageProblem.None, vm.Problem);

        // None at all is a failed refresh: what was there stays, under a banner.
        _refused.UnionWith([1, 2, 3, 4, 5]);
        vm.RefreshCommand.Execute(null);
        Assert.Equal(5, vm.Devices.Count);
        Assert.True(vm.ShowStaleBanner);
        Assert.All(vm.Devices, d => Assert.True(d.IsUnread || d.IsDown));
    }

    [Fact]
    public void No_wireless_devices_is_never_said_when_one_could_not_be_asked()
    {
        _devices = [Device(1, "sw-a", os: "ios"), Device(2, "wlc", os: "arubaos")];
        _refused.Add(2);
        var vm = Wireless();

        vm.OnShown();

        Assert.True(vm.ShowFailed);
        Assert.False(vm.ShowEmpty);
    }

    [Fact]
    public void Chips_and_search_narrow_the_wireless_devices()
    {
        LoadWireless();
        var vm = Wireless();
        vm.OnShown();

        vm.Filter = WirelessFilter.OutsideLimits;
        Assert.Equal(["ap-weak", "ap-warm"], ShownWireless(vm));
        vm.Filter = WirelessFilter.Down;
        Assert.Equal(["ap-down"], ShownWireless(vm));
        vm.ClearFiltersCommand.Execute(null);
        vm.SearchText = "leeds";
        Assert.Equal(5, vm.DevicesView.Count);
        vm.SearchText = "nowhere";
        Assert.True(vm.LoadState.IsNoMatches);
    }

    [Fact]
    public void The_chosen_device_lists_its_readings_and_opens()
    {
        LoadWireless();
        var vm = Wireless();
        vm.OnShown();

        vm.Selected = vm.Devices.Single(d => d.Name == "ap-weak");
        Assert.Equal(["Clients", "Power/signal"], vm.Selected.Classes.Select(c => c.Name));
        Assert.True(vm.Selected.Classes[1].Readings[0].IsOutsideLimits);
        Assert.Equal("Clients, last 24 hours", vm.Selected.GraphTitle);
        var graph = vm.Graph;
        Assert.NotNull(graph);

        // The same graph stays up through a refresh; another device gets its own.
        vm.RefreshCommand.Execute(null);
        Assert.Same(vm.Devices.Single(d => d.Name == "ap-weak"), vm.Selected);
        Assert.Same(graph, vm.Graph);

        vm.OpenWirelessCommand.Execute(null);
        vm.OpenGraphCommand.Execute(null);
        vm.OpenDeviceCommand.Execute(vm.Selected);
        Assert.Equal(["ShowDeviceWireless 2", "ShowDeviceGraph 2 device_wireless_clients", "ShowDeviceDetail 2"], _opened);

        vm.Selected = vm.Devices.Single(d => d.Name == "wlc");
        Assert.NotSame(graph, vm.Graph);
    }

    private void LoadPorts()
    {
        _devices = [Device(1, "sw-a"), Device(2, "sw-b", location: "Bristol"), Device(3, "sw-down", up: false)];
        _ports =
        [
            Port(1, 1, "Gi1", bpsIn: 555_680_000, bpsOut: 80_000_000, errorsIn: 3.5, alias: "uplink"),
            Port(2, 1, "Gi2", oper: "down", bpsIn: 5_000),
            Port(3, 1, "Gi3", bpsIn: 1_000, errorsIn: null, errorsOut: null, alias: "Gi3"),
            Port(4, 1, "Gi4", oper: "down", admin: "down"),
            Port(5, 2, "Gi1", bpsIn: 9_000),
            Port(6, 3, "Gi1", bpsIn: 900_000_000, errorsIn: 5),
        ];
    }

    private void LoadWireless()
    {
        _devices = new[] { "wlc", "ap-weak", "ap-ok", "ap-down", "ap-warm" }
            .Select((name, i) => Device(i + 1, name, os: "arubaos", up: name != "ap-down", type: "wireless")).ToList();
        _sensors[1] = [Sensor("ap-count", 29, "APs"), Sensor("clients", 98, "Staff"), Sensor("clients", 33, "Guest")];
        _sensors[2] = [Sensor("clients", 14, "Clients"), Sensor("power", -79, "5 GHz", low: -75)];
        _sensors[3] = [Sensor("clients", 22, "Clients"), Sensor("power", -61, "5 GHz", low: -75)];
        _sensors[4] = [Sensor("clients", 0, "Clients")];
        _sensors[5] = [new WirelessSensor { SensorClass = "utilization", Current = 85, LimitHighWarn = 80, LimitHigh = 95 }];
    }

    private static IEnumerable<string> Shown(FleetPortsViewModel vm) => vm.PortsView.OfItems<FleetPortItemViewModel>().Select(p => $"{p.DeviceName} {p.Name}");

    private static IEnumerable<string> ShownWireless(FleetWirelessViewModel vm) => vm.DevicesView.OfItems<WirelessDeviceItemViewModel>().Select(d => d.Name);

    private static FleetPortItemViewModel Row(FleetPortsViewModel vm, string device, string port) => vm.Ports.Single(p => p.DeviceName == device && p.Name == port);

    private static Device Device(int id, string name, string? os = null, bool up = true, string location = "Leeds", string? type = null) =>
        new() { DeviceId = id, Hostname = $"{name}.example.net", SysName = name, Os = os, Status = up, Location = location, Type = type };

    private static Port Port(int id, int device, string name, string oper = "up", string admin = "up", double? bpsIn = null, double? bpsOut = 0,
        double? errorsIn = 0, double? errorsOut = 0, string? alias = null) => new()
    {
        PortId = id,
        DeviceId = device,
        IfName = name,
        IfDescr = "GigabitEthernet" + name[2..],
        IfAlias = alias,
        IfSpeed = 1_000_000_000,
        IfOperStatus = oper,
        IfAdminStatus = admin,
        IfInOctetsRate = bpsIn / 8,
        IfOutOctetsRate = bpsOut / 8,
        IfInErrorsRate = errorsIn,
        IfOutErrorsRate = errorsOut,
    };

    private static WirelessSensor Sensor(string sensorClass, double current, string description, double? low = null) =>
        new() { SensorClass = sensorClass, Current = current, Description = description, LimitLow = low };

    private FleetPortsViewModel Ports() => new(Client(), Session(), Settings(), Cache(), Membership(), Windows(), Links(), NullLogger<FleetPortsViewModel>.Instance);

    /// <summary>The links LibreNMS has, or null when it won't say.</summary>
    private IReadOnlyList<NetworkLink>? _neighbourLinks = [];

    /// <summary>Whether each read asked for them afresh.</summary>
    private readonly List<bool> _linkReads = [];

    private static NetworkLink Link(int port, string name, string? remotePort = null, bool active = true) =>
        new() { LocalPortId = port, LocalDeviceId = 1, RemoteHostname = name, RemotePort = remotePort, Active = active };

    private IFleetLinks Links() => Proxy<IFleetLinks>((_, args) =>
    {
        _linkReads.Add((bool)args![0]!);
        return _neighbourLinks is { } links ? Task.FromResult(links)
            : Task.FromException<IReadOnlyList<NetworkLink>>(new LibreNmsApiException("no", HttpStatusCode.InternalServerError));
    });

    private FleetWirelessViewModel Wireless() => new(Client(), Session(), Settings(), Cache(), Membership(), Windows(), NullLogger<FleetWirelessViewModel>.Instance);

    private ILibreNmsClient Client()
    {
        var ports = Proxy<IPortsApi>((method, _) =>
        {
            if (method.Name == nameof(IPortsApi.GetStatisticsAsync))
            {
                _statisticsReads++;
            }

            return method.Name != nameof(IPortsApi.ListAllStatusAsync)
            ? Task.FromException<Port?>(new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound))
            : _error is { } error ? Task.FromException<IReadOnlyList<Port>>(error) : Task.FromResult(_ports);
        });
        var devices = Proxy<IDevicesApi>((method, args) =>
        {
            if (method.Name == nameof(IDevicesApi.ListAsync))
            {
                return _listing is { } listing ? listing : _error is { } failure ? Task.FromException<IReadOnlyList<Device>>(failure) : Task.FromResult<IReadOnlyList<Device>>(_devices);
            }

            var id = (int)args![0]!;
            lock (_asked)
            {
                _asked.Add(id);
            }

            return _error is { } error ? Task.FromException<IReadOnlyList<WirelessSensor>>(error)
                : _refused.Contains(id) ? Task.FromException<IReadOnlyList<WirelessSensor>>(new LibreNmsApiException("no", HttpStatusCode.InternalServerError))
                : Task.FromResult(_sensors.GetValueOrDefault(id) ?? []);
        });
        var graphs = Proxy<IGraphsApi>((_, _) => throw new LibreNmsApiException("Not in this test", HttpStatusCode.NotFound));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Ports" => ports,
            "get_Devices" => devices,
            "get_Graphs" => graphs,
            _ => null,
        });
    }

    private IDeviceCache Cache() => Proxy<IDeviceCache>((method, _) => method.Name switch
    {
        "get_All" => _devices,
        _ => null,
    });

    private IDeviceGroupMembershipService Membership() => Proxy<IDeviceGroupMembershipService>((method, args) => method.Name switch
    {
        "get_HasLoaded" => true,
        "get_GroupNames" => _groups.Values.SelectMany(g => g).Distinct().ToArray(),
        nameof(IDeviceGroupMembershipService.GroupsFor) => _groups.GetValueOrDefault((int)args![0]!) ?? [],
        _ => null,
    });

    private IWindowService Windows() => Proxy<IWindowService>((method, args) =>
    {
        _opened.Add(string.Join(' ', [method.Name, .. args!]));
        return null;
    });

    private ISessionService Session() => Proxy<ISessionService>((method, args) =>
    {
        switch (method.Name)
        {
            case "get_IsConnected": return true;
            case "get_Connection": return _connection;
            case "add_StateChanged": _stateChanged += (EventHandler)args![0]!; return null;
            default: return null;
        }
    });

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings { DeviceNameStyle = DeviceNameStyle.SysName };
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
