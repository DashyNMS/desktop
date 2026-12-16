using System.Reflection;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// #684: a new custom map lives only in memory until its first Save, so
/// Cancel - or opening another map - leaves nothing behind; and one can be
/// started from a device group.
/// </summary>
public sealed class CustomMapNewMapTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dashynms-maps-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private (CustomMapsViewModel Maps, CustomMapStore Store, AlertMonitor Alerts, DeviceMonitor Devices) Create(ILibreNmsClient? client = null)
    {
        var settings = new AppSettings();
        var settingsStore = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? false : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
        var notifications = Proxy<INotificationStateStore>((_, _) => null);
        client ??= Proxy<ILibreNmsClient>((_, _) => null);

        var store = new CustomMapStore(_folder, NullLogger<CustomMapStore>.Instance);
        var alerts = new AlertMonitor(client, session, settingsStore, notifications, cache, NullLogger<AlertMonitor>.Instance);
        var devices = new DeviceMonitor(client, session, settingsStore, cache, alerts, activity, NullLogger<DeviceMonitor>.Instance);
        var maps = new CustomMapsViewModel(store, new CustomMapLiveSource(devices, session), client, Proxy<IMapTiles>((_, _) => null), session, settingsStore,
            Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? true : null), new DashboardLayoutService(settingsStore), NullLogger<CustomMapsViewModel>.Instance);
        return (maps, store, alerts, devices);
    }

    [Fact]
    public void A_new_map_is_not_saved_until_save()
    {
        var (maps, store, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);

            Assert.True(maps.IsEditing);
            Assert.True(maps.IsUnsaved);
            Assert.Empty(store.List());
            Assert.False(maps.HasMaps);

            maps.SaveMapCommand.Execute(null);

            var saved = Assert.Single(store.List());
            Assert.Equal("New map", saved.Name);
            Assert.False(maps.IsUnsaved);
            Assert.Equal(saved.Id, maps.SelectedSummary?.Id);
        }
    }

    [Fact]
    public void Cancel_on_a_never_saved_map_leaves_nothing_behind()
    {
        var (maps, store, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);
            maps.CancelEditCommand.Execute(null);

            Assert.Empty(store.List());
            Assert.False(maps.HasMap);
            Assert.False(maps.IsEditing);
            Assert.False(maps.IsUnsaved);
        }
    }

    [Fact]
    public void A_map_from_a_group_lays_out_one_node_per_member_and_is_not_saved()
    {
        var groups = Proxy<IDeviceGroupsApi>((method, _) => method.Name switch
        {
            nameof(IDeviceGroupsApi.GetMemberDeviceIdsAsync) => Task.FromResult<IReadOnlyList<int>>([3, 1, 2, 4]),
            _ => null,
        });
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_DeviceGroups" ? groups : null);

        var (maps, store, alerts, devices) = Create(client);
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapFromGroupCommand.Execute(new DeviceGroup { Id = 7, Name = "Core switches" });

            Assert.True(maps.IsUnsaved);
            Assert.True(maps.IsDirty); // there's something to lose, so Cancel asks
            Assert.Equal("Core switches", maps.Map!.Name);
            Assert.Equal([1, 2, 3, 4], maps.Map.Nodes.Select(n => n.DeviceId!.Value).Order());

            // A 2 x 2 grid: two distinct columns and rows.
            Assert.Equal(2, maps.Map.Nodes.Select(n => n.X).Distinct().Count());
            Assert.Equal(2, maps.Map.Nodes.Select(n => n.Y).Distinct().Count());
            Assert.Empty(store.List());
        }
    }

    [Fact]
    public void The_keyboard_steps_through_nodes_and_lets_tab_leave_at_the_end()
    {
        var (maps, _, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);
            maps.Tool = CustomMapTool.AddNode;
            maps.ActivateFromKeyboard();
            maps.Tool = CustomMapTool.AddNode;
            maps.ActivateFromKeyboard();
            Assert.Equal(2, maps.Map!.Nodes.Count);

            maps.Escape(); // clear the selection
            Assert.True(maps.SelectNextNode(backwards: false));
            Assert.Equal(maps.Map.Nodes[0].Id, maps.SelectedNodeId);
            Assert.True(maps.SelectNextNode(backwards: false));
            Assert.False(maps.SelectNextNode(backwards: false)); // past the end: Tab moves on

            var x = maps.Map.Nodes[1].X;
            maps.NudgeSelection(1, 0, fine: true);
            Assert.Equal(x + 1, maps.Map.Nodes[1].X);
        }
    }

    [Fact]
    public void An_empty_group_says_so_rather_than_opening_a_blank_map()
    {
        var groups = Proxy<IDeviceGroupsApi>((method, _) => method.Name == nameof(IDeviceGroupsApi.GetMemberDeviceIdsAsync)
            ? Task.FromResult<IReadOnlyList<int>>([])
            : null);
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_DeviceGroups" ? groups : null);

        var (maps, store, alerts, devices) = Create(client);
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapFromGroupCommand.Execute(new DeviceGroup { Id = 8, Name = "Empty" });

            Assert.False(maps.HasMap);
            Assert.Empty(store.List());
        }
    }

    [Fact]
    public void Nudging_a_node_keeps_its_links_straight_and_recentre_needs_a_link()
    {
        var (maps, _, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);
            Assert.False(maps.RecentreLinksCommand.CanExecute(null)); // nothing to straighten on a blank map

            maps.Tool = CustomMapTool.AddNode;
            maps.ActivateFromKeyboard();
            maps.Tool = CustomMapTool.AddNode;
            maps.ActivateFromKeyboard();
            var (a, b) = (maps.Map!.Nodes[0], maps.Map.Nodes[1]);
            Assert.NotEqual((a.X, a.Y), (b.X, b.Y)); // the second keyboard node doesn't land on the first

            maps.Tool = CustomMapTool.AddLink;
            maps.OnNodeClicked(a.Id);
            maps.OnNodeClicked(b.Id);
            var edge = Assert.Single(maps.Map.Edges);
            Assert.True(maps.RecentreLinksCommand.CanExecute(null));

            maps.OnNodeClicked(a.Id);
            maps.NudgeSelection(4, 0, fine: true);
            Assert.Equal((a.X + b.X) / 2, edge.MidX);
        }
    }

    [Fact]
    public void Keyboard_nodes_step_apart_on_a_snapping_grid()
    {
        var (maps, _, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);
            (maps.Map!.Width, maps.Map.Height, maps.Map.NodeAlign) = (1000, 800, 30);

            for (var i = 0; i < 3; i++)
            {
                maps.Tool = CustomMapTool.AddNode;
                maps.ActivateFromKeyboard();
            }

            Assert.Equal(3, maps.Map.Nodes.Select(n => (n.X, n.Y)).Distinct().Count());
        }
    }

    [Fact]
    public void Deleting_a_half_linked_node_starts_the_link_again()
    {
        var (maps, _, alerts, devices) = Create();
        using (alerts) using (devices) using (maps)
        {
            maps.NewMapCommand.Execute(null);
            for (var i = 0; i < 3; i++)
            {
                maps.Tool = CustomMapTool.AddNode;
                maps.ActivateFromKeyboard();
            }

            var (a, b, c) = (maps.Map!.Nodes[0].Id, maps.Map.Nodes[1].Id, maps.Map.Nodes[2].Id);
            maps.Tool = CustomMapTool.AddLink;
            maps.BeginKeyboardTraversal();
            maps.SelectNextNode(backwards: false); // Tab to a
            maps.ActivateFromKeyboard();           // Enter: a is the link's first end
            maps.DeleteSelectionCommand.Execute(null);

            maps.OnNodeClicked(b);           // no stale end: b becomes the first end
            Assert.Empty(maps.Map.Edges);
            maps.OnNodeClicked(c);
            var edge = Assert.Single(maps.Map.Edges);
            Assert.Equal((b, c), (edge.Node1Id, edge.Node2Id));
        }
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
