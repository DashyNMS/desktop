using System.Diagnostics;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using Xunit;
using static DesktopNMS.Presentation.Tests.DependencyTestHost;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Maps → Dependencies: its layout, folding, filters and highlighting (#308).</summary>
public sealed class DependencyMapTests
{
    [Fact]
    public void Draws_from_the_root_down_with_the_unset_ones_to_one_side()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();

        Assert.Equal((0, 1, 2, 3), (Node(map, Edge).Level, Node(map, CoreA).Level, Node(map, Dist).Level, Node(map, AccessA).Level));
        Assert.True(Node(map, Edge).Y < Node(map, CoreA).Y && Node(map, CoreA).Y < Node(map, Dist).Y);
        Assert.Equal(["lone"], map.NoParentDevices.Select(d => d.Name));
        Assert.DoesNotContain(map.Nodes, n => n.DeviceId == Lone);
        Assert.Equal(8, map.Edges.Count);
        Assert.Equal("9 devices · 1 down · 1 unreachable · 1 with no parent", map.SummaryText);
        Assert.True(Node(map, BranchSwitch).Item.IsUnreachable);
    }

    [Fact]
    public void Picking_a_device_shows_what_it_takes_with_it_and_opens_it()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();

        map.SelectedNode = Node(map, CoreA);

        Assert.Equal("3 devices behind core-a", map.SelectedBehindText);
        Assert.True(map.SelectedDependents.ToHashSet().SetEquals([Dist, AccessA, AccessB]));
        Assert.Equal([Edge], map.SelectedDependsOn);
        map.OpenSelectedCommand.Execute(null);
        Assert.Equal(CoreA, host.WindowCalls.Single(c => c.Name == nameof(IWindowService.ShowDeviceDetail)).Arguments[0]);
    }

    [Fact]
    public void The_map_and_the_table_lead_to_each_other_with_or_without_a_device_chosen()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();
        using var page = host.Page();
        List<int?> asked = [];
        map.ManageRequested += (_, id) => asked.Add(id);
        page.ShowOnMapRequested += (_, id) => asked.Add(id);

        map.ManageCommand.Execute(null);
        page.ShowOnMapCommand.Execute(null);
        map.Show(Dist);
        page.Show(CoreA);
        map.ManageCommand.Execute(null);
        page.ShowOnMapCommand.Execute(null);

        Assert.Equal([null, null, Dist, CoreA], asked);
    }

    /// <summary>With enough beside it to be drawn in rows, one with a child of its own could end up below that child.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_device_is_below_all_of_its_parents(bool cards)
    {
        using var host = new DependencyTestHost(h =>
        {
            h.Settings.DependencyMapCards = cards;
            h.Fleet.Clear();
            h.Parents.Clear();
            h.Fleet.Add(At(1, "root"));
            h.Fleet.Add(At(2, "a"));
            h.Fleet.AddRange(Enumerable.Range(1, 13).Select(n => At(100 + n, $"b{n:00}")));
            h.Fleet.Add(At(3, "z"));
            h.Fleet.Where(d => d.DeviceId is not 1 and not 3).ToList().ForEach(d => h.Parents[d.DeviceId] = [1]);
            h.Parents[3] = [2, 113];
        }).Load();
        using var map = host.Map();

        Assert.All(map.Edges, e => Assert.True(e.Parent.Y < e.Child.Y, $"{e.Child.Item.Name} is above {e.Parent.Item.Name}"));
    }

    [Fact]
    public void Showing_a_device_leaves_the_list_and_a_search_that_hides_it()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();
        map.IsListView = true;
        map.SearchText = "lone";

        map.Show(Dist);

        Assert.Equal((true, "", Dist), (map.IsMapView, map.SearchText, map.SelectedNode!.DeviceId));
    }

    [Fact]
    public void What_is_folded_away_is_counted_again_when_it_moves()
    {
        using var host = new DependencyTestHost(h =>
        {
            h.Fleet.Add(At(20, "sw-x"));
            h.Parents[20] = [AccessA];
            h.Parents[Dist] = [CoreA];
        }).Load();
        using var map = host.Map();
        map.ToggleCollapsed(CoreA);
        map.ToggleCollapsed(BranchRouter);
        Assert.Equal((4, 1), (Node(map, CoreA).HiddenCount, Node(map, BranchRouter).HiddenCount));

        host.Parents[20] = [BranchSwitch];
        host.Poll();
        Assert.Equal((3, 2), (Node(map, CoreA).HiddenCount, Node(map, BranchRouter).HiddenCount));
    }

    [Fact]
    public void Folding_a_branch_hides_and_counts_it_and_finding_a_device_unfolds_it()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();

        map.ToggleCollapsed(Dist);
        Assert.Equal((2, true), (Node(map, Dist).HiddenCount, Node(map, Dist).IsCollapsed));
        Assert.DoesNotContain(map.Nodes, n => n.DeviceId == AccessA);

        // The other way to dist is still open, so folding one core hides nothing.
        map.ToggleCollapsed(Dist);
        map.ToggleCollapsed(CoreA);
        Assert.Contains(map.Nodes, n => n.DeviceId == Dist);

        map.CollapseAllCommand.Execute(null);
        Assert.Equal([Edge, CoreA, CoreB, BranchRouter], map.Nodes.Select(n => n.DeviceId).Order());
        map.SearchText = "access-b";
        Assert.Equal(AccessB, map.SelectedNode!.DeviceId);

        map.ExpandAllCommand.Execute(null);
        Assert.Equal(8, map.Nodes.Count);
    }

    [Fact]
    public void A_location_or_group_keeps_what_it_depends_on_as_context()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();

        map.Scope.SelectedLocation = map.Scope.Locations.Single(l => l.GroupName == "Branch");
        Assert.Equal([(Edge, true), (BranchRouter, false), (BranchSwitch, false)], map.Nodes.OrderBy(n => n.DeviceId).Select(n => (n.DeviceId, n.IsContext)));

        map.Scope.Reset();
        map.Scope.SelectedGroup = map.Scope.Groups.Single(g => g.GroupName == "Access");
        Assert.Equal([AccessA, AccessB], map.Nodes.Where(n => !n.IsContext).Select(n => n.DeviceId).Order());
    }

    [Fact]
    public void Cards_are_remembered_and_dots_are_the_default()
    {
        using var host = new DependencyTestHost().Load();
        using (var map = host.Map())
        {
            Assert.True(map.ShowsDots);
            map.ShowsCards = true;
        }

        Assert.Equal(1, host.Saves);
        using var reopened = host.Map();
        Assert.True(reopened.ShowsCards);
    }

    [Fact]
    public void A_refresh_that_changes_only_states_does_not_lay_it_out_again()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();
        var (nodes, version) = (map.Nodes, map.RenderVersion);
        var fits = 0;
        map.FitToViewRequested += (_, _) => fits++;

        host.Fleet.Single(d => d.DeviceId == CoreA).Status = false;
        host.Poll();

        Assert.Same(nodes, map.Nodes);
        Assert.True(map.RenderVersion > version);
        Assert.Equal(0, fits);
        Assert.True(Node(map, CoreA).Item.IsDown);
    }

    [Fact]
    public void A_loop_is_drawn_and_marked()
    {
        using var host = new DependencyTestHost(h => h.Parents[CoreA] = [AccessA]).Load();
        using var map = host.Map();

        Assert.Equal(8, map.Nodes.Count);
        Assert.Single(map.Edges, e => e.IsLoop);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_is_placed_on_top_of_anything_else(bool cards)
    {
        using var host = new DependencyTestHost(h =>
        {
            // A switch with 60 things on it, one of them with a branch of its own, and a second tree.
            for (var id = 100; id < 160; id++)
            {
                h.Fleet.Add(At(id, $"ap-{id}"));
                h.Parents[id] = [AccessA];
            }

            h.Fleet.Add(At(200, "behind-ap"));
            h.Parents[200] = [100, 101];
            h.Parents[Lone] = [201];
            h.Fleet.Add(At(201, "other-root"));
            h.Settings.DependencyMapCards = cards;
        }).Load();
        using var map = host.Map();
        var size = cards ? DependencyMapSizes.Cards : DependencyMapSizes.Dots;

        var nodes = map.Nodes.ToList();
        for (var i = 0; i < nodes.Count; i++)
        {
            for (var j = i + 1; j < nodes.Count; j++)
            {
                Assert.True(
                    Math.Abs(nodes[i].X - nodes[j].X) >= size.Width || Math.Abs(nodes[i].Y - nodes[j].Y) >= size.Height,
                    $"{nodes[i].Item.Name} is on top of {nodes[j].Item.Name}");
            }
        }
    }

    [Fact]
    public void Thousands_of_devices_and_a_very_long_chain_lay_out_quickly()
    {
        using var host = new DependencyTestHost(h =>
        {
            for (var id = 1000; id < 4000; id++)
            {
                h.Fleet.Add(At(id, $"sw-{id}"));
                h.Parents[id] = [id < 1010 ? Dist : 1000 + ((id - 1010) / 24)];
            }

            for (var id = 5000; id < 7000; id++)
            {
                h.Fleet.Add(At(id, $"chain-{id}"));
                h.Parents[id] = [id == 5000 ? Edge : id - 1];
            }
        });
        var clock = Stopwatch.StartNew();
        host.Load();
        using var map = host.Map();

        Assert.Equal(5008, map.Nodes.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Took {clock.Elapsed}");
    }

    private static DependencyMapNode Node(DependencyMapViewModel map, int id) => map.Nodes.Single(n => n.DeviceId == id);
}
