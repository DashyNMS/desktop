using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// The Dependencies page, map and dialogs over a made-up network (#306-#308),
/// with a stand-in for LibreNMS that keeps each device's parents. Shared with
/// the headless UI tests, so the views are tested on the real view models.
/// </summary>
internal sealed class DependencyTestHost : IDisposable
{
    public const int Edge = 1, CoreA = 2, CoreB = 3, Dist = 4, AccessA = 5, AccessB = 6, Lone = 7, BranchRouter = 8, BranchSwitch = 9;

    private readonly AlertMonitor _alerts;
    private readonly DeviceMonitor _monitor;
    private EventHandler? _sessionChanged;
    private EventHandler? _membershipChanged;
    private LibreNmsConnection _connection = new(new Uri("https://librenms.example.net/"), "token");

    public DependencyTestHost(Action<DependencyTestHost>? setUp = null)
    {
        Store = Proxy<ISettingsStore>((method, _) =>
        {
            Saves += method.Name == nameof(ISettingsStore.SaveQuietly) ? 1 : 0;
            return method.Name == "get_Current" ? Settings : null;
        });

        // Not connected, so the monitor never polls by itself: a poll is raised here.
        Session = Proxy<ISessionService>((method, args) =>
        {
            switch (method.Name)
            {
                case "get_Connection": return _connection;
                case "add_StateChanged": _sessionChanged += (EventHandler)args![0]!; return null;
                default: return null;
            }
        });
        Membership = Proxy<IDeviceGroupMembershipService>((method, args) =>
        {
            switch (method.Name)
            {
                case "get_GroupNames": return Groups.Keys.Order().ToList();
                case "get_HasLoaded": return true;
                case nameof(IDeviceGroupMembershipService.GroupsFor): return Groups.Where(g => g.Value.Contains((int)args![0]!)).Select(g => g.Key).ToList();
                case "add_Changed": _membershipChanged += (EventHandler)args![0]!; return null;
                default: return null;
            }
        });
        Windows = Proxy<IWindowService>((method, args) =>
        {
            WindowCalls.Add((method.Name, args ?? []));
            return method.Name switch
            {
                nameof(IWindowService.Confirm) => Confirms,
                nameof(IWindowService.ShowEditParentsDialog) => true,
                _ => null,
            };
        });
        var devices = Proxy<IDevicesApi>((method, args) => method.Name switch
        {
            nameof(IDevicesApi.GetParentIdsAsync) => Read((int)args![0]!),
            nameof(IDevicesApi.SetParentsAsync) => Write((int)args![0]!, (IReadOnlyCollection<int>)args[1]!),
            _ => null,
        });
        var ports = Proxy<IPortsApi>((method, _) => method.Name == nameof(IPortsApi.ListAllNamesAsync) ? Task.FromResult<IReadOnlyList<Port>>(Ports) : null);
        Client = Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_Devices" => devices,
            "get_Ports" => ports,
            "get_Permissions" => Permissions,
            _ => null,
        });
        FleetLinks = Proxy<IFleetLinks>((_, _) => LinksError is { } error
            ? Task.FromException<IReadOnlyList<NetworkLink>>(error)
            : Task.FromResult<IReadOnlyList<NetworkLink>>(Links.ToList()));

        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        _alerts = new AlertMonitor(Client, Session, Store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        _monitor = new DeviceMonitor(Client, Session, Store, cache, _alerts, Proxy<IAppActivity>((_, _) => null), NullLogger<DeviceMonitor>.Instance);
        Dependencies = new Dependencies(_monitor, Client, Session, Store, NullLogger<Dependencies>.Instance);
        setUp?.Invoke(this);
    }

    /// <summary>
    /// edge ← core-a, core-b, branch-rtr; both cores ← dist ← access-a, access-b;
    /// branch-rtr (down) ← branch-sw (down); and lone on its own.
    /// </summary>
    public List<Device> Fleet { get; } =
    [
        At(Edge, "edge"), At(CoreA, "core-a"), At(CoreB, "core-b"), At(Dist, "dist"),
        At(AccessA, "access-a", "Office"), At(AccessB, "access-b", "Office"), At(Lone, "lone"),
        At(BranchRouter, "branch-rtr", "Branch", up: false), At(BranchSwitch, "branch-sw", "Branch", up: false),
    ];

    /// <summary>What LibreNMS has. A device not here has no parents.</summary>
    public Dictionary<int, IReadOnlyList<int>> Parents { get; } = new()
    {
        [CoreA] = [Edge], [CoreB] = [Edge], [Dist] = [CoreA, CoreB],
        [AccessA] = [Dist], [AccessB] = [Dist], [BranchRouter] = [Edge], [BranchSwitch] = [BranchRouter],
    };

    public Dictionary<string, int[]> Groups { get; } = new() { ["Access"] = [AccessA, AccessB] };

    public List<NetworkLink> Links { get; } = [];

    public List<Port> Ports { get; } = [];

    public LibreNmsApiException? LinksError { get; set; }

    /// <summary>What a write to a device comes back with instead of being saved.</summary>
    public Dictionary<int, LibreNmsApiException> WriteErrors { get; } = [];

    /// <summary>False for a server that leaves dependencies out of its devices.</summary>
    public bool ReportsParents { get; set; } = true;

    /// <summary>Every write asked for, turned down or not.</summary>
    public int WriteAttempts { get; private set; }

    /// <summary>Runs once a device's parents have been read, before anything is done with them.</summary>
    public Action? ParentsRead { get; set; }

    public HashSet<int> Maintenance { get; } = [];

    public List<(int DeviceId, int[] ParentIds)> Writes { get; } = [];

    public List<(string Name, object?[] Arguments)> WindowCalls { get; } = [];

    public bool Confirms { get; set; } = true;

    public int Saves { get; private set; }

    public AppSettings Settings { get; } = new();

    public ApiPermissions Permissions { get; } = new();

    public ISettingsStore Store { get; }

    public ISessionService Session { get; }

    public IDeviceGroupMembershipService Membership { get; }

    public IWindowService Windows { get; }

    public ILibreNmsClient Client { get; }

    public IFleetLinks FleetLinks { get; }

    public Dependencies Dependencies { get; }

    public static Device At(int id, string name, string location = "DC1", bool up = true, bool disabled = false) =>
        new() { DeviceId = id, Hostname = name, Ip = $"192.0.2.{id % 250}", Location = location, Status = up, Disabled = disabled };

    public static NetworkLink Link(int from, int to, int port = 0) =>
        new() { LocalDeviceId = from, RemoteDeviceId = to, LocalPortId = port, Protocol = "lldp" };

    public DependenciesViewModel Page() => new(Dependencies, Membership, Windows);

    public DependencyMapViewModel Map() => new(Dependencies, Membership, Store, Windows);

    public EditParentsViewModel Editor(ParentChangeKind kind, params int[] deviceIds)
    {
        var editor = new EditParentsViewModel(Dependencies, Client, NullLogger<EditParentsViewModel>.Instance);
        editor.Initialize(deviceIds, kind);
        return editor;
    }

    public SuggestParentsViewModel Suggester()
    {
        var suggester = new SuggestParentsViewModel(Dependencies, FleetLinks, Client, Windows, NullLogger<SuggestParentsViewModel>.Instance);
        suggester.Initialize();
        return suggester;
    }

    public DependencyTestHost Load()
    {
        Poll();
        return this;
    }

    public void Poll()
    {
        StartPoll();
        FinishPoll(Answer());
    }

    public void StartPoll() => Raise("PollStarted", EventArgs.Empty);

    /// <summary>The device list as LibreNMS would send it now.</summary>
    public DevicePollResult Answer() => new()
    {
        Succeeded = true,
        CompletedAt = DateTimeOffset.Now,
        DeviceIdsUnderMaintenance = Maintenance.ToHashSet(),
        Devices = Fleet.Select(d => new Device
        {
            DeviceId = d.DeviceId, Hostname = d.Hostname, Ip = d.Ip, Location = d.Location, Status = d.Status, Disabled = d.Disabled,
            ParentIds = ReportsParents ? Parents.GetValueOrDefault(d.DeviceId, []) : null,
        }).ToList(),
    };

    public void FinishPoll(DevicePollResult result) => Raise("Polled", result);

    public void ChangeServer(string token, Action? beforeItIsHeardOf = null)
    {
        _connection = new(_connection.WebRoot, token);
        beforeItIsHeardOf?.Invoke();
        _sessionChanged?.Invoke(Session, EventArgs.Empty);
    }

    public void RaiseMembershipChanged() => _membershipChanged?.Invoke(Membership, EventArgs.Empty);

    public void Dispose()
    {
        Dependencies.Dispose();
        _monitor.Dispose();
        _alerts.Dispose();
    }

    private Task<IReadOnlyList<int>?> Read(int deviceId)
    {
        var answer = ReportsParents ? Parents.GetValueOrDefault(deviceId, []) : null;
        ParentsRead?.Invoke();
        return Task.FromResult(answer);
    }

    private Task Write(int deviceId, IReadOnlyCollection<int> parentIds)
    {
        WriteAttempts++;
        if (WriteErrors.TryGetValue(deviceId, out var error))
        {
            Permissions.Learn(HttpMethod.Post, $"devices/{deviceId}/parents", error);
            return Task.FromException(error);
        }

        Writes.Add((deviceId, parentIds.ToArray()));
        Parents[deviceId] = parentIds.ToArray();
        return Task.CompletedTask;
    }

    private void Raise(string name, object argument)
    {
        var handler = (Delegate?)typeof(DeviceMonitor).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_monitor);
        handler?.DynamicInvoke(_monitor, argument);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Handler(targetMethod!, args);
            return result is null && targetMethod!.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : result ?? (targetMethod!.ReturnType == typeof(Task) ? Task.CompletedTask : null);
        }
    }
}
