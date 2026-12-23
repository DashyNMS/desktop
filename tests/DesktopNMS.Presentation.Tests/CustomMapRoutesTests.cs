using DesktopNMS.Core.CustomMaps;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Where a custom map's links run (#757, #786): through bends and right
/// angles, side by side in parallel, and along with nodes that move.
/// </summary>
public sealed class CustomMapRoutesTests
{
    private static (CustomMapDocument Map, CustomMapEdge Edge) Link(double bx = 200, double by = 0)
    {
        var map = new CustomMapDocument();
        map.Nodes.Add(new CustomMapNode { Id = "a" });
        map.Nodes.Add(new CustomMapNode { Id = "b", X = bx, Y = by });
        return (map, Add(map, "a", "b"));
    }

    private static CustomMapEdge Add(CustomMapDocument map, string from, string to)
    {
        var edge = new CustomMapEdge { Node1Id = from, Node2Id = to };
        map.Edges.Add(edge);
        CustomMapRoutes.Place(map, edge);
        return edge;
    }

    private static MapSpot Mid(CustomMapEdge edge) => new(edge.MidX, edge.MidY);

    [Fact]
    public void A_link_without_bends_still_meets_at_its_dragged_midpoint()
    {
        var (map, edge) = Link();
        (edge.MidX, edge.MidY) = (40, 70);

        var route = CustomMapRoutes.Build(map, edge)!;

        Assert.Equal([new(0, 0), new(40, 70)], route.FromNode1);
        Assert.Equal([new(200, 0), new(40, 70)], route.FromNode2);
    }

    [Fact]
    public void Bends_are_passed_in_order_and_the_halves_meet_halfway_along()
    {
        var (map, edge) = Link();
        edge.Waypoints.AddRange([new(0, 100), new(200, 100)]);

        var route = CustomMapRoutes.Build(map, edge)!;

        // Down 100, across 200, up 100: each direction's traffic keeps its own 200.
        Assert.Equal([new(0, 0), new(0, 100), new(100, 100)], route.FromNode1);
        Assert.Equal([new(200, 0), new(200, 100), new(100, 100)], route.FromNode2);
    }

    [Theory]
    [InlineData(200, 80)]
    [InlineData(80, 200)]
    [InlineData(-200, 80)]
    [InlineData(200, 0)]
    public void Right_angles_only_run_across_or_down_and_never_double_back(double bx, double by)
    {
        var (map, edge) = Link(bx, by);
        edge.Routing = CustomMapRouting.RightAngles;
        AssertSquare(map, edge);

        edge.Waypoints.AddRange([new(30, 150), new(170, -40)]);
        AssertSquare(map, edge);
    }

    private static void AssertSquare(CustomMapDocument map, CustomMapEdge edge)
    {
        var route = CustomMapRoutes.Build(map, edge)!;
        MapSpot[] line = [.. route.FromNode1, .. route.FromNode2.Reverse().Skip(1)];
        var steps = line.Zip(line.Skip(1), (p, q) => q - p).Where(s => s.Length > 1e-6).ToList();
        Assert.All(steps, s => Assert.True(Math.Abs(s.X) < 1e-6 || Math.Abs(s.Y) < 1e-6));
        Assert.All(steps.Zip(steps.Skip(1)), s => Assert.True((s.First.X * s.Second.X) + (s.First.Y * s.Second.Y) >= 0));
        Assert.All(edge.Waypoints, w => Assert.Contains(new MapSpot(w.X, w.Y), line));
    }

    [Fact]
    public void Right_angles_turn_at_the_midpoint_with_two_corners()
    {
        var (map, edge) = Link(200, 80);
        edge.Routing = CustomMapRouting.RightAngles;

        var route = CustomMapRoutes.Build(map, edge)!;

        Assert.Equal([new(0, 0), new(100, 0), new(100, 40)], route.FromNode1);
        Assert.Equal([new(200, 80), new(100, 80), new(100, 40)], route.FromNode2);
    }

