using System.Reflection;
using System.Runtime.CompilerServices;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Demo;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// The Alerts tab's real view model over made-up alerts (#832, #833), polled by
/// hand. Shared with the headless UI tests, so the view is tested on the real
/// one. The other tabs' view models are there only to be subscribed to.
/// </summary>
internal sealed class AlertListTestHost : IDisposable
{
    private readonly AlertMonitor _monitor;
    private readonly AppSettings _settings = new();

    public AlertListTestHost(PollerPerformanceViewModel? pollerPerformance = null, BackupsViewModel? backups = null, DesktopNMS.Core.Backups.IConfigBackupSource? backupSource = null, RoutingPages? routing = null, PollerStatusViewModel? pollerStatus = null)
    {
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? _settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var alerts = Proxy<IAlertsApi>((method, args) => method.Name switch
        {
            nameof(IAlertsApi.ListAsync) => ReadsLeft-- == 0
                ? throw new LibreNmsApiException("Not answering", System.Net.HttpStatusCode.InternalServerError)
                : Task.FromResult<IReadOnlyList<Alert>>(Server.ToList()),
            nameof(IAlertsApi.AcknowledgeAsync) => Write((int)args![0]!, 2),
            nameof(IAlertsApi.UnmuteAsync) => Write((int)args![0]!, 1),
            _ => null,
        });
        var logs = Proxy<ILogsApi>((method, _) => throw new LibreNmsApiException("Not in this test", System.Net.HttpStatusCode.NotFound));
        var rules = Proxy<IAlertRulesApi>((method, _) => method.Name == nameof(IAlertRulesApi.GetAsync)
            ? Task.FromResult<AlertRule?>(new AlertRule { NotifyPerEntity = true, MaxEntities = 10 })
            : null);
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Alerts" => alerts,
            "get_Rules" => rules,
            "get_Logs" => logs,
            "get_Permissions" => new ApiPermissions(),
            "get_Failover" => _failover,
            _ => null,
        });
        var membership = Proxy<IDeviceGroupMembershipService>((method, _) => method.Name switch
        {
            "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) => Array.Empty<string>(),
            _ => null,
        });

        _monitor = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        Main = new MainViewModel(
            client, session, store, _monitor, cache, Proxy<IAlertRuleCache>((_, _) => null), membership,
            Proxy<IWindowService>((_, _) => null),
            Idle<DeviceListViewModel>(), Idle<HealthViewModel>(), Idle<IntelligenceViewModel>(), Idle<DashboardViewModel>(),
            Idle<GroupsViewModel>(), Idle<LocationsViewModel>(), Idle<NeighboursViewModel>(), Idle<RulesViewModel>(),
            Idle<TemplatesViewModel>(), Idle<NetworkMapViewModel>(), Idle<GeoMapViewModel>(), Idle<CustomMapsViewModel>(), Logs(),
            Proxy<IGraylogApi>((_, _) => null), Proxy<ISelfActionTracker>((_, _) => null), Proxy<IUpdateCheckService>((_, _) => null),
            Idle<DemoMode>(), Idle<NotificationRuleService>(), NullLogger<MainViewModel>.Instance,
            loadNavPreference: () => true, saveNavPreference: _ => { }, pollerStatus: pollerStatus, pollerPerformance: pollerPerformance,
            backups: backups, backupSource: backupSource, routing: routing);
        Main.ShowAcknowledged = true;
    }

    private readonly ServerFailover _failover = new();

    public MainViewModel Main { get; }

    /// <summary>What LibreNMS holds: acting on an alert changes it here, and <see cref="Poll"/> reads it.</summary>
    public List<Alert> Server { get; } = [];

    /// <summary>Set to have LibreNMS turn down an acknowledgement.</summary>
    public bool RefusesWrites { get; set; }

    /// <summary>Set to have LibreNMS stop answering once this many more alert lists have been read.</summary>
    public int? ReadsLeft { get; set; }

    public static Alert Alert(int id, string severity = "critical", int state = 1, int rule = 1, int minutesAgo = 0) => new()
    {
        Id = id,
        DeviceId = id,
        RuleId = rule,
        Hostname = $"switch-{id:000}.example.net",
        RuleName = $"Rule {rule}",
        SeverityText = severity,
        StateValue = state,
        Timestamp = new DateTime(2026, 1, 1, 12, 0, 0).AddMinutes(-(minutesAgo == 0 ? id : minutesAgo)),
    };

    /// <summary>One of several faults open for the same device and rule, as LibreNMS 26.10 lists them.</summary>
    public static Alert Fault(int id, int state = 1) => new()
    {
        Id = id,
        DeviceId = 1,
        RuleId = 1,
        Source = AlertSource.Fault,
        Hostname = "switch-001.example.net",
        RuleName = "Rule 1",
        SeverityText = "critical",
        StateValue = state,
        Timestamp = new DateTime(2026, 1, 1, 12, 0, 0).AddMinutes(-id),
    };

    /// <summary>The monitor polls on a background loop, so its event is raised directly.</summary>
    public void Poll(IReadOnlyList<Alert>? stale = null)
    {
        var field = typeof(AlertMonitor).GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((EventHandler<AlertPollResult>?)field.GetValue(_monitor))?.Invoke(_monitor, new AlertPollResult
        {
            Succeeded = true,
            Alerts = stale ?? Server.ToList(),
            Changes = [],
            CompletedAt = DateTimeOffset.Now,
            IsFirstPoll = false,
        });
    }

    public void StartPoll()
    {
        var field = typeof(AlertMonitor).GetField("PollStarted", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((EventHandler?)field.GetValue(_monitor))?.Invoke(_monitor, EventArgs.Empty);
    }

    public AlertItemViewModel Row(int id) => Main.Alerts.Single(a => a.Id == id);

    public void Set(int id, int state)
    {
        var at = Server.FindIndex(a => a.Id == id);
        var was = Server[at];
        Server[at] = new Alert
        {
            Id = was.Id, DeviceId = was.DeviceId, RuleId = was.RuleId, Hostname = was.Hostname, RuleName = was.RuleName,
            SeverityText = was.SeverityText, Timestamp = was.Timestamp, Source = was.Source, StateValue = state,
        };
    }

    /// <summary>Runs a command to its end: LibreNMS answers at once here, but through a few awaits.</summary>
    public static async Task Run(AsyncRelayCommand command)
    {
        command.Execute(null);
        for (var i = 0; i < 500 && command.IsRunning; i++)
        {
            await Task.Delay(1);
        }
    }

    public void Dispose()
    {
        Main.Dispose();
        _monitor.Dispose();
    }

    private Task Write(int id, int state)
    {
        if (RefusesWrites)
        {
            throw new LibreNmsApiException("Refused", System.Net.HttpStatusCode.InternalServerError);
        }

        Set(id, state);
        return Task.CompletedTask;
    }

    private static T Idle<T>() where T : class => (T)Idle(typeof(T));

    /// <summary>Never constructed, but with timers to stop: a page is told whenever it's off screen.</summary>
    private static object Idle(Type type)
    {
        var page = RuntimeHelpers.GetUninitializedObject(type);
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(IUiTimer)))
        {
            field.SetValue(page, Proxy<IUiTimer>((_, _) => null));
        }

        return page;
    }

    private static LogsViewModel Logs()
    {
        var page = Idle<LogsViewModel>();
        foreach (var pane in new[] { nameof(LogsViewModel.Graylog), nameof(LogsViewModel.Fleet) })
        {
            typeof(LogsViewModel).GetField($"<{pane}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(page, Idle(typeof(LogsViewModel).GetProperty(pane)!.PropertyType));
        }

        return page;
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, GeoMapTestHost.Stub>();
        ((GeoMapTestHost.Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
