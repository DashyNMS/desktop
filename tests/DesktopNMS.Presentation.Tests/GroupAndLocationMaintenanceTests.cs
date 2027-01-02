using System.Net;
using System.Reflection;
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
/// #838: one maintenance window for a whole device group or location, which
/// says how many devices it covers first and is off where there are none.
/// </summary>
public sealed class GroupAndLocationMaintenanceTests
{
    private static readonly MaintenanceScope Group = new(MaintenanceScopeKind.Group, 4, "Core switches");
    private static readonly MaintenanceScope Location = new(MaintenanceScopeKind.Location, 7, "Example site");

    private readonly List<(string Api, int Id, DeviceMaintenanceRequest Request)> _scheduled = [];
    private Task<IReadOnlyList<int>> _members = Task.FromResult<IReadOnlyList<int>>([1, 2, 3]);
    private Task<IReadOnlyList<Device>> _devices = Task.FromResult<IReadOnlyList<Device>>(
        [new() { DeviceId = 1, Location = "example SITE" }, new() { DeviceId = 2, Location = "Elsewhere" }, new() { DeviceId = 3 }]);
    private LibreNmsApiException? _refusal;

    private ILibreNmsClient Client()
    {
        object? Schedule(string api, object?[]? args)
        {
            _scheduled.Add((api, (int)args![0]!, (DeviceMaintenanceRequest)args[1]!));
            return _refusal is null ? Task.FromResult("Scheduled by LibreNMS") : Task.FromException<string>(_refusal);
        }

        var groups = Proxy<IDeviceGroupsApi>((method, args) => method.Name switch
        {
            nameof(IDeviceGroupsApi.GetMemberDeviceIdsAsync) => _members,
            nameof(IDeviceGroupsApi.ScheduleMaintenanceAsync) => Schedule("group", args),
            _ => null,
        });
        var locations = Proxy<ILocationsApi>((method, args) => method.Name == nameof(ILocationsApi.ScheduleMaintenanceAsync) ? Schedule("location", args) : null);
        var devices = Proxy<IDevicesApi>((method, _) => method.Name == nameof(IDevicesApi.ListAsync) ? _devices : null);
        return Proxy<ILibreNmsClient>((method, _) => method.Name switch
        {
            "get_DeviceGroups" => groups,
            "get_Locations" => locations,
            "get_Devices" => devices,
            _ => null,
        });
    }

    private MaintenanceScheduleViewModel Dialog(MaintenanceScope scope)
    {
        var dialog = new MaintenanceScheduleViewModel(Client(), NullLogger<MaintenanceScheduleViewModel>.Instance);
        dialog.Initialize(scope);
        return dialog;
    }

    [Fact]
    public void A_group_is_counted_then_scheduled_once()
    {
        var dialog = Dialog(Group);
        bool? closed = null;
        dialog.RequestClose += (_, saved) => closed = saved;

        Assert.Equal("Schedule maintenance - Core switches", dialog.Title);
        Assert.Equal("Core switches", dialog.TitlePlaceholder);
        Assert.Equal("Covers 3 devices in this group, and any that join it during the window.", dialog.CoverageText);

        dialog.Notes = "Firmware";
        dialog.DurationHoursText = "2";
        dialog.DurationMinutesText = "5";
        dialog.SelectedBehavior = dialog.Behaviors[1];
        dialog.SaveCommand.Execute(null);

        var (api, id, request) = Assert.Single(_scheduled);
        Assert.Equal(("group", 4), (api, id));
        Assert.Equal((null, "Firmware", null, "2:05", (int)MaintenanceBehavior.MuteAlerts), (request.Title, request.Notes, request.Start, request.Duration, request.Behavior));
        Assert.Equal("Scheduled by LibreNMS", dialog.ConfirmationMessage);
        Assert.True(closed);
    }

    [Fact]
    public void A_location_counts_the_devices_there()
    {
        var dialog = Dialog(Location);

        Assert.Equal("Covers 1 device at this location, and any that move there during the window.", dialog.CoverageText);

        dialog.SaveCommand.Execute(null);
        Assert.Equal(("location", 7), (Assert.Single(_scheduled).Api, _scheduled[0].Id));
    }

