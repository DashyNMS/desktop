using System.Net;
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

/// <summary>Server → Poller Status and Poller Performance (#49).</summary>
public sealed class PollerPagesTests
{
    private readonly FakePollers _api = new();
    private readonly List<int> _opened = [];
    private LibreNmsConnection _connection = new(new Uri("https://librenms.example.net/"), "token");
    private EventHandler? _stateChanged;

    [Fact]
    public void Silent_pollers_come_first_and_say_what_that_means()
    {
        _api.Pollers =
        [
            Node(1, "poller-a", "0", secondsAgo: 30, devices: 12, load: 0.4),
            Node(2, "poller-b", "2", secondsAgo: 19 * 60, devices: 3, load: 0.1),
        ];
        _api.Log = [Poll("a-sw-01", 0), Poll("b-sw-01", 2, minutesAgo: 20), Poll("b-sw-02", 2, minutesAgo: 20)];
        _api.Overdue = [_api.Log[1], _api.Log[2]];
        var vm = Status();

        vm.OnShown();

        Assert.Equal(["poller-b", "poller-a"], vm.Pollers.Select(p => p.Name));
        Assert.Equal("2 pollers · 1 not reporting · 2 of 3 devices overdue a poll", vm.SummaryText);
        var silent = vm.Selected!;
        Assert.Equal("Not reporting", silent.StatusText);
        Assert.Equal("Not heard from for 19 minutes. It should report every 5 minutes. Unless another poller serves Branch, devices there aren't being polled.", silent.Notice);
        Assert.Equal("Show its 2 overdue devices", silent.OverdueText);
        Assert.False(vm.Pollers[1].HasNotice);
        Assert.False(vm.Pollers[1].ShowOverdue);
        Assert.Equal(("12", "40%"), (vm.Pollers[1].DevicesText, vm.Pollers[1].LoadText));
    }

    [Fact]
    public void A_plain_poller_shows_what_it_knows_and_no_made_up_zeroes()
    {
        _api.Pollers = [new Poller { Id = 1, Name = "nms", LastPolled = DateTime.UtcNow.AddMinutes(-1), Devices = 20, TimeTakenSeconds = 125 }];
        _api.Overdue = [Poll("a-sw-01", 0, minutesAgo: 30)];
        var vm = Status();

        vm.OnShown();

        var poller = Assert.Single(vm.Pollers);
        Assert.Equal(("20", "–", "–", "–", "2 min 5 s"), (poller.DevicesText, poller.GroupsText, poller.PendingText, poller.LoadText, poller.TimeTakenText));
        Assert.False(poller.HasNoFigures);

        // It doesn't say which devices are its own, so it can't claim the overdue one.
        Assert.False(poller.ShowOverdue);
    }

    [Fact]
    public void Polling_that_overruns_its_interval_is_explained()
    {
        _api.Pollers = [Node(1, "poller-a", "0", secondsAgo: 30, devices: 90, load: 1.2)];
        var vm = Status();

        vm.OnShown();

        Assert.True(vm.Selected!.IsReporting);
        Assert.Equal("120%", vm.Selected.LoadText);
        Assert.Contains("polled late", vm.Selected.Notice);
    }

    [Fact]
    public void Pollers_still_show_when_the_log_is_refused()
    {
        _api.Pollers = [Node(1, "poller-a", "0", secondsAgo: 30, devices: 12, load: 0.4)];
        _api.LogError = new LibreNmsApiException("no", HttpStatusCode.Forbidden);
        var vm = Status();

        vm.OnShown();

        Assert.Equal(PollerPageProblem.None, vm.Problem);
        Assert.Equal("1 poller · all reporting", vm.SummaryText);
    }

