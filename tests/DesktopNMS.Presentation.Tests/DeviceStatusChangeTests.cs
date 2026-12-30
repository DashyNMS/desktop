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

/// <summary>What counts as a device changing status (#834): only LibreNMS saying something different from last time.</summary>
public sealed class DeviceStatusChangeTests
{
    private static Device Device(bool up, string hostname = "switch-001.example.net") => new() { DeviceId = 1, Hostname = hostname, Status = up };

    [Fact]
    public void A_device_changes_status_only_when_its_state_does()
    {
        var item = new DeviceItemViewModel(Device(true), DeviceNameStyle.Hostname, _ => { });
        Assert.Null(item.StateChange);

        Assert.False(item.Refresh(Device(true, "renamed.example.net"), DeviceNameStyle.Hostname, false));
        Assert.Null(item.StateChange);

        Assert.True(item.Refresh(Device(false), DeviceNameStyle.Hostname, false));
        var down = item.StateChange!;
        Assert.Equal((DeviceState.Up, DeviceState.Down), (down.From, down.To));

        // The next poll says the same, so it's still the one change.
        Assert.False(item.Refresh(Device(false), DeviceNameStyle.Hostname, false));
        Assert.Same(down, item.StateChange);
    }

    [Fact]
    public void Filtering_the_devices_stops_a_tint_but_a_background_refresh_of_the_groups_does_not()
    {
        EventHandler? groupsChanged = null;
        var settings = new AppSettings();
        var store = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((_, _) => null);
        var client = Proxy<ILibreNmsClient>((_, _) => null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var groups = Proxy<IDeviceGroupMembershipService>((method, args) =>
        {
            if (method.Name == "add_Changed")
            {
                groupsChanged += (EventHandler)args![0]!;
            }

            return method.Name is "get_GroupNames" or nameof(IDeviceGroupMembershipService.GroupsFor) ? Array.Empty<string>() : null;
        });
        var alerts = new AlertMonitor(client, session, store, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        var monitor = new DeviceMonitor(client, session, store, cache, alerts, Proxy<IAppActivity>((_, _) => null), NullLogger<DeviceMonitor>.Instance);
        using var devices = new DeviceListViewModel(monitor, groups, session, store, Proxy<IWindowService>((_, _) => null), client, NullLogger<DeviceListViewModel>.Instance);
        var interruptions = 0;
        devices.Motion.Interrupted += () => interruptions++;

        Assert.NotNull(groupsChanged);
        groupsChanged(this, EventArgs.Empty);
        Assert.Equal(0, interruptions);

        devices.SearchText = "switch";
        Assert.Equal(1, interruptions);
        devices.ShowUp = false;
        Assert.Equal(2, interruptions);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, GeoMapTestHost.Stub>();
        ((GeoMapTestHost.Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    [Fact]
    public void Going_down_into_maintenance_is_one_change()
    {
        var item = new DeviceItemViewModel(Device(true), DeviceNameStyle.Hostname, _ => { });
        Assert.True(item.Refresh(Device(false), DeviceNameStyle.Hostname, true));
        Assert.Equal((DeviceState.Up, DeviceState.Maintenance), (item.StateChange!.From, item.StateChange.To));
        Assert.True(item.Refresh(Device(false), DeviceNameStyle.Hostname, false));
        Assert.Equal((DeviceState.Maintenance, DeviceState.Down), (item.StateChange!.From, item.StateChange.To));
    }

    [Fact]
    public void A_map_node_s_first_status_is_not_a_change()
    {
        var node = new MapNode(1);
        node.Refresh(DeviceState.Up);
        Assert.Null(node.StateChange);
        node.Refresh(DeviceState.Down);
        Assert.Equal(DeviceState.Up, node.StateChange!.From);

        // Laid out again because the devices changed, the map still knows what each was.
        var again = new MapNode(1);
        again.CarryOnFrom(node);
        Assert.Same(node.StateChange, again.StateChange);
        again.Refresh(DeviceState.Up);
        Assert.Equal(DeviceState.Down, again.StateChange!.From);
    }

    [Fact]
    public void Device_Details_first_answer_is_not_a_change_even_when_it_says_maintenance()
    {
        var (vm, _, _) = DeviceEditAndDeleteTests.CreateDeviceDetail(Device(true), answersPolls: false);
        var monitor = typeof(DeviceDetailViewModel).GetField("_deviceMonitor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        var polled = typeof(DeviceMonitor).GetField("Polled", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Poll(bool up, params int[] maintenance) => ((EventHandler<DevicePollResult>?)polled.GetValue(monitor))!.Invoke(monitor, new DevicePollResult
        {
            Succeeded = true, Devices = [Device(up)], DeviceIdsUnderMaintenance = maintenance.ToHashSet(), CompletedAt = DateTimeOffset.Now,
        });

        Poll(true, 1);
        Assert.Equal(DeviceState.Maintenance, vm.State);
        Assert.Null(vm.StateChange);

        Poll(true);
        Assert.Equal(DeviceState.Maintenance, vm.StateChange!.From);
        vm.Dispose();
    }

    [Theory]
    [InlineData(DeviceState.Up, MotionTone.Ok)]
    [InlineData(DeviceState.Down, MotionTone.Critical)]
    [InlineData(DeviceState.Maintenance, MotionTone.Maintenance)]
    public void The_row_is_tinted_in_the_colour_of_the_new_status(DeviceState state, MotionTone tone) =>
        Assert.Equal(tone, DeviceStateChange.ToneOf(state));
}
