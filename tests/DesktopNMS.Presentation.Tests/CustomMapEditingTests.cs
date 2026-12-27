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
/// Editing custom maps: link routes and arrows (#757), icons and legend
/// colour steps (#785), and several nodes, defaults, link ends and ports
/// (#786). Synthetic maps, devices and ports only.
/// </summary>
public sealed class CustomMapEditingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dashynms-edit-maps-" + Guid.NewGuid().ToString("N"));
    private readonly CustomMapStore _store;
    private readonly AlertMonitor _alerts;
    private readonly DeviceMonitor _devices;
    private readonly CustomMapsViewModel _maps;
    private readonly List<int> _portsRead = [];
    private bool _confirm = true;
    private bool _portsGone;
    private bool _readFails;

    public CustomMapEditingTests()
    {
        var settings = new AppSettings();
        var settingsStore = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
        var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
        var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
        var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);

        // Device n has one port, n * 100.
        var ports = Proxy<IPortsApi>((method, args) => method.Name switch
        {
            nameof(IPortsApi.ListForDeviceAsync) => Task.FromResult<IReadOnlyList<Port>>([PortOn((int)args![0]!)]),
            nameof(IPortsApi.GetAsync) => ReadOne((int)args![0]!),
            _ => null,
        });
        var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Ports" ? ports : null);
        _store = new CustomMapStore(_folder, NullLogger<CustomMapStore>.Instance);
        _alerts = new AlertMonitor(client, session, settingsStore, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
        _devices = new DeviceMonitor(client, session, settingsStore, cache, _alerts, activity, NullLogger<DeviceMonitor>.Instance);
        _maps = new CustomMapsViewModel(_store, new CustomMapLiveSource(_devices, session), client, Proxy<IMapTiles>((_, _) => null), session, settingsStore,
            Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? _confirm : null), new DashboardLayoutService(settingsStore), NullLogger<CustomMapsViewModel>.Instance);
    }

    private static Port PortOn(int deviceId) => new() { PortId = deviceId * 100, DeviceId = deviceId, IfName = $"ge-0/0/{deviceId}", IfSpeed = 1_000_000_000, IfOperStatus = "up", IfAdminStatus = "up" };

    private Task<Port?> ReadOne(int portId)
    {
        _portsRead.Add(portId);
        return _readFails ? Task.FromException<Port?>(new LibreNmsApiException("Synthetic")) : Task.FromResult(_portsGone ? null : PortOn(portId / 100));
    }

    public void Dispose()
    {
        _maps.Dispose();
        _devices.Dispose();
        _alerts.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>Three nodes in a row on devices 1 to 3, the first two linked, saved and open for editing.</summary>
    private CustomMapDocument Edit(Action<CustomMapDocument>? change = null)
    {
        var map = new CustomMapDocument { Id = "synthetic", Name = "Synthetic" };
        for (var i = 1; i <= 3; i++)
        {
            map.Nodes.Add(new CustomMapNode { Id = $"n{i}", Label = $"sw{i}", DeviceId = i, X = i * 100, Y = 100 });
        }

        map.Edges.Add(new CustomMapEdge { Id = "link", Node1Id = "n1", Node2Id = "n2", MidX = 150, MidY = 100 });
        change?.Invoke(map);
        _store.Save(map);
        _maps.RefreshAsync();
        _maps.EditMap(map.Id);
        Assert.True(_maps.IsEditing);
        return _maps.Map!;
    }

    private CustomMapEdgeEditor SelectLink(string id = "link")
    {
        _maps.OnEdgeClicked(id);
        return Assert.IsType<CustomMapEdgeEditor>(_maps.Editor);
    }

    // ------------------------------------------------------------------ routes (#757)

    [Fact]
    public void Bends_can_be_added_moved_and_removed_from_the_keyboard_then_saved_and_reopened()
    {
        var map = Edit();
        Assert.True(_maps.SelectNextNode(backwards: true)); // Shift+Tab: the last link
        var editor = Assert.IsType<CustomMapEdgeEditor>(_maps.Editor);

        editor.AddBendCommand.Execute(null);
        editor.AddBendCommand.Execute(null);
        Assert.Equal(2, map.Edges[0].Waypoints.Count);
        Assert.Equal(2, editor.Bends.Count);

        Assert.True(_maps.SelectNextBend(backwards: false));
        var bend = _maps.SelectedBend;
        var before = map.Edges[0].Waypoints[bend];
        _maps.NudgeSelection(0, 1, fine: true);
        Assert.Equal(before.Y + 1, map.Edges[0].Waypoints[bend].Y);
        Assert.Equal(map.Edges[0].Waypoints[bend].Y.ToString(), editor.Bends[bend].Y);

        _maps.DeleteFromKeyboard(); // the bend, not the link
        Assert.Single(map.Edges[0].Waypoints);
        editor.Bends[0].X = "175";
        editor.Bends[0].Y = "lots";
        editor.Arrow = editor.Arrows.Single(a => a.Value == nameof(CustomMapArrows.None));
        editor.IsRightAngles = true;
        _maps.SaveMapCommand.Execute(null);

        var saved = _store.Load(map.Id)!.Edges[0];
        Assert.Equal(175, Assert.Single(saved.Waypoints).X);
        Assert.Equal(CustomMapArrows.None, saved.Arrows);
        Assert.Equal(CustomMapRouting.RightAngles, saved.Routing);

        var exported = Path.Combine(_folder, "exported.map");
        _store.Export(map.Id, exported);
        Assert.Equal(saved.Waypoints, _store.Import(exported).Edges[0].Waypoints);
    }

    [Fact]
    public void Cancelling_leaves_a_legacy_link_as_it_was()
    {
        Edit(m => m.Edges[0].MidY = 140);
        var editor = SelectLink();
        editor.AddBendCommand.Execute(null);
        editor.IsRightAngles = true;
        _maps.CancelEditCommand.Execute(null);

        var link = _maps.Map!.Edges[0];
        Assert.Empty(link.Waypoints);
        Assert.Equal((150, 140), (link.MidX, link.MidY));
        Assert.Contains("\"formatVersion\": 1,", File.ReadAllText(Path.Combine(_folder, "synthetic.map")));
    }

    [Fact]
    public void Reset_route_straightens_the_link_and_recentre_is_for_links_without_bends()
    {
        var map = Edit(m => m.Edges[0].MidY = 140);
        var editor = SelectLink();
        Assert.True(editor.RecentreCommand.CanExecute(null));
        editor.RecentreCommand.Execute(null);
        Assert.Equal(100, map.Edges[0].MidY);

        editor.AddBendCommand.Execute(null);
        editor.IsRightAngles = true;
        Assert.False(editor.RecentreCommand.CanExecute(null));
        Assert.Equal(0, _maps.SelectedBend);
        editor.ResetRouteCommand.Execute(null);
        Assert.Equal(-1, _maps.SelectedBend); // or the next Delete would go to a bend that has gone

        Assert.Empty(map.Edges[0].Waypoints);
        Assert.Empty(editor.Bends);
        Assert.True(editor.IsDirect);
        Assert.Equal((150, 100), (map.Edges[0].MidX, map.Edges[0].MidY));
    }

    // ------------------------------------------------------------- several nodes (#786)

    [Fact]
    public void Several_nodes_move_change_and_delete_together()
    {
        var map = Edit(m => m.Nodes[1].TextSize = 20);
        _maps.OnNodeClicked("n1");
        _maps.OnNodeToggled("n2");
        Assert.Equal(["n1", "n2"], _maps.SelectedNodeIds.Order());

        var editor = Assert.IsType<CustomMapNodeEditor>(_maps.Editor);
        Assert.True(editor.IsSeveral);
        Assert.Equal(string.Empty, editor.TextSize); // they differ
        Assert.Equal("25", editor.Size);

        editor.Size = "4"; // below the smallest: ignored, not rounded up
        Assert.Equal(25, map.Nodes[0].Size);
        editor.Size = "40";
        editor.BackgroundColour = "#abcdef";
        Assert.Equal([40, 40, 25], map.Nodes.Select(n => n.Size));
        Assert.Equal(["#ABCDEF", "#ABCDEF", "#D2E5FF"], map.Nodes.Select(n => n.BackgroundColour));
        Assert.Equal([14, 20, 14], map.Nodes.Select(n => n.TextSize)); // never touched, so still mixed

        _maps.NudgeSelection(0, 1, fine: true);
        Assert.Equal([101.0, 101.0, 100.0], map.Nodes.Select(n => n.Y));
        Assert.Equal(101, map.Edges[0].MidY);

        _maps.DeleteSelectionCommand.Execute(null);
        Assert.Equal("n3", Assert.Single(map.Nodes).Id);
        Assert.Empty(map.Edges);
        Assert.Empty(_maps.SelectedNodeIds);
    }

    [Fact]
    public void Select_all_takes_every_node_and_toggling_down_to_one_edits_just_it()
    {
        Edit();
        _maps.SelectAllNodes();
        Assert.Equal(3, _maps.SelectedNodeIds.Count);

        _maps.OnNodeToggled("n1");
        _maps.OnNodeToggled("n2");
        Assert.True(Assert.IsType<CustomMapNodeEditor>(_maps.Editor).IsOne);
        Assert.Equal("n3", _maps.SelectedNodeId);

        _maps.CancelEditCommand.Execute(null);
        _maps.SelectAllNodes(); // viewing: nothing to select for
        Assert.Empty(_maps.SelectedNodeIds);
    }

    // ------------------------------------------------------------------ defaults (#786)

    [Fact]
    public void Defaults_can_be_edited_directly_and_new_nodes_and_links_take_them()
    {
        var map = Edit();
        _maps.EditNodeDefaultsCommand.Execute(null);
        var nodes = Assert.IsType<CustomMapNodeEditor>(_maps.Editor);
        Assert.True(nodes.IsDefaults);
        nodes.BackgroundColour = "#102030";
        Assert.Equal("#D2E5FF", nodes.DefaultBackgroundColour); // LibreNMS's own
        Assert.Equal("#D2E5FF", map.Nodes[0].BackgroundColour); // those already there don't change

        _maps.EditLinkDefaultsCommand.Execute(null);
        var links = Assert.IsType<CustomMapEdgeEditor>(_maps.Editor);
        Assert.False(links.IsOne);
        links.IsRightAngles = true;
        links.TextFace = "Inter";
        _maps.ShowMapSettingsCommand.Execute(null);
        Assert.IsType<CustomMapSettingsEditor>(_maps.Editor);

        _maps.Tool = CustomMapTool.AddNode;
        _maps.OnBackgroundClicked(500, 300);
        Assert.Equal("#102030", map.Nodes[^1].BackgroundColour);

        _maps.Tool = CustomMapTool.AddLink;
        _maps.OnNodeClicked("n3");
        _maps.OnNodeClicked("n1");
        Assert.Equal(CustomMapRouting.RightAngles, map.Edges[^1].Routing);
        Assert.Equal("Inter", map.Edges[^1].TextFace);

        // An ordinary node's reset goes to the map's defaults.
        _maps.OnNodeClicked("n1");
        Assert.Equal("#102030", Assert.IsType<CustomMapNodeEditor>(_maps.Editor).DefaultBackgroundColour);
    }

    // -------------------------------------------------------------- ends and ports (#786)

    [Fact]
    public void Picking_a_port_on_the_second_node_reverses_the_link()
    {
        var map = Edit();
        var editor = SelectLink();

        editor.Port = editor.Ports.Single(p => p.PortId == 200);
        Assert.True(map.Edges[0].Reverse);
        editor.Port = editor.Ports.Single(p => p.PortId == 100);
        Assert.False(map.Edges[0].Reverse);
    }

    [Fact]
    public void Swapping_ends_keeps_the_traffic_and_the_bends_where_they_were()
    {
        var map = Edit(m => m.Edges[0].Waypoints.AddRange([new(110, 50), new(190, 50)]));
        var editor = SelectLink();
        editor.Port = editor.Ports.Single(p => p.PortId == 100);

        editor.To = editor.Ends.Single(e => e.NodeId == "n1"); // the other end's node: turned round

        var link = map.Edges[0];
        Assert.Equal(("n2", "n1"), (link.Node1Id, link.Node2Id));
        Assert.True(link.Reverse);
        Assert.Equal([new(190, 50), new(110, 50)], link.Waypoints);
    }

    [Fact]
    public void Moving_an_end_offers_the_new_node_s_ports_and_makes_room_for_parallel_links()
    {
        var map = Edit(m => m.Edges.Add(new CustomMapEdge { Id = "other", Node1Id = "n2", Node2Id = "n3", MidX = 250, MidY = 100 }));
        var editor = SelectLink();
        editor.Port = editor.Ports.Single(p => p.PortId == 200);

        editor.From = editor.Ends.Single(e => e.NodeId == "n3");

        var link = map.Edges[0];
        Assert.Equal(("n3", "n2"), (link.Node1Id, link.Node2Id));
        Assert.Contains(editor.Ports, p => p.PortId == 300);
        Assert.DoesNotContain(editor.Ports, p => p.PortId == 100);
        Assert.Equal(200, link.PortId);
        Assert.Equal([80.0, 120.0], map.Edges.Select(e => e.MidY).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_port_s_direction_is_settled_once_the_new_end_s_ports_load(bool chosenByHand)
    {
        var map = Edit(m => m.Edges[0].PortId = 300);
        var edge = map.Edges[0];
        var editor = new CustomMapEdgeEditor(map, edge, MapEditorScope.One, map.EdgeDefaults, [new(null, "Either end")], () => { })
        {
            Ports = [new(300, "Port #300")], // not known to be on sw3 yet
        };

        editor.To = editor.Ends.Single(e => e.NodeId == "n3");
        Assert.False(edge.Reverse);
        if (chosenByHand)
        {
            editor.Reverse = true;
            editor.Reverse = false;
        }

        editor.Ports = [new(300, "sw3: ge-0/0/3", 2)];
        Assert.Equal(!chosenByHand, edge.Reverse);
    }

    [Fact]
    public void Moving_the_other_end_leaves_a_direction_chosen_by_hand()
    {
        var map = Edit(m => (m.Edges[0].PortId, m.Edges[0].Reverse) = (100, true));
        var editor = new CustomMapEdgeEditor(map, map.Edges[0], MapEditorScope.One, map.EdgeDefaults, [new(null, "Either end")], () => { })
        {
            Ports = [new(100, "Port #100")],
        };

        editor.To = editor.Ends.Single(e => e.NodeId == "n3");
        editor.Ports = [new(100, "sw1: ge-0/0/1", 1)];

        Assert.True(map.Edges[0].Reverse);
    }

    [Fact]
    public async Task A_port_on_another_device_can_be_picked_and_still_loads_when_the_map_is_reopened()
    {
        var map = Edit(m => m.Nodes.RemoveAt(2));
        var editor = SelectLink();
        map.Edges[0].Reverse = true;

        // Device 7 isn't on the map at all.
        var elsewhere = new CustomMapEdgeEditor(map, map.Edges[0], MapEditorScope.One, map.EdgeDefaults, [new(null, "Either end"), new(7, "sw7")], () => { });
        elsewhere.PortsNeeded += (_, _) => elsewhere.Ports = [new(700, "sw7: ge-0/0/7")];
        elsewhere.PortDevice = elsewhere.PortDevices[1];
        elsewhere.Port = elsewhere.Ports[0];
        Assert.Equal(700, map.Edges[0].PortId);
        Assert.True(map.Edges[0].Reverse); // on neither end, so left as chosen
        _maps.SaveMapCommand.Execute(null);

        _maps.Live.IsActive = true;
        await _maps.Live.RefreshPortsAsync();
        Assert.Contains(700, _portsRead);
        Assert.Equal(7, _maps.Live.PortOf(_maps.Map!.Edges[0])?.DeviceId);

        // One failed read keeps the last reading; a port LibreNMS no longer has isn't shown as live.
        _readFails = true;
        await _maps.Live.RefreshPortsAsync(force: true);
        Assert.NotNull(_maps.Live.PortOf(_maps.Map!.Edges[0]));
        (_readFails, _portsGone) = (false, true);
        await _maps.Live.RefreshPortsAsync(force: true);
        Assert.Null(_maps.Live.PortOf(_maps.Map!.Edges[0]));
        Assert.NotNull(editor);
    }

    // --------------------------------------------------------- icons and legend (#785)

    [Fact]
    public void Icons_from_older_maps_show_their_symbol_without_being_rewritten()
    {
        var map = Edit(m => (m.Nodes[0].Style, m.Nodes[0].Icon) = (CustomMapNodeStyles.Icon, "E753"));
        _maps.OnNodeClicked("n1");
        var editor = Assert.IsType<CustomMapNodeEditor>(_maps.Editor);

        Assert.Equal("cloud", editor.Icon?.Value);
        editor.Icon = editor.Icon;
        Assert.Equal("E753", map.Nodes[0].Icon);
        editor.Icon = CustomMapNodeEditor.Icons.Single(i => i.Value == "dish");
        Assert.Equal("dish", map.Nodes[0].Icon);

        Assert.Equal(CustomMapIcons.Default, CustomMapIcons.Resolve("ABCD"));
        Assert.Equal(CustomMapIcons.Default, CustomMapIcons.Resolve(null));
    }

    [Fact]
    public void Legend_steps_start_from_the_gradient_and_can_be_changed_moved_added_and_removed()
    {
        var map = Edit();
        var editor = Assert.IsType<CustomMapSettingsEditor>(_maps.Editor);
        Assert.False(editor.LegendUsesSteps);

        editor.LegendUsesSteps = true;
        Assert.Equal(["Unknown", "Down", "From 0%", "From 50%", "From 100%", "From 150%"], editor.LegendSteps.Select(s => s.Title));
        Assert.Equal([false, false, false, true, true, true], editor.LegendSteps.Select(s => s.CanMove));

        editor.LegendSteps[0].Colour = "#999999";
        editor.LegendSteps[1].Colour = "#112233";
        editor.LegendSteps[2].Colour = "nonsense";
        editor.LegendSteps[3].Percent = "100"; // taken
        editor.LegendSteps[3].Percent = "120";
        Assert.Equal(["From 0%", "From 100%", "From 120%", "From 150%"], editor.LegendSteps.Skip(2).Select(s => s.Title));

        editor.AddLegendStepCommand.Execute(null);
        Assert.Contains(editor.LegendSteps, s => s.Percent == "50"); // the widest gap's middle
        editor.LegendSteps.Single(s => s.Percent == "150").RemoveCommand.Execute(null);

        var colours = map.Legend.Colours!;
        Assert.Equal(["-1", "-2", "0", "100", "120", "50"], colours.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("#999999", LinkUtilisation.Colour(-1, colours));
        Assert.Equal("#112233", colours["-2"]);

        // Off is the gradient again; back on, the steps return.
        editor.LegendUsesSteps = false;
        Assert.Null(map.Legend.Colours);
        editor.LegendUsesSteps = true;
        Assert.Equal("#999999", map.Legend.Colours!["-1"]);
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
