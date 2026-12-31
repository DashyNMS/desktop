namespace DesktopNMS.ViewModels;

/// <summary>How much room the Dependencies map gives a device, in map units.</summary>
internal readonly record struct DependencyMapSizes(double Width, double Height, double ColumnGap, double RowGap)
{
    /// <summary>A dot with its name under it. The width is for the name.</summary>
    public static DependencyMapSizes Dots { get; } = new(118, 40, 10, 64);

    public static DependencyMapSizes Cards { get; } = new(176, 52, 20, 58);
}

/// <summary>Where one device goes: the middle of its box.</summary>
/// <param name="Level">0 for a device that depends on nothing shown.</param>
/// <param name="InBlock">It's in a block of several rows, so its line comes down the gap beside it rather than through the row above.</param>
internal readonly record struct DependencyMapSpot(double X, double Y, int Level, bool InBlock);

/// <summary>
/// Lays the Dependencies map out from the top down (#308): what depends on
/// nothing in the first row, and every device a row below the lowest thing it
/// depends on. A device with two parents is drawn under one and joined to
/// both. A switch with dozens of leaves gets them in a block rather than one
/// row that would make the whole map unreadably wide.
/// </summary>
internal static class DependencyMapLayout
{
    /// <summary>More leaves than this under one device wrap into rows.</summary>
    private const int LeavesPerRow = 6;

    /// <param name="shown">The devices to place.</param>
    /// <param name="parentsOf">What each depends on. Anything not in <paramref name="shown"/> is ignored.</param>
    /// <param name="order">Decides who comes first among siblings.</param>
    /// <param name="loops">Lines that go back up, closing a loop: they're drawn but don't decide where anything goes.</param>
    public static Dictionary<int, DependencyMapSpot> Place(
        IReadOnlyCollection<int> shown,
        Func<int, IReadOnlyList<int>> parentsOf,
        IComparer<int> order,
        DependencyMapSizes sizes,
        out HashSet<(int Parent, int Child)> loops)
    {
        var set = shown.ToHashSet();
        var parents = shown.ToDictionary(id => id, id => parentsOf(id).Where(p => p != id && set.Contains(p)).ToList());
        var children = shown.ToDictionary(id => id, _ => new List<int>());
        foreach (var id in shown.Order(order))
        {
            foreach (var parent in parents[id])
            {
                children[parent].Add(id);
            }
        }

        loops = LoopLines(shown, parents, children, order);
        var levels = Levels(shown, parents, children, loops);
        var down = levels.Keys.OrderBy(id => levels[id]).ToList();

        // The tree the drawing hangs on: each device under one of the parents
        // in the row above it, the first by name.
        var under = new Dictionary<int, List<int>>();
        var tops = new List<int>();
        foreach (var id in shown.Order(order))
        {
            var back = loops;
            var main = parents[id].Where(p => !back.Contains((p, id)) && levels[p] == levels[id] - 1).Order(order).Cast<int?>().FirstOrDefault();
            if (main is { } parent)
            {
                if (!under.TryGetValue(parent, out var list))
                {
                    under[parent] = list = [];
                }

                list.Add(id);
            }
            else
            {
                tops.Add(id);
            }
        }

        // How wide each branch is, from the bottom up.
        var column = sizes.Width + sizes.ColumnGap;
        var row = sizes.Height + sizes.RowGap;
        var width = new Dictionary<int, double>();
        var blocks = new Dictionary<int, (List<int> Leaves, int Columns)>();
        foreach (var id in Enumerable.Reverse(down))
        {
            if (!under.TryGetValue(id, out var below))
            {
                width[id] = column;
                continue;
            }

            // One with a child drawn under another parent isn't a leaf: rows further down, it could end up below that child.
            var back = loops;
            var leaves = below.Where(c => children[c].All(child => back.Contains((c, child)))).ToList();
            var columns = leaves.Count;
            if (leaves.Count > LeavesPerRow)
            {
                // Wider than tall, as the window is.
                columns = Math.Max(LeavesPerRow, (int)Math.Ceiling(Math.Sqrt(leaves.Count * 2.0 * row / column)));
                columns = Math.Min(columns, leaves.Count);
                blocks[id] = (leaves, columns);
                width[id] = Math.Max(column, below.Except(leaves).Sum(c => width[c]) + (columns * column));
            }
            else
            {
                width[id] = Math.Max(column, below.Sum(c => width[c]));
            }
        }

        // Then left to right, from the top down.
        var spots = new Dictionary<int, DependencyMapSpot>(shown.Count);
        var left = new Dictionary<int, double>();
        var x = 0.0;
        foreach (var top in tops.OrderByDescending(id => width[id]).ThenBy(id => id, order))
        {
            left[top] = x;
            x += width[top];
        }

        var inBlock = new HashSet<int>();
        foreach (var id in down)
        {
            if (!inBlock.Contains(id))
            {
                spots[id] = new DependencyMapSpot(left[id] + (width[id] / 2), levels[id] * row, levels[id], false);
            }

            if (!under.TryGetValue(id, out var below))
            {
                continue;
            }

            var hasBlock = blocks.TryGetValue(id, out var block);
            var branches = hasBlock ? below.Except(block.Leaves).ToList() : below;
            var used = branches.Sum(c => width[c]) + (hasBlock ? block.Columns * column : 0);
            var at = left[id] + ((width[id] - used) / 2);
            foreach (var child in branches)
            {
                left[child] = at;
                at += width[child];
            }

            for (var i = 0; hasBlock && i < block.Leaves.Count; i++)
            {
                var leaf = block.Leaves[i];
                inBlock.Add(leaf);
                spots[leaf] = new DependencyMapSpot(
                    at + (((i % block.Columns) + 0.5) * column),
                    (levels[leaf] * row) + (i / block.Columns * (sizes.Height + (sizes.RowGap / 3))),
                    levels[leaf],
                    true);
            }
        }

        return spots;
    }