    [Fact]
    public void Swapping_a_right_angled_link_s_ends_keeps_its_corners()
    {
        var link = new CustomMapEdge { Node1Id = "a", Node2Id = "b", Routing = CustomMapRouting.RightAngles, MidX = 0, MidY = 0 };
        var swapped = new CustomMapEdge { Node1Id = "b", Node2Id = "a", Routing = CustomMapRouting.RightAngles, MidX = 0, MidY = 0 };

        var one = CustomMapRoutes.Build(link, new(0, 0), new(100, 100));
        var other = CustomMapRoutes.Build(swapped, new(100, 100), new(0, 0));

        // A midpoint on a node adds a step of no length, which isn't drawn.
        Assert.Equal(one.FromNode1.Distinct(), other.FromNode2.Distinct());
        Assert.Equal(one.FromNode2.Distinct(), other.FromNode1.Distinct());
    }

    [Fact]
    public void Links_dropped_on_a_node_or_with_bends_in_one_place_still_have_a_route()
    {
        var (map, edge) = Link();
        foreach (var routing in Enum.GetValues<CustomMapRouting>())
        {
            edge.Routing = routing;
            edge.Waypoints.Clear();
            (edge.MidX, edge.MidY) = (0, 0); // on node a
            Assert.Equal(new MapSpot(0, 0), CustomMapRoutes.Build(map, edge)!.Meeting);
            CustomMapRoutes.LabelSpot(CustomMapRoutes.Build(map, edge)!.FromNode1);

            edge.Waypoints.AddRange([new(50, 50), new(50, 50)]);
            var route = CustomMapRoutes.Build(map, edge)!;
            Assert.Equal(route.FromNode1[^1], route.FromNode2[^1]);
            Assert.Equal(3, CustomMapRoutes.NewBendSpots(map, edge).Count);
        }
    }

    [Fact]
    public void A_label_sits_mid_stretch_rather_than_on_a_corner()
    {
        var (at, direction) = CustomMapRoutes.LabelSpot([new(0, 0), new(0, 20), new(100, 20)]);

        Assert.Equal(new MapSpot(50, 20), at);
        Assert.Equal(new MapSpot(1, 0), direction);
    }

    [Fact]
    public void Adding_bends_keeps_the_shape_the_link_had()
    {
        var (map, edge) = Link();
        Assert.Equal(0, CustomMapRoutes.AddBend(map, edge));
        Assert.Equal([new(100, 0)], edge.Waypoints);

        // A midpoint dragged off the line is a bend already; the new one goes in the longer stretch.
        edge.Waypoints.Clear();
        (edge.MidX, edge.MidY) = (40, 60);
        Assert.Equal(1, CustomMapRoutes.AddBend(map, edge));
        Assert.Equal([new(40, 60), new(120, 30)], edge.Waypoints);
    }

    [Fact]
    public void Parallel_links_fan_out_whichever_way_round_they_were_drawn()
    {
        var (map, first) = Link();
        Assert.Equal(new MapSpot(100, 0), Mid(first));

        var second = Add(map, "b", "a");
        Assert.Equal([-20.0, 20.0], new[] { first.MidY, second.MidY }.Order());

        var third = Add(map, "a", "b");
        Assert.Equal([-40.0, 0.0, 40.0], new[] { first.MidY, second.MidY, third.MidY }.Order());
        Assert.All(map.Edges, e => Assert.Equal(100, e.MidX));
    }

    [Fact]
    public void A_midpoint_moved_by_hand_stays_put_when_a_parallel_link_joins_it()
    {
        var (map, first) = Link();
        (first.MidX, first.MidY) = (90, 130);

        var second = Add(map, "a", "b");

        Assert.Equal(new MapSpot(90, 130), Mid(first));
        Assert.NotEqual(0, second.MidY);

        CustomMapRoutes.Recentre(map, first);
        Assert.Equal([-20.0, 20.0], new[] { first.MidY, second.MidY }.Order());
    }

    [Fact]
    public void Moving_both_ends_takes_the_bends_and_one_end_leaves_them()
    {
        var (map, edge) = Link();
        edge.Waypoints.Add(new(50, 50));

        CustomMapRoutes.MoveNodes(map, new HashSet<string> { "a", "b" }, 10, 20);
        Assert.Equal([new(60, 70)], edge.Waypoints);
        Assert.Equal(new MapSpot(110, 20), Mid(edge));

        CustomMapRoutes.MoveNodes(map, new HashSet<string> { "a" }, 10, 0);
        Assert.Equal([new(60, 70)], edge.Waypoints);
        Assert.Equal(new MapSpot(115, 20), Mid(edge));
    }
}
