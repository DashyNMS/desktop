using System;
using System.Collections.Generic;
using System.Linq;
using DesktopNMS.Core.CustomMaps;

namespace DesktopNMS.ViewModels;

/// <summary>A place on a custom map, in map pixels.</summary>
public readonly record struct MapSpot(double X, double Y)
{
    public static MapSpot operator +(MapSpot a, MapSpot b) => new(a.X + b.X, a.Y + b.Y);

    public static MapSpot operator -(MapSpot a, MapSpot b) => new(a.X - b.X, a.Y - b.Y);

    public static MapSpot operator *(MapSpot a, double by) => new(a.X * by, a.Y * by);

    public double Length => Math.Sqrt((X * X) + (Y * Y));
}

/// <summary>
/// The line a link is drawn along, as its two halves: each runs from its own
/// node, round any corners, to <see cref="Meeting"/>. Keeping them apart is
/// what keeps each direction's traffic on its own side through the bends.
/// </summary>
public sealed record MapRoute(IReadOnlyList<MapSpot> FromNode1, IReadOnlyList<MapSpot> FromNode2)
{
    public MapSpot Meeting => FromNode1[^1];
}

/// <summary>
/// Works out where a custom map's links run (#757): through their bends,
/// straight or with right angles, and side by side when several join the same
/// two nodes (#786). Free of any UI so drawing, clicking and the keyboard
/// agree, and it can be tested.
/// </summary>
public static class CustomMapRoutes
{
    /// <summary>How far apart parallel links' midpoints sit - room for a label on each.</summary>
    public const double ParallelSpacing = 40;

    /// <summary>
    /// The points a link must pass through between its nodes: its bends, or
    /// just its midpoint when it has none (as every link was before #757).
    /// </summary>
    public static IReadOnlyList<MapSpot> Stops(CustomMapEdge edge) =>
        edge.Waypoints.Count == 0
            ? [new MapSpot(edge.MidX, edge.MidY)]
            : edge.Waypoints.Select(w => new MapSpot(w.X, w.Y)).ToList();

    /// <summary>The route of <paramref name="edge"/> between two node centres, with its bends shifted by <paramref name="shift"/> (a wobbling map).</summary>
    public static MapRoute Build(CustomMapEdge edge, MapSpot node1, MapSpot node2, MapSpot shift = default)
    {
        var stops = Stops(edge).Select(s => s + shift).ToList();
        var line = new List<MapSpot> { node1 };
        line.AddRange(stops);
        line.Add(node2);
        if (edge.Routing == CustomMapRouting.RightAngles)
        {
            line = Square(edge, line);
        }

        // Without bends the halves meet at the midpoint, wherever it's been
        // dragged; with them, halfway along the whole line.
        return edge.Waypoints.Count == 0 ? SplitAt(line, line.IndexOf(stops[0])) : SplitHalfway(line);
    }

    public static MapRoute? Build(CustomMapDocument map, CustomMapEdge edge)
    {
        var a = map.Nodes.FirstOrDefault(n => n.Id == edge.Node1Id);
        var b = map.Nodes.FirstOrDefault(n => n.Id == edge.Node2Id);
        return a is null || b is null ? null : Build(edge, new(a.X, a.Y), new(b.X, b.Y));
    }

    private static MapRoute SplitAt(List<MapSpot> line, int index) =>
        new(line.Take(index + 1).ToList(), Enumerable.Reverse(line.Skip(index)).ToList());

    private static MapRoute SplitHalfway(List<MapSpot> line)
    {
        var (point, segment) = Along(line, Length(line) / 2);
        return new(
            [.. line.Take(segment + 1), point],
            [.. Enumerable.Reverse(line.Skip(segment + 1)), point]);
    }

    public static double Length(IReadOnlyList<MapSpot> line)
    {
        var total = 0.0;
        for (var i = 1; i < line.Count; i++)
        {
            total += (line[i] - line[i - 1]).Length;
        }

        return total;
    }

    /// <summary>The point <paramref name="distance"/> along a line, and which of its segments that's on.</summary>
    private static (MapSpot Point, int Segment) Along(IReadOnlyList<MapSpot> line, double distance)
    {
        for (var i = 0; i < line.Count - 1; i++)
        {
            var step = line[i + 1] - line[i];
            if (distance <= step.Length || i == line.Count - 2)
            {
                return (step.Length < 1e-9 ? line[i] : line[i] + (step * Math.Min(1, distance / step.Length)), i);
            }

            distance -= step.Length;
        }

        return (line[0], 0);
    }

    /// <summary>
    /// A link's corners, the same whichever way round it was drawn: where two
    /// ways are as good, swapping its ends mustn't change its shape.
    /// </summary>
    private static List<MapSpot> Square(CustomMapEdge edge, List<MapSpot> stops)
    {
        if (string.CompareOrdinal(edge.Node1Id, edge.Node2Id) <= 0)
        {
            return Square(stops);
        }

        var line = Square(Enumerable.Reverse(stops).ToList());
        line.Reverse();
        return line;
    }