    [Fact]
    public void A_refresh_keeps_the_poller_that_was_selected()
    {
        _api.Pollers = [Node(1, "poller-a", "0", 30, 1, 0.1), Node(2, "poller-b", "0", 30, 1, 0.1)];
        var vm = Status();
        vm.OnShown();
        vm.Selected = vm.Pollers[1];

        _api.Pollers = [Node(1, "poller-a", "0", 30, 1, 0.1), Node(2, "poller-b", "0", 30, 7, 0.1)];
        vm.RefreshCommand.Execute(null);

        Assert.Same(vm.Pollers[1], vm.Selected);
        Assert.Equal("7", vm.Selected!.DevicesText);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, PollerPageProblem.NotAllowed)]
    [InlineData(HttpStatusCode.NotFound, PollerPageProblem.ServerTooOld)]
    [InlineData(HttpStatusCode.InternalServerError, PollerPageProblem.Failed)]
    public void A_failed_first_load_says_why_and_never_that_there_are_none(HttpStatusCode code, PollerPageProblem expected)
    {
        _api.PollersError = _api.LogError = new LibreNmsApiException("no", code);

        foreach (var vm in new PollerPageViewModel[] { Status(), Performance() })
        {
            vm.OnShown();

            Assert.Equal(expected, vm.Problem);
            Assert.False(vm.ShowEmpty);
            Assert.False(vm.ShowStaleBanner);
            Assert.False(vm.IsBusy);
            Assert.Equal((expected == PollerPageProblem.NotAllowed, expected == PollerPageProblem.ServerTooOld, expected == PollerPageProblem.Failed),
                (vm.ShowNotAllowed, vm.ShowServerTooOld, vm.ShowFailed));
        }
    }

    [Fact]
    public void A_failed_refresh_keeps_the_rows_and_says_they_are_old()
    {
        _api.Log = [Poll("a-sw-01", 0)];
        var vm = Performance();
        vm.OnShown();

        _api.LogError = new LibreNmsApiException("no", HttpStatusCode.InternalServerError);
        vm.RefreshCommand.Execute(null);

        Assert.Single(vm.Devices);
        Assert.True(vm.ShowStaleBanner);
        Assert.False(vm.ShowFailed);
        Assert.True(vm.LoadState.HasVisibleItems);
    }

    [Fact]
    public void None_at_all_is_empty_rather_than_a_problem()
    {
        var status = Status();
        var performance = Performance();

        status.OnShown();
        performance.OnShown();

        Assert.True(status.ShowEmpty);
        Assert.True(performance.ShowEmpty);
    }

    [Fact]
    public void Overdue_devices_come_first_then_never_polled_then_the_slowest()
    {
        LoadMixedLog();
        var vm = Performance();

        vm.OnShown();

        Assert.Equal(["late-sw", "new-sw", "slow-sw", "quick-sw"], Shown(vm));
        Assert.Equal("4 devices · 1 overdue a poll · 1 never polled · slowest took 48.2 s", vm.SummaryText);
        Assert.Equal((4, 1, 2, 1), (vm.AllCount, vm.OverdueCount, vm.OnTimeCount, vm.NeverPolledCount));

        // LibreNMS sends 0 seconds for a device it never polled.
        var never = vm.Devices.Single(d => d.IsNeverPolled);
        Assert.Equal(("Never", "–"), (never.LastPolledText, never.TimeTakenText));
    }

    [Fact]
    public void Chips_search_and_a_pollers_groups_narrow_the_list()
    {
        LoadMixedLog();
        var vm = Performance();
        vm.OnShown();

        vm.Filter = DevicePollFilter.OnTime;
        Assert.Equal(["slow-sw", "quick-sw"], Shown(vm));

        vm.SearchText = "branch";
        Assert.Equal(["slow-sw"], Shown(vm));

        // A poller's link starts afresh rather than adding to the search in use.
        vm.ShowOverdueIn([2], "Branch");
        Assert.Equal(["late-sw"], Shown(vm));
        Assert.Equal((2, 1), (vm.AllCount, vm.OverdueCount));
        Assert.Empty(vm.SearchText);

        vm.ShowOverdueIn([0], "General");
        Assert.True(vm.LoadState.IsNoMatches);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(4, vm.DevicesView.Count);
        Assert.False(vm.HasAnyFilterApplied);
    }

    [Fact]
    public void A_device_opens_when_its_hostname_is_in_the_device_list()
    {
        _api.Log = [Poll("A-SW-01.example.net", 0), Poll("unknown-sw", 0)];
        var vm = Performance(new Device { DeviceId = 42, Hostname = "a-sw-01.example.net" });
        vm.OnShown();

        var known = vm.Devices[0];
        known.OpenCommand.Execute(null);

        Assert.Equal([42], _opened);
        Assert.False(vm.Devices[1].OpenCommand.CanExecute(null));
        Assert.Equal("unknown-sw", vm.Devices[1].Name);
    }

    [Fact]
    public void A_page_loads_when_shown_again_only_once_it_is_out_of_date()
    {
        var vm = Status();
        vm.OnShown();
        vm.OnHidden();
        vm.OnShown();

        Assert.Equal(1, _api.PollerCalls);
    }

    [Fact]
    public void A_pollers_link_shows_devices_that_fell_behind_since_the_page_last_loaded()
    {
        _api.Log = [Poll("b-sw-01", 2)];
        var vm = Performance();
        vm.OnShown();
        vm.OnHidden();

        _api.Log = _api.Overdue = [Poll("b-sw-01", 2, minutesAgo: 20)];
        vm.ShowOverdueIn([2], "Branch");
        vm.OnShown();

        Assert.Equal(["b-sw-01"], Shown(vm));
    }

    [Fact]
    public async Task An_answer_that_was_already_old_is_fetched_again()
    {
        var vm = Performance();
        var slow = _api.Hold();
        vm.OnShown();

        // The link is followed while the page's own refresh is still on its way.
        vm.ShowOverdueIn([2], "Branch");
        slow.SetResult();
        await Idle(vm);
        vm.OnHidden();
        _api.Log = _api.Overdue = [Poll("b-sw-01", 2, minutesAgo: 20)];
        vm.OnShown();

        Assert.Equal(["b-sw-01"], Shown(vm));
    }

    [Fact]
    public async Task Another_servers_rows_go_at_once_and_its_late_answer_is_dropped()
    {
        _api.Pollers = [Node(1, "old-poller", "0", 30, 1, 0.1)];
        _api.Log = [Poll("old-sw", 0)];
        var (status, performance) = (Status(), Performance());
        status.OnShown();
        performance.OnShown();

        // The same server again keeps them.
        _stateChanged?.Invoke(this, EventArgs.Empty);
        Assert.Single(status.Pollers);
        Assert.Single(performance.Devices);

        var slow = _api.Hold();
        status.RefreshCommand.Execute(null);
        performance.RefreshCommand.Execute(null);
        _connection = new LibreNmsConnection(new Uri("https://other.example.net/"), "token");
        _stateChanged?.Invoke(this, EventArgs.Empty);
        slow.SetResult();
        await Idle(status);
        await Idle(performance);

        Assert.Empty(status.Pollers);
        Assert.False(status.HasSelection);
        Assert.Empty(performance.Devices);
        Assert.True(performance.LoadState.IsLoading);
        Assert.False(performance.ShowEmpty);
        Assert.Equal("never", performance.LastUpdatedText);

        // What the new server can't answer is its own problem, with nothing old beside it.
        _api.LogError = new LibreNmsApiException("no", HttpStatusCode.Forbidden);
        performance.OnHidden();
        performance.OnShown();
        Assert.True(performance.ShowNotAllowed);
        Assert.False(performance.ShowStaleBanner);
    }

    [Fact]
    public void A_page_waits_until_the_window_is_back_to_load()
    {
        _api.Log = [Poll("sw", 0)];
        var vm = Performance();
        var main = new AlertListTestHost(vm).Main;

        // Started somewhere with nothing to leave: the host's Dashboard is only a stand-in.
        typeof(MainViewModel).GetField("_selectedTab", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, MainTab.Devices);

        main.OnWindowVisibilityChanged(false);

        // The host's Neighbours and Logs can only be hidden: showing either behind the window would throw.
        main.SelectedTab = MainTab.Neighbours;
        main.SelectedTab = MainTab.LogsEvents;
        main.SelectedTab = MainTab.ServerPollerPerformance;
        Assert.Empty(vm.Devices);

        main.OnWindowVisibilityChanged(true);
        Assert.Single(vm.Devices);
    }

    /// <summary>A held answer resumes the page through the test's own context, so not always before SetResult returns.</summary>
    private static async Task Idle(PollerPageViewModel page)
    {
        for (var i = 0; i < 2000 && page.IsBusy; i++)
        {
            await Task.Delay(1);
        }

        Assert.False(page.IsBusy);
    }

    private void LoadMixedLog()
    {
        _api.Log =
        [
            Poll("quick-sw", 0, seconds: 2),
            Poll("slow-sw", 2, seconds: 48.2),
            new DevicePoll { Hostname = "new-sw", PollerGroup = "General", TimeTakenSeconds = 0 },
            Poll("late-sw", 2, minutesAgo: 20, seconds: 5),
        ];
        _api.Overdue = [_api.Log[3]];
    }

    private static IEnumerable<string> Shown(PollerPerformanceViewModel vm) => vm.DevicesView.OfItems<DevicePollItemViewModel>().Select(d => d.Name);

    private static Poller Node(int id, string name, string groups, int secondsAgo, int devices, double load) => new()
    {
        Id = id,
        Name = name,
        NodeId = $"node-{id}",
        Groups = groups,
        LastReport = DateTime.UtcNow.AddSeconds(-secondsAgo),
        Jobs = [new PollerJob { Type = "poller", Devices = devices, Workers = 1, FrequencySeconds = 300, WorkerSeconds = load * 300 }],
    };

    private static DevicePoll Poll(string host, int group, double minutesAgo = 1, double seconds = 1) => new()
    {
        Hostname = host,
        PollerGroupId = group,
        PollerGroup = group == 0 ? "General" : "Branch",
        LastPolled = DateTime.UtcNow.AddMinutes(-minutesAgo),
        TimeTakenSeconds = seconds,
    };

    private PollerStatusViewModel Status() => new(Client(), Session(), Settings(), NullLogger<PollerStatusViewModel>.Instance);

    private PollerPerformanceViewModel Performance(params Device[] devices)
    {
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => devices,
            nameof(IDeviceCache.EnsureCurrentAsync) => Task.CompletedTask,
            _ => null,
        });
        var windows = Proxy<IWindowService>((method, args) =>
        {
            if (method.Name == nameof(IWindowService.ShowDeviceDetail))
            {
                _opened.Add((int)args![0]!);
            }

            return null;
        });
        return new(Client(), Session(), Settings(), cache, windows, NullLogger<PollerPerformanceViewModel>.Instance);
    }

    private ILibreNmsClient Client()
    {
        var groups = Proxy<IPollerGroupsApi>((_, _) => Task.FromResult<IReadOnlyList<PollerGroup>>([new PollerGroup { Id = 2, GroupName = "Branch" }]));
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Pollers" => _api,
            "get_PollerGroups" => groups,
            _ => null,
        });
    }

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
        var settings = new AppSettings { ServerTimestampsAreUtc = true };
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

    private sealed class FakePollers : IPollersApi
    {
        public IReadOnlyList<Poller> Pollers { get; set; } = [];

        public IReadOnlyList<DevicePoll> Log { get; set; } = [];

        public IReadOnlyList<DevicePoll> Overdue { get; set; } = [];

        public LibreNmsApiException? PollersError { get; set; }

        public LibreNmsApiException? LogError { get; set; }

        public int PollerCalls { get; private set; }

        private TaskCompletionSource? _held;

        /// <summary>Every call from now waits for the returned source, and answers with what there was when it was made.</summary>
        public TaskCompletionSource Hold() => _held = new TaskCompletionSource();

        private async Task<T> AnswerAsync<T>(Task<T> answer)
        {
            if (_held is { Task.IsCompleted: false } held)
            {
                await held.Task;
            }

            return await answer;
        }

        public Task<IReadOnlyList<Poller>> ListAsync(CancellationToken cancellationToken = default)
        {
            PollerCalls++;
            return AnswerAsync(PollersError is { } error ? Task.FromException<IReadOnlyList<Poller>>(error) : Task.FromResult(Pollers));
        }

        public Task<IReadOnlyList<DevicePoll>> ListDevicePollsAsync(bool overdueOnly = false, CancellationToken cancellationToken = default)
            => AnswerAsync(LogError is { } error ? Task.FromException<IReadOnlyList<DevicePoll>>(error) : Task.FromResult(overdueOnly ? Overdue : Log));
    }
}
