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
    public void Discards_are_read_once_per_port_not_with_each_window()
    {
        var ports = new Ports { Discards = Rising() };
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);
        panel.TimeRange.Step(-1);
        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal([1005], ports.DiscardRequests);
        Assert.True(panel.Discards.IsRising);
        Assert.Equal(48_213.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), panel.Discards.In!.TotalText);
        Assert.Equal("+300", panel.Discards.In.ChangeText);
        Assert.Equal("1/s", panel.Discards.In.RateText);
        Assert.True(panel.Discards.In.IsRising);
        Assert.Equal("+0", panel.Discards.Out!.ChangeText);
        Assert.False(panel.Discards.Out.IsRising);
        Assert.Contains("300 more since the last poll", panel.Discards.In.AccessibleName, StringComparison.Ordinal);

        panel.Show(7, "1/1/6", "1/1/6", string.Empty, portId: 1006);

        Assert.Equal([1005, 1006], ports.DiscardRequests);
    }

    [Fact]
    public void A_reset_or_first_poll_is_unknown_not_zero()
    {
        var ports = new Ports
        {
            Discards = new PortDiscards(new PortCounter(12, null, null) { WasReset = true }, new PortCounter(0, null, null)),
        };
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal("reset", panel.Discards.In!.ChangeText);
        Assert.Equal("–", panel.Discards.In.RateText);
        Assert.Equal("0", panel.Discards.Out!.TotalText);
        Assert.Equal("–", panel.Discards.Out.ChangeText);
        Assert.False(panel.Discards.IsRising);
    }

    [Theory]
    [InlineData("unreported", "Not reported by LibreNMS yet.")]
    [InlineData("denied", "This account can't read this port's discards.")]
    [InlineData("failed", "Couldn't read discards.")]
    public void Discards_that_can_not_be_shown_say_why(string state, string message)
    {
        var ports = new Ports
        {
            Discards = PortDiscards.Unreported,
            Failure = state switch
            {
                "denied" => new LibreNmsApiException("denied", HttpStatusCode.Forbidden),
                "failed" => new LibreNmsApiException("down", HttpStatusCode.InternalServerError),
                _ => null,
            },
        };
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, "1/1/5", "1/1/5", string.Empty, portId: 1005);

        Assert.Equal(message, panel.Discards.Message);
        Assert.False(panel.Discards.HasLines);
    }

    [Fact]
    public void A_port_LibreNMS_does_not_know_asks_for_no_discards()
    {
        var ports = new Ports();
        var panel = Panel(new Graphs(), ports);

        panel.Show(7, null, "neighbour", string.Empty, "LibreNMS doesn't know this neighbour's switch port.");

        Assert.Empty(ports.DiscardRequests);
        Assert.Equal("LibreNMS doesn't know this port.", panel.Discards.Message);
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

    [Fact]
    public void Only_the_errors_graph_carries_the_discards()
        => Assert.Equal(["port_errors"], Panel(new Graphs(), new Ports()).Graphs.Where(g => g.HasDiscards).Select(g => g.GraphType));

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

    private static PortDiscards Rising() => new(new PortCounter(48_213, 300, 1), new PortCounter(0, 0, 0));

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

    /// <summary>One port's discards; nothing else of the ports API is asked for.</summary>
    private sealed class Ports : IPortsApi
    {
        public PortDiscards? Discards { get; set; } = PortDiscards.Unreported;

        public LibreNmsApiException? Failure { get; set; }

        public List<int> DiscardRequests { get; } = new();

        public Task<PortDiscards?> GetDiscardsAsync(int portId, CancellationToken cancellationToken = default)
        {
            DiscardRequests.Add(portId);
            return Failure is { } failure ? Task.FromException<PortDiscards?>(failure) : Task.FromResult(Discards);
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