    /// <summary>
    /// Adds the corners that take a line through every stop on horizontal and
    /// vertical lines only. Each leg can turn either way round, so it picks
    /// the way with the fewest turns, never doubling back on itself if it can
    /// be helped; a tie sets off along the longer side.
    /// </summary>
    private static List<MapSpot> Square(IReadOnlyList<MapSpot> stops)
    {
        const double Turn = 1, DoubleBack = 10, ShortSideFirst = 0.1;
        var overall = stops[^1] - stops[0];
        var wide = Math.Abs(overall.X) >= Math.Abs(overall.Y);
        var best = new List<(List<MapSpot> Line, MapSpot Heading, double Cost)> { ([stops[0]], default, 0) };

        for (var i = 1; i < stops.Count; i++)
        {
            var next = new Dictionary<MapSpot, (List<MapSpot> Line, MapSpot Heading, double Cost)>();
            foreach (var (line, heading, cost) in best)
            {
                foreach (var corner in new[] { new MapSpot(stops[i].X, line[^1].Y), new MapSpot(line[^1].X, stops[i].Y) })
                {
                    var way = new List<MapSpot>(line);
                    var (now, total) = (heading, cost);
                    foreach (var point in new[] { corner, stops[i] })
                    {
                        var step = point - way[^1];
                        if (step.Length < 1e-9)
                        {
                            continue;
                        }

                        var towards = new MapSpot(Math.Sign(step.X), Math.Sign(step.Y));
                        total += now == default ? (towards.X != 0) == wide ? 0 : ShortSideFirst
                            : towards == now ? 0
                            : towards == now * -1 ? DoubleBack
                            : Turn;
                        now = towards;
                        way.Add(point);
                    }

                    // A stop on the last one still counts, so a midpoint on a node can be found again.
                    if (way.Count == line.Count)
                    {
                        way.Add(stops[i]);
                    }

                    if (!next.TryGetValue(now, out var known) || total < known.Cost)
                    {
                        next[now] = (way, now, total);
                    }
                }
            }

            best = [.. next.Values];
        }

        return best.MinBy(b => b.Cost).Line;
    }

    /// <summary>
    /// Where a label sits on one half: the middle of its longest straight
    /// stretch, so it's never on a corner, and which way that stretch runs.
    /// </summary>
    public static (MapSpot At, MapSpot Direction) LabelSpot(IReadOnlyList<MapSpot> half)
    {
        if (half.Count < 2)
        {
            return (half[0], new MapSpot(1, 0));
        }

        var best = 1;
        for (var i = 2; i < half.Count; i++)
        {
            if ((half[i] - half[i - 1]).Length > (half[best] - half[best - 1]).Length + 1e-9)
            {
                best = i;
            }
        }

        var step = half[best] - half[best - 1];
        return (half[best - 1] + (step * 0.5), step.Length < 1e-9 ? new MapSpot(1, 0) : step * (1 / step.Length));
    }

    // ------------------------------------------------------------------ bends

    /// <summary>
    /// Adds a bend in the middle of the link's longest stretch, and says which
    /// one it is. A midpoint that had been dragged off the straight line
    /// becomes a bend too, so the link keeps the shape it had.
    /// </summary>
    public static int AddBend(CustomMapDocument map, CustomMapEdge edge)
    {
        if (edge.Waypoints.Count == 0)
        {
            // A right-angled link already turns at its midpoint: that's its first bend.
            if (edge.Routing == CustomMapRouting.RightAngles)
            {
                edge.Waypoints.Add(new CustomMapPoint(edge.MidX, edge.MidY));
                return 0;
            }

            var straight = Halfway(map, edge);
            if (straight is { } centre && (new MapSpot(edge.MidX, edge.MidY) - centre).Length > 1)
            {
                edge.Waypoints.Add(new CustomMapPoint(edge.MidX, edge.MidY));
            }
        }

        var legs = Legs(map, edge);
        var longest = 0;
        for (var i = 1; i < legs.Count; i++)
        {
            if (Length(legs[i]) > Length(legs[longest]) + 1e-9)
            {
                longest = i;
            }
        }

        var (at, _) = Along(legs[longest], Length(legs[longest]) / 2);
        edge.Waypoints.Insert(longest, new CustomMapPoint(Math.Round(at.X), Math.Round(at.Y)));
        return longest;
    }

    /// <summary>The middle of each stretch between bends, where one can be pulled out of the line - none until the link has a bend.</summary>
    public static IReadOnlyList<MapSpot> NewBendSpots(CustomMapDocument map, CustomMapEdge edge) =>
        edge.Waypoints.Count == 0 ? [] : Legs(map, edge).Select(leg => Along(leg, Length(leg) / 2).Point).ToList();

