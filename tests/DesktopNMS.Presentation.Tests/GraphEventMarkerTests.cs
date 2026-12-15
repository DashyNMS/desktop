using System.Net;
using System.Reflection;
using System.Text.Json;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Graphs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// What happened to a device, marked along its graph (#753), against synthetic
/// LibreNMS logs, Graylog and Unimus: example.net names and 192.0.2.x addresses.
/// </summary>
public sealed class GraphEventMarkerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly GraphTimeRange Window = GraphTimeRange.Between(Now.AddHours(-6), Now);
    private static readonly GraphPlotArea Axis = new(0.1, 0.9);

    private readonly FakeLogs _logs = new();
    private readonly List<DeviceOutage> _outages = [];
    private readonly FakeGraylog _graylog = new();
    private readonly FakeUnimus _unimus = new();

    private GraphEventsViewModel Events()
    {
        var events = new GraphEventsViewModel(
            () => new Device { DeviceId = 1, Hostname = "router.example.net", Ip = "192.0.2.1" },
            Client(), _graylog.Api, _unimus.Api, Settings(), NullLogger.Instance, new FixedTime(), TimeZoneInfo.Utc);
        events.SetGraph(Window, Axis);
        events.PlotWidth = 600;
        return events;
    }

    [Fact]
    public async Task Events_close_together_share_a_marker_placed_at_their_time()
    {
        _logs.Events.AddRange(
        [
            Event(1, Now.AddHours(-5), "reboot", 4),
            Event(2, Now.AddHours(-5).AddSeconds(30), "interface", 3, reference: 12),
            Event(3, Now.AddHours(-3), "down", 5),
        ]);
        var events = Events();

        await events.LoadAsync(Window);

        Assert.Equal(3, events.Listed.Count);
        Assert.Equal(2, events.Markers.Count);
        var group = events.Markers[0];
        Assert.True(group.IsGroup);
        Assert.Null(group.Category);
        Assert.Equal(GraphEventSeverity.Warning, group.Severity);
        Assert.Equal(1.0 / 6, group.Share, 2);
        Assert.Equal(0.5, events.Markers[1].Share, 3);
        Assert.Equal(GraphEventCategory.Availability, events.Markers[1].Category);
        Assert.Equal("2 events, 07:00", group.Title);
        Assert.Contains("Rebooted", group.AccessibleName);
    }

    [Fact]
    public async Task Integrations_are_read_only_when_turned_on_and_add_to_what_is_there()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        _graylog.Messages.Add(Message("gl-1", Now.AddHours(-1), 3));
        _unimus.Devices.Add(new UnimusDevice { Id = 5, Address = "192.0.2.1" });
        _unimus.Backups.AddRange([Backup(51, Now.AddHours(-4)), Backup(50, Now.AddDays(-30))]);
        var events = Events();

        await events.LoadAsync(Window);
        Assert.Equal(["eventlog:1"], events.Listed.Select(i => i.Event.Id));
        Assert.Empty(_graylog.Queries);
        Assert.Empty(_unimus.Calls);

        var libreNmsReads = _logs.Reads;
        events.ShowGraylog = true;
        events.ShowUnimus = true;
        await WaitForAsync(() => events.Listed.Count == 3);

        Assert.Equal(["unimus:51", "eventlog:1", "graylog:gl-1"], events.Listed.Select(i => i.Event.Id));
        Assert.Equal(libreNmsReads, _logs.Reads);
        Assert.Equal("Compare in Config", events.Listed[0].OpenText);

        // Off again: its events go, and the others stay.
        events.ShowGraylog = false;
        Assert.Equal(["unimus:51", "eventlog:1"], events.Listed.Select(i => i.Event.Id));
    }

    [Fact]
    public async Task A_failed_integration_is_noted_and_LibreNMS_events_stay()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        _graylog.Fail = new GraylogApiException("Unavailable", HttpStatusCode.ServiceUnavailable);
        var events = Events();
        events.ShowGraylog = true;

        await events.LoadAsync(Window);

        Assert.Equal(["eventlog:1"], events.Listed.Select(i => i.Event.Id));
        Assert.Contains(events.Notes, n => n.StartsWith("Graylog couldn't be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_log_read_short_says_how_far_back_it_reached()
    {
        // An event a second for a day: more than one read takes.
        var day = GraphTimeRange.Between(Now.AddDays(-1), Now);
        _logs.Events.AddRange(Enumerable.Range(0, 86_400).Select(i => Event(86_400 - i, Now.AddSeconds(-i), "interface", 3)));
        var events = Events();
        events.SetGraph(day, Axis);

        await events.LoadAsync(day);

        var note = Assert.Single(events.Notes);
        Assert.StartsWith("Event log: only read back to ", note, StringComparison.Ordinal);
        Assert.Contains("(too many events to read at once)", note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Kinds_turned_off_are_not_marked_and_other_is_off_to_start_with()
    {
        _logs.Events.AddRange([Event(1, Now.AddHours(-2), "sensor", 3), Event(2, Now.AddHours(-1), "system", 3)]);
        var events = Events();

        await events.LoadAsync(Window);
        Assert.Equal(["eventlog:1"], events.Listed.Select(i => i.Event.Id));
        Assert.Equal("7 of 8 kinds", events.CategoriesText);

        events.Categories.Single(c => c.Label == "Sensors").IsShown = false;
        events.Categories.Single(c => c.Label == "Other").IsShown = true;
        Assert.Equal(["eventlog:2"], events.Listed.Select(i => i.Event.Id));
    }

    [Fact]
    public async Task A_ports_graph_leaves_out_other_ports_interface_events()
    {
        _logs.Events.AddRange(
        [
            Event(1, Now.AddHours(-3), "interface", 4, reference: 12),
            Event(2, Now.AddHours(-2), "interface", 4, reference: 13),
            Event(3, Now.AddHours(-1), "reboot", 4),
        ]);
        var events = Events();
        events.PortName = id => id == 12 ? "ge-0/0/1" : null;

        await events.LoadAsync(Window);
        events.PortId = 12;

        Assert.Equal(["eventlog:1", "eventlog:3"], events.Listed.Select(i => i.Event.Id));
        Assert.Equal("Port ge-0/0/1", events.Listed[0].Title);
    }

    [Fact]
    public async Task Without_the_time_axis_events_are_listed_rather_than_placed()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        var events = Events();
        events.SetGraph(Window, plotArea: null);

        await events.LoadAsync(Window);

        Assert.Empty(events.Markers);
        Assert.False(events.ShowsMarkers);
        Assert.True(events.ShowsList);
        Assert.NotNull(events.UnplacedText);
    }

    [Fact]
    public async Task Markers_follow_the_graph_shown_not_the_window_loading()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-3), "reboot", 4));
        var events = Events();
        await events.LoadAsync(Window);
        Assert.Equal(0.5, events.Markers.Single().Share, 3);

        // Zoomed to the last four hours: the same event, further along.
        events.SetGraph(GraphTimeRange.Between(Now.AddHours(-4), Now), Axis);
        Assert.Equal(0.25, events.Markers.Single().Share, 3);

        // Panned past it: nothing to mark until the new window's events arrive.
        events.SetGraph(GraphTimeRange.Between(Now.AddHours(-2), Now), Axis);
        Assert.Empty(events.Markers);
    }

    [Fact]
    public async Task A_reply_for_a_window_left_behind_is_dropped()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-3), "reboot", 4));
        var events = Events();
        var slow = new TaskCompletionSource();
        _logs.Gate = slow.Task;

        var first = events.LoadAsync(Window);
        _logs.Gate = null;
        var later = GraphTimeRange.Between(Now.AddHours(-12), Now.AddHours(-6));
        events.SetGraph(later, Axis);
        await events.LoadAsync(later);
        slow.SetResult();
        await first;

        Assert.Empty(events.Listed);
        Assert.False(events.IsLoading);
    }

    [Fact]
    public async Task Turning_events_off_clears_them_and_on_reads_again()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        var events = Events();
        await events.LoadAsync(Window);

        events.IsEnabled = false;
        Assert.Empty(events.Listed);
        Assert.Empty(events.Markers);
        Assert.Equal(string.Empty, events.SummaryText);

        events.IsEnabled = true;
        await WaitForAsync(() => events.Listed.Count == 1);
        Assert.Equal("1 event", events.SummaryText);
    }

    [Fact]
    public async Task An_event_opens_where_it_came_from_except_an_outage()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        _outages.Add(new DeviceOutage { GoingDown = Now.AddHours(-4).UtcDateTime, UpAgain = Now.AddHours(-3.5).UtcDateTime });
        var events = Events();
        GraphEvent? opened = null;
        events.OpenRequested += (_, e) => opened = e;
        await events.LoadAsync(Window);

        var outage = events.Listed.First(i => i.Event.Source == GraphEventSource.Outages);
        Assert.False(outage.CanOpen);
        Assert.Equal("Went down, for 30m", outage.Title);

        var reboot = events.Listed.Single(i => i.Event.Id == "eventlog:1");
        events.Select(events.Markers.Single(m => m.Events.Contains(reboot)));
        Assert.Equal("Rebooted, 10:00", events.SelectionTitle);
        reboot.OpenCommand.Execute(null);
        Assert.Equal("eventlog:1", opened?.Id);
    }

    [Fact]
    public async Task The_graphs_section_reads_events_once_for_each_window()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        var events = new GraphEventsViewModel(() => new Device { DeviceId = 7 }, Client(), _graylog.Api, _unimus.Api, Settings(), NullLogger.Instance, new FixedTime(), TimeZoneInfo.Utc);
        var vm = new GraphsSectionViewModel(7, Client(), Settings(), NullLogger.Instance, events);
        vm.TimeRange.ShowWindow(Window);

        vm.EnsureLoaded();
        await WaitForAsync(() => (vm.CurrentSvg is not null && !events.IsLoading) || vm.HasError);
        Assert.Null(vm.ErrorMessage);
        var reads = _logs.Reads;
        vm.SelectedGraph = vm.AvailableGraphs[1];
        await WaitForAsync(() => !vm.IsLoading);

        Assert.True(vm.HasEvents);
        Assert.Equal(reads, _logs.Reads);
        Assert.True(events.CanPlaceMarkers);
    }

    [Fact]
    public async Task DisablingSourceWhileReadIsPending_IgnoresLateReply()
    {
        var gate = new TaskCompletionSource();
        _logs.Gate = gate.Task;
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        var vm = Events();

        var load = vm.LoadAsync(Window);
        vm.ShowLibreNms = false;
        gate.SetResult();
        await load;

        Assert.Empty(vm.Listed);
        Assert.Empty(vm.Markers);
        Assert.Empty(vm.Notes);
    }

    [Fact]
    public async Task Grouping_MergesOverlappingFinalMarkerPositions_AndKeepsSeparatedMarkersApart()
    {
        // Plot width 600px over 6 hours (100px per hour): points at 100, 131 and 133px
        // would centre [100,131] at 115.5px — only 17.5px from 133px — so all three merge.
        var start = Window.Start!.Value;
        _logs.Events.AddRange([
            Event(1, start.AddSeconds(3600 * 1.00), "reboot", 4),
            Event(2, start.AddSeconds(3600 * 1.31), "reboot", 4),
            Event(3, start.AddSeconds(3600 * 1.33), "reboot", 4),
        ]);
        var vm = Events();
        vm.PlotWidth = 600;
        await vm.LoadAsync(Window);

        Assert.Single(vm.Markers);
        Assert.Equal(3, vm.Markers[0].Events.Count);

        // Points at 100, 140 and 180px (40px apart, wider than MarkerSpacing = 32px) stay separate.
        _logs.Events.Clear();
        _logs.Events.AddRange([
            Event(4, start.AddSeconds(3600 * 1.00), "reboot", 4),
            Event(5, start.AddSeconds(3600 * 1.40), "reboot", 4),
            Event(6, start.AddSeconds(3600 * 1.80), "reboot", 4),
        ]);
        await vm.LoadAsync(Window);

        Assert.Equal(3, vm.Markers.Count);
    }

    [Fact]
    public async Task Dispose_PreventsFutureEventReads()
    {
        _logs.Events.Add(Event(1, Now.AddHours(-2), "reboot", 4));
        var vm = Events();
        vm.Dispose();

        await vm.LoadAsync(Window);
        vm.ShowGraylog = true;

        Assert.Equal(0, _logs.Reads);
        Assert.Empty(_graylog.Queries);
    }

    [Fact]
    public async Task PortGraph_WithUnknownPortId_ExcludesOtherPortsInterfaceEvents()
    {
        _logs.Events.AddRange([
            Event(1, Now.AddHours(-2), "interface", 4, reference: 42),
            Event(2, Now.AddHours(-1), "reboot", 4),
        ]);
        var events = new GraphEventsViewModel(() => new Device { DeviceId = 7 }, Client(), _graylog.Api, _unimus.Api, Settings(), NullLogger.Instance, new FixedTime(), TimeZoneInfo.Utc);
        var vm = new GraphsSectionViewModel(7, Client(), Settings(), NullLogger.Instance, events);
        vm.TimeRange.ShowWindow(Window);

        await vm.ShowPortGraphAsync("eth0", "port_bits");
        await WaitForAsync(() => (vm.CurrentSvg is not null && !events.IsLoading) || vm.HasError);

        Assert.Equal(0, events.PortId);
        Assert.Single(events.Listed);
        Assert.Equal(GraphEventCategory.Reboot, events.Listed[0].Event.Category);
    }

    private static async Task WaitForAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    private static DateTime Written(DateTimeOffset time) => DateTime.SpecifyKind(time.UtcDateTime, DateTimeKind.Unspecified);

    private static EventLogEntry Event(int id, DateTimeOffset at, string type, int severity, int? reference = null) => new()
    {
        Id = id,
        DeviceId = 1,
        Timestamp = Written(at),
        Type = type,
        Severity = severity,
        Message = $"{type} on router.example.net",
        AdditionalData = reference is null ? null : new() { ["reference"] = JsonSerializer.SerializeToElement(reference) },
    };

    private static UnimusBackup Backup(int id, DateTimeOffset since) => new() { Id = id, ValidSince = since.ToUnixTimeSeconds(), ValidUntil = Now.ToUnixTimeSeconds() };

    private static GraylogMessageEnvelope Message(string id, DateTimeOffset at, int level) => new()
    {
        Message = new GraylogMessage(new Dictionary<string, JsonElement>
        {
            ["_id"] = JsonSerializer.SerializeToElement(id),
            ["timestamp"] = JsonSerializer.SerializeToElement(at.ToString("O")),
            ["level"] = JsonSerializer.SerializeToElement(level),
            ["message"] = JsonSerializer.SerializeToElement("link down"),
        }),
    };

    private ILibreNmsClient Client()
    {
        var devices = Proxy<IDevicesApi>((method, _) => method.Name == nameof(IDevicesApi.GetOutagesAsync)
            ? Task.FromResult<IReadOnlyList<DeviceOutage>>(_outages.ToList())
            : throw new NotSupportedException(method.Name));
        var rules = Proxy<IAlertRulesApi>((_, _) => Task.FromResult<IReadOnlyList<AlertRule>>([]));
        var ports = Proxy<IPortsApi>((_, _) => Task.FromResult<IReadOnlyList<Port>>([]));
        var graphs = Proxy<IGraphsApi>((method, args) => method.Name switch
        {
            nameof(IGraphsApi.ListAsync) => Task.FromResult<IReadOnlyList<GraphType>>([new GraphType { Name = "device_ping_perf", Description = "Ping" }, new GraphType { Name = "device_uptime", Description = "Uptime" }]),
            nameof(IGraphsApi.ListHealthAsync) or nameof(IGraphsApi.ListWirelessAsync) => Task.FromResult<IReadOnlyList<GraphType>>([]),
            nameof(IGraphsApi.SupportsComparison) => false,
            nameof(IGraphsApi.GetImageAsync) => Task.FromResult(new GraphImage((GraphImageRequest)args![0]!, Svg, ((GraphImageRequest)args[0]!).Range, null)),
            _ => throw new NotSupportedException(method.Name),
        });
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Logs" => _logs,
            "get_Devices" => devices,
            "get_Rules" => rules,
            "get_Ports" => ports,
            "get_Graphs" => graphs,
            "get_Connection" => null,
            _ => throw new NotSupportedException(method.Name),
        });
    }

    /// <summary>A graph with an axis, so its plot can be found.</summary>
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="681" height="339" viewBox="0 0 681 339"><path fill="none" stroke-width="0.6" stroke="rgb(12%, 12%, 12%)" stroke-opacity="1" d="M 47 215 L 655 215 "/></svg>""";

    private static ISettingsStore Settings()
    {
        var settings = new AppSettings();
        return Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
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

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A device's logs, newest first, read up to a time as LibreNMS does.</summary>
    private sealed class FakeLogs : ILogsApi
    {
        public List<EventLogEntry> Events { get; } = [];

        public int Reads { get; private set; }

        /// <summary>Holds the next reads until it completes.</summary>
        public Task? Gate { get; set; }

        public bool CanReadUpTo => true;

        public Task<IReadOnlyList<EventLogEntry>> ListEventLogAsync(int? deviceId, int limit = 50, CancellationToken cancellationToken = default)
            => Answer(Events, limit);

        public Task<IReadOnlyList<EventLogEntry>> ListEventLogUpToAsync(int? deviceId, DateTime upTo, int limit, CancellationToken cancellationToken = default)
            => Answer(Events.Where(e => e.Timestamp <= upTo), limit);

        public Task<IReadOnlyList<AlertLogEntry>> ListAlertLogAsync(int? deviceId, int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AlertLogEntry>>([]);

        public Task<IReadOnlyList<AlertLogEntry>> ListAlertLogUpToAsync(int? deviceId, DateTime upTo, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AlertLogEntry>>([]);

        public Task<AlertLogEntry?> GetLatestForRuleAsync(int deviceId, int ruleId, int searchDepth = 50, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        private async Task<IReadOnlyList<EventLogEntry>> Answer(IEnumerable<EventLogEntry> entries, int limit)
        {
            Reads++;
            if (Gate is { } gate)
            {
                await gate;
            }

            return entries.OrderByDescending(e => e.Timestamp).Take(limit).ToList();
        }
    }

    /// <summary>Graylog's relative search: messages from so many seconds back to now, sorted and paged.</summary>
    private sealed class FakeGraylog
    {
        public FakeGraylog()
        {
            Api = Proxy<IGraylogApi>((method, args) => method.Name switch
            {
                "get_IsConfigured" => true,
                nameof(IGraylogApi.SearchAsync) => Search((string)args![0]!, (int)args[1]!, (int)args[2]!, (int)args[3]!, (string?)args[4]),
                _ => throw new NotSupportedException(method.Name),
            });
        }

        public IGraylogApi Api { get; }

        public Exception? Fail { get; set; }

        public List<GraylogMessageEnvelope> Messages { get; } = [];

        public List<string> Queries { get; } = [];

        private Task<GraylogSearchResult> Search(string query, int range, int limit, int offset, string? sort)
        {
            Queries.Add(query);
            if (Fail is { } fail)
            {
                return Task.FromException<GraylogSearchResult>(fail);
            }

            var matching = Messages.Where(m => range == 0 || m.Message.Timestamp >= Now.AddSeconds(-range)).ToList();
            var sorted = sort == "timestamp:asc" ? matching.OrderBy(m => m.Message.Timestamp) : matching.OrderByDescending(m => m.Message.Timestamp);
            return Task.FromResult(new GraylogSearchResult { TotalResults = matching.Count, Messages = sorted.Skip(offset).Take(limit).ToList() });
        }
    }

    /// <summary>Unimus's devices and one device's paged backups, recording each call.</summary>
    private sealed class FakeUnimus
    {
        public FakeUnimus()
        {
            Api = Proxy<IUnimusApi>((method, args) =>
            {
                if (method.Name == "get_IsConfigured")
                {
                    return true;
                }

                Calls.Add(method.Name);
                return method.Name switch
                {
                    nameof(IUnimusApi.ListAllDevicesAsync) => Task.FromResult<IReadOnlyList<UnimusDevice>>(Devices.ToList()),
                    nameof(IUnimusApi.GetBackupsAsync) => Task.FromResult(new UnimusBackupPage
                    {
                        Backups = Backups.Skip((int)args![1]! * (int)args[2]!).Take((int)args[2]!).ToList(),
                        TotalCount = Backups.Count,
                        TotalPages = 1,
                    }),
                    _ => throw new NotSupportedException(method.Name),
                };
            });
        }

        public IUnimusApi Api { get; }

        public List<string> Calls { get; } = [];

        public List<UnimusDevice> Devices { get; } = [];

        public List<UnimusBackup> Backups { get; } = [];
    }
}
