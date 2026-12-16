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
/// A port's discards and PoE history in the port graphs panel, and switch
/// PoE budgets on the dashboard (#756), against synthetic data.
/// </summary>
public sealed class PortDiscardsAndPoeTests
{
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="600" height="200"></svg>""";

    // ------------------------------------------------------------ port graphs panel

    [Fact]
    public void A_port_without_PoE_history_keeps_four_graphs_and_its_errors_graph()
    {
        var graphs = new Graphs { NoPoe = true };
        var panel = Panel(graphs, new Ports());

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal(4, panel.ColumnCount);
        Assert.DoesNotContain(panel.Poe, panel.ShownGraphs);
        var errors = panel.ShownGraphs.Single(g => g.GraphType == "port_errors");
        Assert.NotNull(errors.Svg);
        Assert.False(errors.HasError);
        Assert.False(panel.Poe.HasError);
    }

    [Fact]
    public void A_port_with_PoE_history_shows_it_as_a_fifth_graph_until_another_port_is_picked()
    {
        var graphs = new Graphs();
        var panel = Panel(graphs, new Ports());

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);
        Assert.Equal(5, panel.ColumnCount);
        Assert.Contains(panel.Poe, panel.ShownGraphs);

        graphs.NoPoe = true;
        panel.Show(7, "1/1/6", "1/1/6", string.Empty, portId: 1006);

        Assert.Equal(4, panel.ColumnCount);
        Assert.DoesNotContain(panel.Poe, panel.ShownGraphs);
    }

    [Fact]
    public void A_denied_PoE_graph_stays_away_while_the_others_say_why()
    {
        var graphs = new Graphs { Denied = true };
        var panel = Panel(graphs, new Ports());

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal(4, panel.ColumnCount);
        Assert.All(panel.ShownGraphs, g => Assert.True(g.HasError));
    }

    [Fact]
    public void Every_graph_gets_its_values_from_one_read_per_port_not_per_window()
    {
        var ports = new Ports { Statistics = Rising };
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);
        panel.TimeRange.Step(-1);
        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal([1005], ports.Requests);
        var traffic = Facts(panel, "port_bits");
        Assert.Equal("Now", traffic.FirstHeading);
        Assert.False(traffic.HasSecond);
        Assert.Equal("3.2 Gb/s", traffic.In!.First.Text);
        Assert.Equal("1 Mb/s", traffic.Out!.First.Text);
        Assert.Equal("840/s", Facts(panel, "port_upkts").In!.First.Text);

        var nupkts = Facts(panel, "port_nupkts");
        Assert.Equal(("Broadcast", "Multicast"), (nupkts.FirstHeading, nupkts.SecondHeading));
        Assert.Equal(("2/s", "15/s"), (nupkts.In!.First.Text, nupkts.In.Second!.Text));
        Assert.Equal(("–", "–"), (nupkts.Out!.First.Text, nupkts.Out.Second!.Text));

        panel.Show(7, "1/1/6", "1/1/6", string.Empty, portId: 1006);

        Assert.Equal([1005, 1006], ports.Requests);
    }

    [Fact]
    public void Discards_sit_beside_errors_and_a_rise_is_flagged()
    {
        var panel = Panel(new Graphs(), new Ports { Statistics = Rising });

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        var errors = Facts(panel, "port_errors");
        Assert.Equal(("Errors", "Discards"), (errors.FirstHeading, errors.SecondHeading));
        Assert.Equal("0.02/s", errors.In!.First.Text);
        var discards = errors.In.Second!;
        Assert.Equal(48_213.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), discards.Text);
        Assert.Equal("+300", discards.Change);
        Assert.Equal("1/s", discards.Rate);
        Assert.True(discards.IsRising);
        Assert.True(errors.IsRising);
        Assert.Equal("+0", errors.Out!.Second!.Change);
        Assert.False(errors.Out.IsRising);
        Assert.Contains("300 more since the last poll", errors.In.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reset_or_first_poll_is_unknown_not_zero()
    {
        var statistics = Rising with
        {
            Discards = new PortCounters(new PortCounter(12, null, null) { WasReset = true }, new PortCounter(0, null, null)),
        };
        var panel = Panel(new Graphs(), new Ports { Statistics = statistics });

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        var errors = Facts(panel, "port_errors");
        Assert.Equal(("12", "reset", "–"), (errors.In!.Second!.Text, errors.In.Second.Change, errors.In.Second.Rate));
        Assert.Equal(("0", "–"), (errors.Out!.Second!.Text, errors.Out.Second.Change));
        Assert.False(errors.IsRising);
    }

    [Fact]
    public void Unreported_counters_read_as_dashes_not_zero()
    {
        var panel = Panel(new Graphs(), new Ports { Statistics = PortStatistics.Unreported(new Port { PortId = 1005, IfName = "1/1/5" }) });

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.All(panel.Graphs.Where(g => g.GraphType != "port_poe"), g =>
        {
            Assert.Equal("–", g.Facts.In!.First.Text);
            Assert.Equal("–", g.Facts.Out!.First.Text);
        });
        Assert.Equal("–", Facts(panel, "port_errors").In!.Second!.Text);
    }

    [Theory]
    [InlineData("missing", "LibreNMS no longer has this port.")]
    [InlineData("denied", "This account can't read this port's current values.")]
    [InlineData("failed", "Couldn't read current values.")]
    public void Values_that_can_not_be_read_say_why_under_every_graph(string state, string message)
    {
        var ports = new Ports
        {
            Statistics = null,
            Failure = state switch
            {
                "denied" => new LibreNmsApiException("denied", HttpStatusCode.Forbidden),
                "failed" => new LibreNmsApiException("down", HttpStatusCode.InternalServerError),
                _ => null,
            },
        };
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.All(panel.Graphs.Where(g => g.GraphType != "port_poe"), g =>
        {
            Assert.Equal(message, g.Facts.Message);
            Assert.False(g.Facts.HasRows);
        });
    }

    [Fact]
    public void PoE_says_its_watts_are_history_only()
    {
        var panel = Panel(new Graphs(), new Ports { Statistics = Rising });

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        var poe = Facts(panel, "port_poe");
        Assert.Equal("Watts", poe.FirstHeading);
        Assert.Contains("history only", poe.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_port_LibreNMS_does_not_know_asks_for_no_values()
    {
        var ports = new Ports();
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, null, "neighbour", string.Empty, "LibreNMS doesn't know this neighbour's switch port.");

        Assert.Empty(ports.Requests);
        Assert.Equal("LibreNMS doesn't know this port.", Facts(panel, "port_errors").Message);
    }

    [Fact]
    public void A_neighbour_on_an_unknown_port_hides_the_last_ports_PoE_graph()
    {
        var panel = Panel(new Graphs(), new Ports());
        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);
        Assert.Equal(5, panel.ColumnCount);

        panel.Show(8, null, "neighbour", string.Empty, "LibreNMS doesn't know this neighbour's switch port.");

        Assert.Equal(4, panel.ColumnCount);
        Assert.DoesNotContain(panel.Poe, panel.ShownGraphs);
    }

    [Fact]
    public void A_budget_with_only_a_total_says_its_use_is_not_reported()
    {
        var widget = Widget();

        widget.ApplySensors([new Sensor { SensorId = 1, DeviceId = 2, SensorClass = "power", Description = "PoE Power Total", Index = "pethMainPsePower.1", Current = 370 }], Name);

        var budget = Assert.Single(Assert.Single(widget.Switches).Budgets);
        Assert.False(budget.HasPercent);
        Assert.Equal("Use not reported", budget.MissingText);
        Assert.Equal("370 W available", budget.UsageText);
    }

    // ------------------------------------------------------------ PoE budgets widget

    [Fact]
    public void Switches_are_listed_fullest_first_with_a_bar_per_supply()
    {
        var widget = Widget();

        widget.ApplySensors(Fleet(), Name);

        Assert.Equal(["sw-stack-01", "sw-access-02", "sw-access-03"], widget.Switches.Select(s => s.Name));
        var stack = widget.Switches[0];
        Assert.True(stack.HasSeveral);
        Assert.Equal(["Switch 1 - Power Supply A", "Switch 2 - Power Supply A"], stack.Budgets.Select(b => b.Label));
        Assert.Equal("90%", stack.Budgets[0].PercentText);
        Assert.Equal("3 powered devices", stack.DevicesConnectedText);
        Assert.Equal("3 switches · 1 over 75%", widget.SummaryText);
    }

    [Fact]
    public void A_budget_without_a_total_has_watts_but_no_bar_and_ranks_last()
    {
        var widget = Widget();

        widget.ApplySensors(Fleet(), Name);

        var unknown = widget.Switches[^1];
        Assert.Equal("sw-access-03", unknown.Name);
        Assert.Null(unknown.HighestPercent);
        var budget = Assert.Single(unknown.Budgets);
        Assert.False(budget.HasPercent);
        Assert.Equal("80 W used", budget.UsageText);
        Assert.Contains("total not reported", unknown.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public void A_switch_without_PoE_is_left_out_and_none_at_all_says_so()
    {
        var widget = Widget();

        widget.ApplySensors(Fleet(), Name);
        Assert.DoesNotContain(widget.Switches, s => s.DeviceId == 4);

        widget.ApplySensors(Fleet().Where(s => s.DeviceId == 4).ToList(), Name);
        Assert.False(widget.HasSwitches);
        Assert.True(widget.ShowEmptyMessage);
    }

    [Fact]
    public void A_sensor_poll_this_account_may_not_make_says_why_and_keeps_the_last_budgets()
    {
        var widget = Widget();
        widget.ApplySensors(Fleet(), Name);

        widget.ShowFailure(isPermissionDenied: true);

        Assert.Equal(3, widget.Switches.Count);
        Assert.Equal("This account can't read sensors, so PoE budgets can't be shown.", widget.ErrorMessage);
        Assert.False(widget.ShowEmptyMessage);
    }

    [Fact]
    public void The_dashboard_feeds_every_sensor_to_the_widget_and_offers_it_in_the_picker()
    {
        var widgets = new List<DashboardWidget>
        {
            new() { WidgetType = PoeBudgetsWidgetViewModel.Kind, Title = "PoE budgets", Column = 0, Row = 0, ColumnSpan = 10, RowSpan = 7 },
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

        vm.ApplyPollResult(new SensorPollResult { Succeeded = true, Sensors = Fleet(), CompletedAt = DateTimeOffset.UtcNow });

        var widget = Assert.IsType<PoeBudgetsWidgetViewModel>(Assert.Single(vm.Widgets));
        Assert.Equal(3, widget.Switches.Count);
        Assert.Equal("PoE budgets", WidgetCapability.For(PoeBudgetsWidgetViewModel.Kind)!.Name);
    }

    // ------------------------------------------------------------ helpers

    /// <summary>A busy port: 3.2 Gb/s in, discards rising inbound, broadcast and multicast only inbound reported.</summary>
    private static PortStatistics Rising { get; } = new(
        new Port { PortId = 1005, IfName = "1/1/5", IfInOctetsRate = 400_000_000, IfOutOctetsRate = 125_000, IfInUcastPktsRate = 840, IfOutUcastPktsRate = 12, IfInErrorsRate = 0.02, IfOutErrorsRate = 0 },
        new PortCounters(new PortCounter(48_213, 300, 1), new PortCounter(0, 0, 0)),
        new PortCounters(new PortCounter(9_000, 600, 2), PortCounter.Unreported),
        new PortCounters(new PortCounter(70_000, 4_500, 15), PortCounter.Unreported));

    private static PortGraphFactsViewModel Facts(PortGraphsPanelViewModel panel, string graphType) => panel.Graphs.Single(g => g.GraphType == graphType).Facts;

    private static string Name(int deviceId) => deviceId switch
    {
        1 => "sw-stack-01",
        2 => "sw-access-02",
        3 => "sw-access-03",
        _ => "srv-01",
    };

    /// <summary>
    /// A two-supply stack at 90% and 25% (IOS-XE names), a switch at 50%
    /// (ProCurve), one reporting only what it uses, and a server with power
    /// readings that aren't PoE.
    /// </summary>
    private static List<Sensor> Fleet()
    {
        var id = 0;
        Sensor Power(int device, string description, string index, double watts)
            => new() { SensorId = ++id, DeviceId = device, SensorClass = "power", Description = description, Index = index, Current = watts };

        return
        [
            Power(1, "PoE Budget Consumed - Switch 1 - Power Supply A", "cpeExtMainPseUsedPower.1", 666),
            Power(1, "PoE Budget Remaining - Switch 1 - Power Supply A", "cpeExtMainPseRemainingPower.1", 74),
            Power(1, "PoE Budget Consumed - Switch 2 - Power Supply A", "cpeExtMainPseUsedPower.2", 185),
            Power(1, "PoE Budget Remaining - Switch 2 - Power Supply A", "cpeExtMainPseRemainingPower.2", 555),
            new() { SensorId = ++id, DeviceId = 1, SensorClass = "count", Description = "PoE Devices Connected", Current = 3 },
            Power(2, "PoE Power Total", "pethMainPsePower.1", 370),
            Power(2, "PoE Power Used", "pethMainPseConsumptionPower.1", 185),
            Power(3, "PoE Power Used", "pethMainPseConsumptionPower.1", 80),
            Power(4, "PSU 1 Input Power", "psu.1", 240),
        ];
    }

    private static PoeBudgetsWidgetViewModel Widget()
    {
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        return new PoeBudgetsWidgetViewModel(new DashboardLayoutService(store),
            new DashboardWidget { WidgetType = PoeBudgetsWidgetViewModel.Kind, Title = "PoE budgets" }, _ => { });
    }

    private static PortGraphsPanelViewModel Panel(Graphs graphs, Ports ports)
    {
        var connection = new LibreNmsConnection(new Uri("https://nms.example.net/"), "token");
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Graphs" => graphs,
            "get_Ports" => ports,
            "get_Connection" => connection,
            _ => null,
        });
        var settings = new AppSettings();
        return new PortGraphsPanelViewModel(client, Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null), NullLogger.Instance);
    }

    /// <summary>LibreNMS's port graphs: PoE answers "No Data files" when the port has none.</summary>
    private sealed class Graphs : IGraphsApi
    {
        public bool NoPoe { get; set; }

        public bool Denied { get; set; }

        public Task<IReadOnlyList<GraphType>> ListAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<GraphType>> ListHealthAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<GraphType>> ListWirelessAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string> GetSvgAsync(int deviceId, string graphName, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public Task<string> GetPortSvgAsync(int deviceId, string ifName, string graphType, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public Task<string> GetSensorSvgAsync(int deviceId, string graphName, int sensorId, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public Task<GraphImage> GetImageAsync(GraphImageRequest request, CancellationToken cancellationToken = default)
        {
            if (Denied)
            {
                throw new LibreNmsApiException("This account isn't allowed to see this graph.", HttpStatusCode.Forbidden, "No Authorization");
            }

            if (NoPoe && request.Target.GraphType == "port_poe")
            {
                throw new LibreNmsApiException("LibreNMS returned HTTP 500.", HttpStatusCode.InternalServerError, "No Data files");
            }

            return Task.FromResult(new GraphImage(request, Svg + "<!--" + request.Target.IfName + request.Target.GraphType + "-->", request.Range, null));
        }
    }

    /// <summary>One port's statistics; nothing else of the ports API is asked for.</summary>
    private sealed class Ports : IPortsApi
    {
        public PortStatistics? Statistics { get; set; } = PortStatistics.Unreported(new Port { PortId = 1005, IfName = "1/1/5" });

        public LibreNmsApiException? Failure { get; set; }

        public List<int> Requests { get; } = new();

        public Task<PortStatistics?> GetStatisticsAsync(int portId, CancellationToken cancellationToken = default)
        {
            Requests.Add(portId);
            return Failure is { } failure ? Task.FromException<PortStatistics?>(failure) : Task.FromResult(Statistics);
        }

        public Task<IReadOnlyList<Port>> ListForDeviceAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Port>> ListAllNamesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Port>> ListAllStatusAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<DeviceIpAddress>> ListIpAddressesAsync(int deviceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Port?> GetAsync(int portId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Port>> FindByLearnedMacAsync(string mac, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