    /// <summary>The drawn line from each bend to the next, node to node.</summary>
    private static List<List<MapSpot>> Legs(CustomMapDocument map, CustomMapEdge edge)
    {
        var a = map.Nodes.First(n => n.Id == edge.Node1Id);
        var b = map.Nodes.First(n => n.Id == edge.Node2Id);
        var stops = edge.Waypoints.Select(w => new MapSpot(w.X, w.Y)).Prepend(new(a.X, a.Y)).Append(new(b.X, b.Y)).ToList();
        var line = edge.Routing == CustomMapRouting.RightAngles ? Square(edge, stops) : stops;

        var legs = new List<List<MapSpot>>();
        var at = 0;
        for (var i = 1; i < stops.Count; i++)
        {
            var end = i == stops.Count - 1 ? line.Count - 1 : line.IndexOf(stops[i], Math.Min(at + 1, line.Count - 1));
            end = Math.Max(end, at);
            legs.Add(line.GetRange(at, end - at + 1));
            at = end;
        }

        return legs;
    }

    // --------------------------------------------------------------- midpoints

    private static MapSpot? Halfway(CustomMapDocument map, CustomMapEdge edge)
    {
        var a = map.Nodes.FirstOrDefault(n => n.Id == edge.Node1Id);
        var b = map.Nodes.FirstOrDefault(n => n.Id == edge.Node2Id);
        return a is null || b is null ? null : new MapSpot((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }

    /// <summary>Links between the same two nodes, either way round, that have no bends of their own to keep them apart.</summary>
    private static List<CustomMapEdge> Parallel(CustomMapDocument map, CustomMapEdge edge) => map.Edges
        .Where(e => e.Waypoints.Count == 0
            && ((e.Node1Id == edge.Node1Id && e.Node2Id == edge.Node2Id) || (e.Node1Id == edge.Node2Id && e.Node2Id == edge.Node1Id)))
        .ToList();

    /// <summary>
    /// The midpoint for one of <paramref name="count"/> parallel links: halfway,
    /// moved out sideways so they fan evenly either side of the straight line.
    /// Which side doesn't depend on which way round a link was drawn.
    /// </summary>
    private static MapSpot Slot(CustomMapDocument map, CustomMapEdge edge, int index, int count)
    {
        var (first, second) = string.CompareOrdinal(edge.Node1Id, edge.Node2Id) <= 0 ? (edge.Node1Id, edge.Node2Id) : (edge.Node2Id, edge.Node1Id);
        var a = map.Nodes.First(n => n.Id == first);
        var b = map.Nodes.First(n => n.Id == second);
        var along = new MapSpot(b.X - a.X, b.Y - a.Y);
        var centre = new MapSpot((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        if (along.Length < 1e-9)
        {
            return centre;
        }

        var offset = (index - ((count - 1) / 2.0)) * ParallelSpacing;
        return centre + (new MapSpot(-along.Y, along.X) * (offset / along.Length));
    }

    /// <summary>
    /// Puts a new or re-ended link's midpoint in place: halfway, or beside any
    /// others between the same nodes, which shuffle up to make room unless
    /// their midpoints have been moved by hand.
    /// </summary>
    public static void Place(CustomMapDocument map, CustomMapEdge edge)
    {
        var all = Parallel(map, edge);
        var others = all.Where(e => e != edge).ToList();
        var untouched = others.Where((e, i) => (new MapSpot(e.MidX, e.MidY) - Slot(map, e, i, others.Count)).Length < 1).ToHashSet();
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i] == edge || untouched.Contains(all[i]))
            {
                SetMidpoint(all[i], Slot(map, all[i], i, all.Count));
            }
        }
    }

    /// <summary>Puts one link's midpoint back halfway, beside any parallel links. A link with bends has no midpoint to move.</summary>
    public static void Recentre(CustomMapDocument map, CustomMapEdge edge)
    {
        var all = Parallel(map, edge);
        if (all.IndexOf(edge) is >= 0 and var index)
        {
            SetMidpoint(edge, Slot(map, edge, index, all.Count));
        }
    }

    private static void SetMidpoint(CustomMapEdge edge, MapSpot at) => (edge.MidX, edge.MidY) = (at.X, at.Y);

    // ------------------------------------------------------------------ moving

    /// <summary>
    /// Moves nodes, and their links with them: a link between two moved nodes
    /// goes along whole, bends and all; one with a single moved end has its
    /// midpoint follow half as far, so a straight link stays straight, while
    /// bends stay where they were put.
    /// </summary>
    public static void MoveNodes(CustomMapDocument map, IReadOnlySet<string> nodeIds, double dx, double dy)
    {
        foreach (var node in map.Nodes.Where(n => nodeIds.Contains(n.Id)))
        {
            node.X += dx;
            node.Y += dy;
        }

        foreach (var edge in map.Edges)
        {
            var ends = (nodeIds.Contains(edge.Node1Id) ? 1 : 0) + (nodeIds.Contains(edge.Node2Id) ? 1 : 0);
            edge.MidX += dx * ends / 2;
            edge.MidY += dy * ends / 2;
            if (ends == 2)
            {
                for (var i = 0; i < edge.Waypoints.Count; i++)
                {
                    edge.Waypoints[i] = new CustomMapPoint(edge.Waypoints[i].X + dx, edge.Waypoints[i].Y + dy);
                }
            }
        }
    }
}
