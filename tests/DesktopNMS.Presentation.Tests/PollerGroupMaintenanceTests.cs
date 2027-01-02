using System.Net;
using System.Reflection;
using System.Text;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Demo;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #881: putting a poller group whose pollers are all off into maintenance, and
/// acknowledging existing alerts with any maintenance, over the example network.
/// </summary>
public sealed class PollerGroupMaintenanceTests : IDisposable
{
    private readonly LibreNmsTransport _transport = new(NullLogger<LibreNmsTransport>.Instance) { RetryTransientFailures = false };
    private readonly LibreNmsClient _client;
    private readonly AppSettings _settings = new() { ServerUrl = "https://demo.example.net/" };
    private readonly ISettingsStore _store;
    private readonly Clock _clock = new();
    private readonly List<(int Id, AlertChangeKind Kind)> _selfActions = [];
    private IReadOnlyList<PollerGroupMaintenanceRun> _saved = [];
    private Func<string, string, bool> _refuse = (_, _) => false;
    private Action<MaintenanceScheduleViewModel> _fillIn = _ => { };
    private bool _cancels;
    private readonly List<string> _sent = [];
    private MaintenanceScheduleViewModel? _dialog;
    private PollerGroupMaintenance _maintenance;

    public PollerGroupMaintenanceTests()
    {
        var responder = new DemoResponder();
        _client = new LibreNmsClient(_transport, NullLogger<LibreNmsClient>.Instance);
        _client.Connect(responder.Connection().WithHandler(() => new Handler((method, path) => _refuse(method, path), responder, _sent)));
        _store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? _settings : null);
        _maintenance = Maintenance();
    }

    public void Dispose()
    {
        _client.Dispose();
        _transport.Dispose();
    }

    [Fact]
    public async Task Only_a_group_that_is_all_off_offers_it_and_nothing_happens_until_its_chosen()
    {
        var page = await Page();

        Assert.Equal("Bristol", Assert.Single(page.Groups, g => g.CanStartMaintenance).Title);
        await page.CheckMaintenanceAsync();

        Assert.Null(_dialog);
        Assert.Empty(_maintenance.Active);
        Assert.Equal(2, (await Bristols()).Count(a => !a.IsAcknowledged));
    }

    [Fact]
    public async Task Choosing_it_asks_in_the_usual_dialog_then_shows_it_running()
    {
        var page = await Page();
        var bristol = page.Groups[0];
        bristol.IsExpanded = false;

        bristol.StartMaintenanceCommand.Execute(null);

        Assert.Equal("Schedule maintenance - Bristol", _dialog!.Title);
        Assert.Equal("Covers the 2 devices in this poller group, one window each. They have 2 unacknowledged alerts.", _dialog.CoverageText);
        Assert.Equal((false, true, MaintenanceBehavior.SkipAlerts, "1"), (_dialog.CanChooseStart, _dialog.AcknowledgeAlerts, _dialog.SelectedBehavior.Value, _dialog.DurationHoursText));

        Assert.True(bristol.IsInMaintenance);
        Assert.True(bristol.IsExpanded);
        Assert.False(bristol.CanStartMaintenance);
        Assert.StartsWith("In maintenance until ", bristol.MaintenanceTitle);
        Assert.Equal("2 of 2 devices · 2 alerts acknowledged · acknowledging new ones while DashyNMS is open", bristol.MaintenanceText);
        Assert.Contains(bristol.MaintenanceTitle, bristol.ExpandAccessibleName);
        Assert.All(await Bristols(), a => Assert.Contains("maintenance window \"Bristol\": poller group Bristol", a.Note));

        bristol.StopAcknowledgingCommand.Execute(null);
        Assert.Equal("2 of 2 devices · 2 alerts acknowledged · not acknowledging new ones", bristol.MaintenanceText);
        Assert.False(bristol.IsAcknowledging);
    }

    [Fact]
    public async Task Cancelling_the_dialog_or_saying_no_to_acknowledging_leaves_the_alerts()
    {
        var page = await Page();
        _cancels = true;
        page.Groups[0].StartMaintenanceCommand.Execute(null);

        Assert.NotNull(_dialog);
        Assert.Empty(_maintenance.Active);
        Assert.True(page.Groups[0].CanStartMaintenance);
        Assert.Empty(_sent);

        _cancels = false;
        _fillIn = dialog => dialog.AcknowledgeAlerts = false;
        page.Groups[0].StartMaintenanceCommand.Execute(null);

        Assert.Equal("2 of 2 devices", page.Groups[0].MaintenanceText);
        Assert.False(page.Groups[0].IsAcknowledging);
        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));
    }

    [Fact]
    public async Task Without_permission_the_dialog_says_so_and_nothing_starts()
    {
        _refuse = (method, _) => method == "POST";
        var page = await Page();

        page.Groups[0].StartMaintenanceCommand.Execute(null);

        Assert.StartsWith("Maintenance couldn't be scheduled for any of them:\nbristol-rtr-01", _dialog!.ErrorMessage);
        Assert.Null(_dialog.ConfirmationMessage);
        Assert.True(page.Groups[0].CanStartMaintenance);
        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));
    }

    [Fact]
    public async Task Devices_that_failed_are_named_and_can_be_tried_again()
    {
        var router = (await _client.Devices.ListAsync()).Single(d => d.Hostname!.StartsWith("bristol-rtr-01", StringComparison.Ordinal)).DeviceId;
        _refuse = (method, path) => method == "POST" && path.Contains($"/devices/{router}/", StringComparison.Ordinal);
        var page = await Page();
        var bristol = page.Groups[0];

        bristol.StartMaintenanceCommand.Execute(null);

        Assert.StartsWith("1 of 2 devices · 1 alert acknowledged", bristol.MaintenanceText);
        Assert.StartsWith("Not in maintenance: bristol-rtr-01", bristol.FailedText);

        _refuse = (_, _) => false;
        bristol.RetryCommand.Execute(null);
        await Until(() => !bristol.RetryCommand.IsRunning);

        Assert.False(bristol.HasFailed);
        Assert.StartsWith("2 of 2 devices · 2 alerts acknowledged", bristol.MaintenanceText);
    }

    [Fact]
    public async Task A_refused_acknowledgement_shows_why_on_the_card()
    {
        _refuse = (method, _) => method == "PUT";
        var page = await Page();

        page.Groups[0].StartMaintenanceCommand.Execute(null);

        Assert.True(page.Groups[0].HasMaintenanceProblem);
        Assert.StartsWith("Some alerts couldn't be acknowledged: ", page.Groups[0].MaintenanceProblem);
    }

    [Fact]
    public async Task After_a_restart_it_carries_on_and_the_end_returns_the_alerts()
    {
        (await Page()).Groups[0].StartMaintenanceCommand.Execute(null);

        _maintenance = Maintenance();
        var page = await Page();
        Assert.True(page.Groups[0].IsInMaintenance);

        _clock.Ahead = TimeSpan.FromHours(1);
        await page.CheckMaintenanceAsync();

        Assert.False(page.Groups[0].IsInMaintenance);
        Assert.True(page.Groups[0].CanStartMaintenance);
        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));
        Assert.Empty(_saved);
    }

    /// <summary>The page needn't be open: each alert poll that worked does it.</summary>
    [Fact]
    public async Task An_alert_poll_returns_the_alerts_once_the_window_ends()
    {
        var page = await Page();
        page.Groups[0].StartMaintenanceCommand.Execute(null);
        Assert.All(await Bristols(), a => Assert.True(a.IsAcknowledged));
        using var host = new AlertListTestHost(pollerStatus: page);

        _clock.Ahead = TimeSpan.FromHours(1);
        host.Poll();
        await Until(() => _maintenance.Active.Count == 0);

        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));
    }

    // ------------------------------------------------------------ the same choice for other maintenance

    [Fact]
    public async Task Other_maintenance_only_acknowledges_when_asked_and_says_what_for()
    {
        var bristol = (await _client.Devices.ListAsync()).Where(d => d.PollerGroup == 2).ToList();
        var targets = bristol.Select(d => new MaintenanceTarget(d.DeviceId, d.BestName)).ToList();

        var message = await Schedule(d => d.Initialize(targets[0].DeviceId, targets[0].Name), acknowledge: false);
        Assert.DoesNotContain("alert", message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_selfActions);

        message = await Schedule(d => d.Initialize(targets[0].DeviceId, targets[0].Name), acknowledge: true);
        Assert.EndsWith("\n\nAcknowledged 1 alert.", message);
        Assert.Contains(await Bristols(), a => a.Note?.EndsWith($"maintenance window \"{targets[0].Name}\": device {targets[0].Name}, 1 h, Skip alerts", StringComparison.Ordinal) == true);
        Assert.Equal(AlertChangeKind.Acknowledged, Assert.Single(_selfActions).Kind);

        message = await Schedule(d => d.Initialize(targets), acknowledge: true);
        Assert.StartsWith("Maintenance scheduled for all 2 devices.\n\nAcknowledged 1 ", message);
        Assert.Contains(await Bristols(), a => a.Note?.EndsWith("maintenance window \"Maintenance for 2 devices\": 2 devices, 1 h, Skip alerts", StringComparison.Ordinal) == true);

        // The note names a window there is: each is called that in LibreNMS too.
        Assert.Equal(2, _sent.Count(s => s.Contains("/maintenance", StringComparison.Ordinal) && s.Contains("\"Maintenance for 2 devices\"", StringComparison.Ordinal)));

        message = await Schedule(d => d.Initialize(targets), acknowledge: true);
        Assert.EndsWith("\n\nThere were no alerts to acknowledge.", message);
    }

    [Fact]
    public void The_title_shown_for_several_devices_is_the_one_they_will_get()
    {
        var dialog = Dialog();
        dialog.Initialize([new MaintenanceTarget(1, "a"), new MaintenanceTarget(2, "b")]);
        var raised = 0;
        dialog.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(dialog.TitlePlaceholder) ? 1 : 0;

        Assert.Equal("Each device's own name", dialog.TitlePlaceholder);
        dialog.AcknowledgeAlerts = true;
        Assert.Equal("Maintenance for 2 devices", dialog.TitlePlaceholder);
        dialog.StartNow = false;
        Assert.Equal("Each device's own name", dialog.TitlePlaceholder);
        Assert.Equal(2, raised);
    }

    [Fact]
    public async Task A_group_and_a_location_acknowledge_the_devices_they_cover()
    {
        var place = (await Bristols()).Select(a => a.DeviceId).ToHashSet();
        var location = (await _client.Devices.ListAsync()).First(d => place.Contains(d.DeviceId)).Location!;
        var id = (await _client.Locations.ListAsync()).Single(l => l.Name == location).Id;

        await Schedule(d => d.Initialize(new MaintenanceScope(MaintenanceScopeKind.Location, id, location)), acknowledge: true);
        Assert.All(await Bristols(), a => Assert.Contains($"location {location}, 1 h", a.Note));

        var groups = await _client.DeviceGroups.ListAsync();
        var members = new Dictionary<int, IReadOnlyList<int>>();
        foreach (var group in groups)
        {
            members[group.Id] = await _client.DeviceGroups.GetMemberDeviceIdsAsync(group.Id);
        }

        var open = (await _client.Alerts.ListAsync(AlertQuery.Open)).Where(a => !a.IsAcknowledged).ToList();
        var chosen = groups.First(g => open.Any(a => members[g.Id].Contains(a.DeviceId)));
        await Schedule(d => d.Initialize(new MaintenanceScope(MaintenanceScopeKind.Group, chosen.Id, chosen.Name!)), acknowledge: true);

        var after = await _client.Alerts.ListAsync(AlertQuery.Open);
        Assert.All(after.Where(a => members[chosen.Id].Contains(a.DeviceId)), a => Assert.True(a.IsAcknowledged));
        Assert.Contains(after, a => a.Note?.Contains($"device group {chosen.Name}, 1 h", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_window_for_later_acknowledges_nothing_and_a_refusal_doesnt_hide_the_window()
    {
        var alert = (await Bristols())[0];
        await Schedule(d =>
        {
            d.Initialize(alert.DeviceId, "bristol");
            d.IsScheduledForLater = true;
        }, acknowledge: true);
        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));

        _refuse = (method, path) => path.Contains("/alerts", StringComparison.Ordinal);
        var message = await Schedule(d => d.Initialize(alert.DeviceId, "bristol"), acknowledge: true);
        Assert.Contains("\n\nTheir alerts couldn't be acknowledged. ", message);
    }

    /// <summary>The form stays usable while LibreNMS answers, but what was sent is what counts.</summary>
    [Fact]
    public async Task Changing_the_form_while_it_schedules_doesnt_acknowledge_a_later_window()
    {
        var alert = (await Bristols())[0];
        var dialog = Dialog();
        dialog.Initialize(alert.DeviceId, "bristol");
        dialog.IsScheduledForLater = true;
        _refuse = (method, _) =>
        {
            if (method == "POST")
            {
                dialog.StartNow = true;
                dialog.AcknowledgeAlerts = true;
            }

            return false;
        };

        dialog.SaveCommand.Execute(null);
        await Until(() => !dialog.SaveCommand.IsRunning);

        Assert.True(dialog.AcknowledgeAlerts);
        Assert.NotNull(dialog.ConfirmationMessage);
        Assert.All(await Bristols(), a => Assert.False(a.IsAcknowledged));
    }

    private async Task<string> Schedule(Action<MaintenanceScheduleViewModel> initialize, bool acknowledge)
    {
        var dialog = Dialog();
        initialize(dialog);
        Assert.False(dialog.AcknowledgeAlerts);
        dialog.AcknowledgeAlerts = acknowledge;
        await dialog.CoverageLoad;
        dialog.SaveCommand.Execute(null);
        await Until(() => !dialog.SaveCommand.IsRunning);
        Assert.Null(dialog.ErrorMessage);
        return dialog.ConfirmationMessage!;
    }

    private PollerGroupMaintenance Maintenance() => new(
        _client,
        _store,
        Proxy<IPollerGroupMaintenanceStore>((method, args) =>
        {
            if (method.Name == nameof(IPollerGroupMaintenanceStore.Load))
            {
                return _saved;
            }

            _saved = (IReadOnlyList<PollerGroupMaintenanceRun>)args![0]!;
            return null;
        }),
        NullLogger<PollerGroupMaintenance>.Instance,
        time: _clock);

    private MaintenanceScheduleViewModel Dialog() => new(_client, NullLogger<MaintenanceScheduleViewModel>.Instance, _maintenance, Proxy<ISelfActionTracker>((_, args) =>
    {
        _selfActions.Add(((int)args![0]!, (AlertChangeKind)args[1]!));
        return null;
    }));

    private async Task<PollerStatusViewModel> Page()
    {
        var devices = await _client.Devices.ListAsync();
        var cache = Proxy<IDeviceCache>((method, _) => method.Name switch
        {
            "get_All" => devices,
            nameof(IDeviceCache.EnsureCurrentAsync) => Task.CompletedTask,
            _ => null,
        });
        var windows = Proxy<IWindowService>((method, args) =>
        {
            if (method.Name != nameof(IWindowService.ShowScheduleMaintenanceDialog))
            {
                return null;
            }

            _dialog = Dialog();
            _dialog.Initialize(Assert.IsType<MaintenanceScope>(args![0]));
            return Task.Run(async () =>
            {
                await _dialog.CoverageLoad;
                _fillIn(_dialog);
                if (_cancels)
                {
                    return null;
                }

                _dialog.SaveCommand.Execute(null);
                await Until(() => !_dialog.SaveCommand.IsRunning);
                return _dialog.ConfirmationMessage;
            }).GetAwaiter().GetResult();
        });
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var page = new PollerStatusViewModel(_client, session, _store, cache, windows, _maintenance, NullLogger<PollerStatusViewModel>.Instance, loadGrouped: () => true, saveGrouped: _ => { });
        page.OnShown();
        await Until(() => !page.IsBusy);
        Assert.Equal("Bristol", page.Groups[0].Title);
        return page;
    }

    private async Task<IReadOnlyList<Alert>> Bristols()
        => (await _client.Alerts.ListAsync(AlertQuery.Open)).Where(a => a.Hostname!.StartsWith("bristol", StringComparison.Ordinal)).ToList();

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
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

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
    }

    private sealed class Handler(Func<string, string, bool> refuse, DemoResponder responder, List<string> sent) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            var body = request.Content is { } content ? await content.ReadAsStringAsync(cancellationToken) : null;
            if (body is not null)
            {
                lock (sent)
                {
                    sent.Add($"{path} {body}");
                }
            }

            var (status, answer) = refuse(request.Method.Method, path)
                ? (403, """{"status":"error","message":"This action is unauthorized."}""")
                : responder.Respond(request.Method.Method, path, body) is var said ? (said.Status, said.Body) : default;
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