    /// <summary>The lines that lead back to something already above them, found by walking down with a stack of its own: a long chain would overflow recursion.</summary>
    private static HashSet<(int Parent, int Child)> LoopLines(
        IReadOnlyCollection<int> shown, Dictionary<int, List<int>> parents, Dictionary<int, List<int>> children, IComparer<int> order)
    {
        var loops = new HashSet<(int, int)>();
        var done = new HashSet<int>();
        var above = new HashSet<int>();
        var stack = new Stack<(int Id, int Next)>();

        // From the devices with nothing above them first; whatever is left is in a loop, or hangs off one.
        foreach (var start in shown.OrderBy(id => parents[id].Count == 0 ? 0 : 1).ThenBy(id => id, order))
        {
            if (done.Contains(start))
            {
                continue;
            }

            stack.Push((start, 0));
            above.Add(start);
            while (stack.TryPop(out var step))
            {
                var (id, next) = step;
                if (next == children[id].Count)
                {
                    above.Remove(id);
                    done.Add(id);
                    continue;
                }

                stack.Push((id, next + 1));
                var child = children[id][next];
                if (above.Contains(child))
                {
                    loops.Add((id, child));
                }
                else if (!done.Contains(child))
                {
                    above.Add(child);
                    stack.Push((child, 0));
                }
            }
        }

        return loops;
    }

    /// <summary>Each device a row below the lowest of its parents.</summary>
    private static Dictionary<int, int> Levels(
        IReadOnlyCollection<int> shown, Dictionary<int, List<int>> parents, Dictionary<int, List<int>> children, HashSet<(int Parent, int Child)> loops)
    {
        var levels = new Dictionary<int, int>();
        var waiting = shown.ToDictionary(id => id, id => parents[id].Count(p => !loops.Contains((p, id))));
        var ready = new Queue<int>(shown.Where(id => waiting[id] == 0));
        foreach (var id in ready)
        {
            levels[id] = 0;
        }

        while (ready.TryDequeue(out var id))
        {
            foreach (var child in children[id].Where(c => !loops.Contains((id, c))))
            {
                levels[child] = Math.Max(levels.GetValueOrDefault(child), levels[id] + 1);
                if (--waiting[child] == 0)
                {
                    ready.Enqueue(child);
                }
            }
        }

        return levels;
    }
}
