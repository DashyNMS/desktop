using System.Net;
using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Exploring and comparing graphs (#749) against synthetic LibreNMS 26.12
/// port traffic: In #608720 and Out #606090, and with previous=yes, Prev In
/// #333300 and Prev Out #000099, each a line and a legend square, over an
/// axis 600px wide.
/// </summary>
public sealed class GraphExploringTests
{
    private const string Axis = """<path fill="none" stroke-width="0.6" stroke="rgb(12%, 12%, 12%)" stroke-opacity="1" d="M 47 215 L 655 215 "/>""";

    private static string Line(string rgb, int y) => $"""<path fill="none" stroke-width="1.25" stroke="rgb({rgb})" stroke-opacity="1" d="M 51 {y} L 651 {y - 10} "/>""";

    private static string Swatch(string rgb, int y) => $"""<path fill-rule="nonzero" fill="rgb({rgb})" fill-opacity="1" d="M 16 {y} L 16 {y + 8} L 24 {y + 8} L 24 {y} Z M 16 {y} "/>""";

    private const string In = "37.647059%, 52.941176%, 12.54902%";
    private const string Out = "37.647059%, 37.647059%, 56.470588%";
    private const string PreviousIn = "20%, 20%, 0%";
    private const string PreviousOut = "0%, 0%, 60%";

    private static string Traffic(bool compared, string marker)
    {
        var parts = new List<string> { Axis, Line(In, 150), Line(Out, 190) };
        if (compared)
        {
            parts.AddRange([Line(PreviousIn, 160), Line(PreviousOut, 200)]);
        }

        parts.AddRange([Swatch(In, 250), Swatch(Out, 264)]);
        if (compared)
        {
            parts.AddRange([Swatch(PreviousIn, 278), Swatch(PreviousOut, 292)]);
        }

        return $"""<svg xmlns="http://www.w3.org/2000/svg" width="681" height="339" viewBox="0 0 681 339"><!--{marker}-->{string.Join("\n", parts)}</svg>""";
    }

    [Fact]
    public async Task The_previous_period_is_drawn_dashed_and_named_in_the_legend()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);

        vm.IsComparing = true;

        var request = graphs.Requests[^1];
        Assert.Equal(GraphComparison.PreviousPeriod, request.Comparison);
        Assert.True(request.Range.IsFixed);
        Assert.True(vm.IsCompared);
        Assert.StartsWith("Dashed: ", vm.ComparedText);
        Assert.Equal(["In", "Out", "Previous in", "Previous out"], vm.Legend.Select(i => i.Name));
        Assert.Equal([false, false, true, true], vm.Legend.Select(i => i.IsComparison));
        Assert.Equal(vm.Legend[0].Colour, vm.Legend[2].Colour);
        Assert.Equal(vm.Legend[1].Colour, vm.Legend[3].Colour);
        Assert.Equal(vm.TimeRange.Describe(vm.TimeRange.ToFixedRange().Preceding(DateTimeOffset.UtcNow)), vm.Legend[2].Detail);
        Assert.Contains("stroke-dasharray", vm.CurrentSvg);
    }

    [Fact]
    public async Task Current_readings_leave_the_legend_once_the_window_is_in_the_past()
    {
        var (_, vm) = await GraphsOnPortAsync(canCompare: true);
        Assert.NotNull(vm.Legend[0].Value);

        vm.TimeRange.Step(-1);

        Assert.All(vm.Legend, item => Assert.Null(item.Value));
        vm.TimeRange.Reset();
        Assert.NotNull(vm.Legend[0].Value);

        // A custom range in the past isn't explored, but it isn't now either.
        vm.TimeRange.SetCustomCommand.Execute(null);
        vm.TimeRange.CustomTo = vm.TimeRange.CustomFrom.AddHours(6);
        Assert.All(vm.Legend, item => Assert.Null(item.Value));
    }

    [Fact]
    public async Task A_comparison_series_can_be_hidden_like_any_other()
    {
        var (_, vm) = await GraphsOnPortAsync(canCompare: true);
        vm.IsComparing = true;

        vm.Legend[2].ToggleCommand.Execute(null);

        Assert.False(vm.Legend[2].IsShown);
        Assert.Equal("3 of 4 shown", vm.ShownText);
    }

    [Fact]
    public async Task An_older_server_draws_the_graph_as_before_and_offers_no_comparison()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: false);

        vm.IsComparing = true;

        Assert.False(vm.CanCompare);
        Assert.False(vm.IsCompared);
        Assert.All(graphs.Requests, r => Assert.Equal(GraphComparison.None, r.Comparison));
        Assert.Equal(["In", "Out"], vm.Legend.Select(i => i.Name));
        Assert.Empty(vm.ComparedText);
    }

    [Fact]
    public async Task A_late_reply_for_a_window_left_behind_is_dropped()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;

        vm.TimeRange.Step(-1);
        vm.TimeRange.Step(-1);
        var shown = vm.CurrentSvg;
        slow.SetResult(Traffic(compared: false, "late"));
        await Task.Yield();

        Assert.Equal(shown, vm.CurrentSvg);
        Assert.DoesNotContain("late", vm.CurrentSvg);
    }

    [Fact]
    public async Task A_reply_still_loading_when_a_gesture_moves_the_window_is_dropped()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;
        vm.TimeRange.Step(-1);
        var shown = vm.CurrentSvg;

        // A drag whose load waits for the pause: the reply for the stepped window is now stale.
        vm.TimeRange.Pan(-0.25);
        slow.SetResult(Traffic(compared: false, "stale"));
        await Task.Yield();

        Assert.Equal(shown, vm.CurrentSvg);
    }

    [Fact]
    public async Task A_failure_for_a_window_left_behind_leaves_the_current_graph()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;
        vm.TimeRange.Step(-1);
        vm.TimeRange.Step(-1);
        var shown = vm.CurrentSvg;

        slow.SetException(new LibreNmsApiException("Timed out.", HttpStatusCode.GatewayTimeout));
        await Task.Yield();

        Assert.Equal(shown, vm.CurrentSvg);
        Assert.False(vm.HasError);
        Assert.NotEmpty(vm.Legend);
    }

    [Fact]
    public async Task Any_late_failure_for_a_window_left_behind_leaves_the_current_graph()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;
        vm.TimeRange.Step(-1);
        vm.TimeRange.Step(-1);
        var shown = vm.CurrentSvg;

        slow.SetException(new InvalidOperationException("Example rendering failure"));
        await Task.Yield();

        Assert.Equal(shown, vm.CurrentSvg);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Going_back_to_a_window_needs_no_new_request()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        vm.TimeRange.Step(-1);
        var count = graphs.Requests.Count;

        vm.TimeRange.Back();
        vm.TimeRange.Forward();

        Assert.Equal(count, graphs.Requests.Count);
    }

    [Fact]
    public async Task A_denied_graph_says_so()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        graphs.Next = Task.FromException<string>(new LibreNmsApiException("This account isn't allowed to see this graph.", HttpStatusCode.Forbidden, "No Authorization"));

        vm.TimeRange.Step(-1);

        Assert.Equal("This account isn't allowed to see this graph.", vm.ErrorMessage);
        Assert.Null(vm.CurrentSvg);
    }

    [Fact]
    public async Task The_first_graph_loads_behind_a_skeleton_and_later_ones_over_the_last()
    {
        var graphs = new FakeGraphs(canCompare: false);
        var first = new TaskCompletionSource<string>();
        graphs.Next = first.Task;
        var vm = new GraphsSectionViewModel(7, Client(graphs), Settings(), NullLogger.Instance);

        vm.EnsureLoaded();

        // The legend's column is held as well, so the graph keeps the width it will have.
        Assert.True(vm.ShowSkeleton);
        Assert.False(vm.ShowReloading);
        Assert.True(vm.HasSidePanel);

        first.SetResult(Traffic(compared: false, "first"));
        await Task.Yield();
        Assert.False(vm.ShowSkeleton);
        Assert.NotNull(vm.CurrentSvg);

        graphs.Next = new TaskCompletionSource<string>().Task;
        vm.TimeRange.Step(-1);
        Assert.False(vm.ShowSkeleton);
        Assert.True(vm.ShowReloading);
    }

    [Fact]
    public async Task Trying_again_after_a_failure_loads_the_graph()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        graphs.Next = Task.FromException<string>(new LibreNmsApiException("Timed out.", HttpStatusCode.GatewayTimeout));
        vm.TimeRange.Step(-1);
        Assert.True(vm.HasError);

        vm.RetryCommand.Execute(null);

        Assert.False(vm.HasError);
        Assert.NotNull(vm.CurrentSvg);
    }

    [Fact]
    public async Task Trying_again_after_the_graph_list_failed_opens_what_was_asked_for()
    {
        var graphs = new FakeGraphs(canCompare: true) { FailList = true };
        var vm = new GraphsSectionViewModel(7, Client(graphs), Settings(), NullLogger.Instance);
        await vm.ShowPortGraphAsync("1/1/5", "port_bits");
        Assert.True(vm.HasError);
        Assert.False(vm.IsLoading);

        graphs.FailList = false;
        vm.RetryCommand.Execute(null);
        await Task.Yield();

        Assert.False(vm.HasError);
        Assert.Equal("1/1/5", vm.SelectedSource?.IfName);
        Assert.NotNull(vm.CurrentSvg);
    }

    [Fact]
    public async Task The_axis_is_found_for_gestures_over_the_graph()
    {
        var (_, vm) = await GraphsOnPortAsync(canCompare: false);

        Assert.Equal(51 / 681d, vm.PlotArea.Left, 6);
        Assert.Equal(651 / 681d, vm.PlotArea.Right, 6);
        Assert.Equal(0.5, vm.PlotArea.ToWindow(351 / 681d), 6);
    }

    [Fact]
    public void The_axis_of_a_small_graph_is_scaled_with_its_image()
    {
        // As rrdtool draws a 240px graph with LibreNMS's "-m 0.75".
        var area = GraphPlotArea.Find("""
            <svg width="240.75" height="143.25" viewBox="0 0 240.75 143.25">
            <path fill="none" stroke-width="0.6" stroke="rgb(12.156863%, 12.156863%, 12.156863%)" stroke-opacity="1" stroke-miterlimit="10" d="M 47 165 L 295 165 " transform="matrix(0.75, 0, 0, 0.75, 0, 0)"/>
            </svg>
            """)!;

        Assert.Equal(51 * 0.75 / 240.75, area.Left, 6);
        Assert.Equal(291 * 0.75 / 240.75, area.Right, 6);
    }

    [Fact]
    public void An_error_image_has_no_axis()
    {
        Assert.Null(GraphPlotArea.Find("""<svg viewBox="0 0 300 100"><foreignObject><div>No Authorization</div></foreignObject></svg>"""));
        Assert.Null(GraphPlotArea.Find(null));
    }

    [Fact]
    public void The_port_panel_moves_all_its_graphs_and_revisits_from_its_cache()
    {
        // Traffic, both packet graphs, errors and PoE (#756).
        var count = PortGraphsPanelViewModel.AllTypes.Count;
        var graphs = new FakeGraphs(canCompare: true);
        var panel = new PortGraphsPanelViewModel(Client(graphs), Settings(), NullLogger.Instance);
        panel.Show(7, "1/1/5", "1/1/5", string.Empty);
        Assert.Equal(count, graphs.Requests.Count);

        panel.TimeRange.Step(-1);

        Assert.Equal(2 * count, graphs.Requests.Count);
        Assert.Single(graphs.Requests.Skip(count).Select(r => r.Range).Distinct());
        Assert.All(graphs.Requests, r => Assert.Equal(GraphComparison.None, r.Comparison));
        Assert.All(panel.Graphs, g => Assert.NotEqual(GraphPlotArea.Whole, g.PlotArea));

        panel.TimeRange.Back();

        Assert.Equal(2 * count, graphs.Requests.Count);
    }

    [Fact]
    public async Task Asking_about_a_graph_is_about_the_one_on_show_while_another_loads()
    {
        var (graphs, vm) = await GraphsOnPortAsync(canCompare: true);
        var shown = vm.IntelligenceSubject!.Attachment!;
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;

        vm.TimeRange.Step(-1);
        Assert.Equal(shown.Fields["from"], vm.IntelligenceSubject!.Attachment!.Fields["from"]);

        slow.SetResult(Traffic(compared: false, "new"));
        await Task.Yield();
        Assert.Contains("new", vm.CurrentSvg);
        Assert.NotEqual(shown.Fields["from"], vm.IntelligenceSubject!.Attachment!.Fields["from"]);
    }

    [Fact]
    public async Task Showing_one_sensor_while_another_graph_loads_stays_with_the_graph_on_show()
    {
        var graphs = new FakeGraphs(canCompare: false) { Health = [new GraphType { Name = "device_temperature", Description = "Temperature" }] };
        var vm = new GraphsSectionViewModel(7, Client(graphs), Settings(), NullLogger.Instance);
        vm.EnsureLoaded();
        await Task.Yield();
        vm.SelectedGraph = vm.AvailableGraphs.Single(g => g.Name == "device_temperature");
        Assert.Equal(["Inlet", "Outlet"], vm.Legend.Select(i => i.Name));
        graphs.Next = new TaskCompletionSource<string>().Task;
        vm.SelectedGraph = vm.AvailableGraphs.Single(g => g.Name == "device_bits");

        vm.ShowOnly("Outlet");

        Assert.Equal("device_temperature", graphs.Requests[^1].Target.GraphType);
        var fields = vm.IntelligenceSubject!.Attachment!.Fields;
        Assert.Equal(("device_temperature", "2", "Outlet"), (fields["graph_type"], fields["sensor_id"], fields["sensor"]));
    }

    [Fact]
    public async Task Asking_about_a_port_graph_is_about_the_window_its_image_covers()
    {
        var graphs = new FakeGraphs(canCompare: true);
        var panel = new PortGraphsPanelViewModel(Client(graphs), Settings(), NullLogger.Instance);
        panel.Show(7, "1/1/5", "1/1/5", string.Empty);
        var first = panel.Graphs[0];
        var shown = first.IntelligenceSubject!.Attachment!.Fields["from"];
        var slow = new TaskCompletionSource<string>();
        graphs.Next = slow.Task;

        panel.TimeRange.Step(-1);
        Assert.Equal(shown, first.IntelligenceSubject!.Attachment!.Fields["from"]);
        Assert.NotEqual(shown, panel.Graphs[1].IntelligenceSubject!.Attachment!.Fields["from"]);

        slow.SetResult(Traffic(compared: false, "new"));
        await Task.Yield();
        Assert.NotEqual(shown, first.IntelligenceSubject!.Attachment!.Fields["from"]);
    }

    private static async Task<(FakeGraphs Graphs, GraphsSectionViewModel ViewModel)> GraphsOnPortAsync(bool canCompare)
    {
        var graphs = new FakeGraphs(canCompare);
        var vm = new GraphsSectionViewModel(7, Client(graphs), Settings(), NullLogger.Instance);
        await vm.ShowPortGraphAsync("1/1/5", "port_bits");
        return (graphs, vm);
    }

    private static ILibreNmsClient Client(FakeGraphs graphs)
    {
        var ports = Proxy<IPortsApi>((_, _) => Task.FromResult<IReadOnlyList<Port>>([new Port { PortId = 1, DeviceId = 7, IfName = "1/1/5", IfInOctetsRate = 1_000_000, IfOutOctetsRate = 500_000 }]));
        var sensors = Proxy<ISensorsApi>((_, _) => Task.FromResult<IReadOnlyList<Sensor>>([.. new[] { "Inlet", "Outlet" }.Select((name, i) => new Sensor { SensorId = i + 1, DeviceId = 7, SensorClass = "temperature", Description = name, Current = 20 })]));
        var connection = new LibreNmsConnection(new Uri("https://nms.example.net/"), "token");
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Graphs" => graphs,
            "get_Ports" => ports,
            "get_Sensors" => sensors,
            "get_Connection" => connection,
            _ => null,
        });
    }

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings();
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
    }

    /// <summary>LibreNMS's graphs for one port: the comparison only when the server can draw it.</summary>
    private sealed class FakeGraphs(bool canCompare) : IGraphsApi
    {
        private int _replies;

        public List<GraphImageRequest> Requests { get; } = new();

        /// <summary>The next reply's SVG, when a test wants to hold it back or fail it.</summary>
        public Task<string>? Next { get; set; }

        /// <summary>The server can't list the device's graphs.</summary>
        public bool FailList { get; set; }

        public Task<IReadOnlyList<GraphType>> ListAsync(int deviceId, CancellationToken cancellationToken = default)
            => FailList ? Task.FromException<IReadOnlyList<GraphType>>(new LibreNmsApiException("Timed out.", HttpStatusCode.GatewayTimeout)) : Task.FromResult<IReadOnlyList<GraphType>>([new GraphType { Name = "device_bits", Description = "Traffic" }]);

        public Task<IReadOnlyList<GraphType>> ListHealthAsync(int deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult(Health);

        public IReadOnlyList<GraphType> Health { get; init; } = [];

        public Task<IReadOnlyList<GraphType>> ListWirelessAsync(int deviceId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<GraphType>>([]);

        public Task<string> GetSvgAsync(int deviceId, string graphName, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public Task<string> GetPortSvgAsync(int deviceId, string ifName, string graphType, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public Task<string> GetSensorSvgAsync(int deviceId, string graphName, int sensorId, GraphTimeRange range, int width, int height, CancellationToken cancellationToken = default, bool legend = true) => throw new NotSupportedException();

        public bool SupportsComparison(GraphTarget target) => canCompare && target.GraphType is "port_bits" or "device_bits";

        public async Task<GraphImage> GetImageAsync(GraphImageRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var compared = request.Comparison == GraphComparison.PreviousPeriod && SupportsComparison(request.Target);
            var reply = Next ?? Task.FromResult(Traffic(compared, $"reply {++_replies}"));
            Next = null;
            var svg = await reply.ConfigureAwait(true);
            return new GraphImage(request, svg, request.Range, compared ? request.Range.Preceding(DateTimeOffset.UtcNow) : null);
        }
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