    [Fact]
    public async Task Nothing_can_be_scheduled_until_the_devices_are_counted()
    {
        var counting = new TaskCompletionSource<IReadOnlyList<int>>();
        _members = counting.Task;
        var dialog = Dialog(Group);

        Assert.Equal("Counting devices…", dialog.CoverageText);
        Assert.False(dialog.SaveCommand.CanExecute(null));

        counting.SetResult([1]);
        await dialog.CoverageLoad;
        Assert.StartsWith("Covers 1 device in this group", dialog.CoverageText);
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(MaintenanceScopeKind.Group, "This group has no devices to put into maintenance.")]
    [InlineData(MaintenanceScopeKind.Location, "This location has no devices to put into maintenance.")]
    public void An_empty_one_says_so_and_cannot_be_scheduled(MaintenanceScopeKind kind, string expected)
    {
        _members = Task.FromResult<IReadOnlyList<int>>([]);
        _devices = Task.FromResult<IReadOnlyList<Device>>([]);

        var dialog = Dialog(new MaintenanceScope(kind, 4, "Empty"));

        Assert.Equal(expected, dialog.CoverageText);
        Assert.False(dialog.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void A_failed_count_says_so_and_still_allows_the_window()
    {
        _members = Task.FromException<IReadOnlyList<int>>(new LibreNmsApiException("LibreNMS couldn't be reached."));

        var dialog = Dialog(Group);

        Assert.Equal("DashyNMS couldn't count the devices this covers. LibreNMS couldn't be reached.", dialog.CoverageText);
        Assert.True(dialog.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "This action is unauthorized.", LibreNmsApiException.PermissionDeniedMessage)]
    [InlineData(HttpStatusCode.NotFound, "Device group 4 not found", "Device group 4 not found")]
    public void A_refused_or_failed_window_keeps_the_dialog_open_with_the_reason(HttpStatusCode status, string said, string shown)
    {
        _refusal = new LibreNmsApiException("Failed", status, said);
        var dialog = Dialog(Group);
        var closed = false;
        dialog.RequestClose += (_, _) => closed = true;

        dialog.SaveCommand.Execute(null);

        Assert.Equal(shown, dialog.ErrorMessage);
        Assert.Null(dialog.ConfirmationMessage);
        Assert.False(closed);
        Assert.False(dialog.IsBusy);
    }

    [Fact]
    public void A_rows_action_is_off_only_once_it_is_known_to_be_empty()
    {
        var asked = 0;
        var group = new GroupListItemViewModel(new DeviceGroup { Id = 4, Name = "Core" }, _ => { }, _ => { }, _ => { }, _ => { }, _ => asked++);
        var location = new LocationListItemViewModel(new Location { Id = 7, Name = "Site" }, _ => { }, _ => { }, _ => { }, _ => asked++);

        // Not counted yet, or couldn't be: the dialog counts again.
        Assert.True(group.ScheduleMaintenanceCommand.CanExecute(null));
        Assert.True(location.ScheduleMaintenanceCommand.CanExecute(null));

        group.MemberCount = location.MemberCount = 0;
        Assert.False(group.ScheduleMaintenanceCommand.CanExecute(null));
        Assert.False(location.ScheduleMaintenanceCommand.CanExecute(null));
        Assert.Equal("This group has no devices to put into maintenance.", group.MaintenanceUnavailableReason);
        Assert.Equal("This location has no devices to put into maintenance.", location.MaintenanceUnavailableReason);

        group.MemberCount = location.MemberCount = 2;
        group.ScheduleMaintenanceCommand.Execute(null);
        location.ScheduleMaintenanceCommand.Execute(null);
        Assert.Equal(2, asked);
        Assert.Null(group.MaintenanceUnavailableReason);
    }

    /// <summary>Groups and Locations over the example network, from the row's action to its devices reporting maintenance.</summary>
    [Theory]
    [InlineData(MaintenanceScopeKind.Group, "Core network")]
    [InlineData(MaintenanceScopeKind.Location, "Office, Leeds")]
    public async Task The_example_network_goes_from_the_row_to_devices_in_maintenance(MaintenanceScopeKind kind, string name)
    {
        using var transport = new LibreNmsTransport(NullLogger<LibreNmsTransport>.Instance);
        using var client = new LibreNmsClient(transport, NullLogger<LibreNmsClient>.Instance);
        client.Connect(new DemoResponder().Connection());
        var informed = new List<string>();
        MaintenanceScheduleViewModel? dialog = null;
        var windows = Proxy<IWindowService>((method, args) =>
        {
            if (method.Name == nameof(IWindowService.ShowInformation))
            {
                informed.Add((string)args![1]!);
            }

            if (method.Name != nameof(IWindowService.ShowScheduleMaintenanceDialog))
            {
                return null;
            }

            dialog = new MaintenanceScheduleViewModel(client, NullLogger<MaintenanceScheduleViewModel>.Instance);
            dialog.Initialize(Assert.IsType<MaintenanceScope>(args![0]));
            return Task.Run(async () =>
            {
                await dialog.CoverageLoad;
                var closed = new TaskCompletionSource();
                dialog.RequestClose += (_, _) => closed.SetResult();
                dialog.SaveCommand.Execute(null);
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return dialog.ConfirmationMessage;
            }).GetAwaiter().GetResult();
        });

        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var membership = Proxy<IDeviceGroupMembershipService>((method, _) => method.Name is "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) ? Array.Empty<string>() : null);
        using var alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        using var monitor = new DeviceMonitor(client, session, store, cache, alerts, Proxy<IAppActivity>((_, _) => null), NullLogger<DeviceMonitor>.Instance);

        if (kind == MaintenanceScopeKind.Group)
        {
            using var list = new DeviceListViewModel(monitor, membership, session, store, windows, client, NullLogger<DeviceListViewModel>.Instance);
            var page = new GroupsViewModel(client, session, windows, list, monitor, NullLogger<GroupsViewModel>.Instance);
            page.OnShown();
            await Until(() => page.Groups.Any(g => g.Name == name && g.MemberCount > 0));
            page.Groups.Single(g => g.Name == name).ScheduleMaintenanceCommand.Execute(null);
        }
        else
        {
            var page = new LocationsViewModel(client, session, windows, monitor, NullLogger<LocationsViewModel>.Instance);
            page.OnShown();
            await Until(() => page.Locations.Any(l => l.Name == name && l.MemberCount > 0));
            page.Locations.Single(l => l.Name == name).ScheduleMaintenanceCommand.Execute(null);
        }

        var covered = new List<int>();
        foreach (var device in await client.Devices.ListAsync())
        {
            if (await client.Devices.IsUnderMaintenanceAsync(device.DeviceId))
            {
                covered.Add(device.DeviceId);
            }
        }

        Assert.Contains("moved into maintenance mode", Assert.Single(informed));
        Assert.NotEmpty(covered);
        Assert.StartsWith($"Covers {covered.Count} devices", dialog!.CoverageText);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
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
}
