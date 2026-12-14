using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DesktopNMS.Core.Configuration;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One widget to place: its readable sizing, and what Intelligence (or the
/// widget's current place) says about it (#766, #767). Priority 1 is the
/// primary objective, 2 ordinary, 3 supporting. Widgets sharing a group sit
/// together. Shape is "wide", "tall", "square" or "compact"; size "small",
/// "medium" or "large".
/// </summary>
internal sealed record LayoutRequest(string Id, WidgetSizing Sizing, int Priority = 2, string? Group = null, string? Shape = null, string? Size = null);

/// <summary>Where everything went, and - when it couldn't all fit on one screen at a readable size - why, and how far it runs.</summary>
internal sealed record LayoutResult(IReadOnlyList<GridItem> Items, bool Fits, int RowsUsed, string? Explanation);

/// <summary>
/// Content-aware two-dimensional arrangement (#766), shared by generation,
/// refinement and Fit to canvas. Each widget starts at its preferred size,
/// adjusted for priority, shape and size; everything is scaled to the canvas
/// together; then widgets are packed bottom-left on a skyline - so a large
/// graph can sit beside two stacked summaries rather than every row sharing
/// one height - and finally stretched into the space left at the right and
/// bottom, so nothing is left empty and no filler is added. Widths are tried
/// both free and snapped to twelfths of the canvas, which tile more evenly,
/// and the arrangement leaving the least empty space wins. Nothing shrinks
/// below its readable minimum: when the minimums don't fit one screen, the
/// layout runs on below and <see cref="LayoutResult.Explanation"/> says so.
/// Pure and deterministic: equal inputs give equal geometry.
/// </summary>
internal static class DashboardLayoutEngine
{
    /// <summary>Leaves a little slack, so rounding up a few sizes doesn't push the last row off screen.</summary>
    private const double TargetFill = 0.92;

    /// <summary>Growing past twice the preferred size reads as padding; the stretch pass fills what's left instead.</summary>
    private const double MaxGrowth = 2.0;

    public static LayoutResult Arrange(IReadOnlyList<LayoutRequest> requests, int columns, int rows)
    {
        if (requests.Count == 0)
        {
            return new LayoutResult(Array.Empty<GridItem>(), true, 0, null);
        }

        columns = Math.Max(DashboardWidget.MinColumnSpan, columns);
        rows = Math.Max(DashboardWidget.MinRowSpan, rows);
        var ordered = Order(requests);
        var wanted = ordered.Select(request => Wanted(request, columns)).ToArray();
        var area = wanted.Sum(size => (double)size.Columns * size.Rows);
        var scale = Math.Min(MaxGrowth, Math.Sqrt(columns * rows * TargetFill / area));

        // Fitting beats overflowing; then the fewest empty cells; then snapped widths, which read as a tidier grid.
        var unit = Math.Max(1, (int)Math.Round(columns / 12.0));
        var (items, used) = new[] { unit, 1 }.Distinct()
            .Select(snap => Attempt(ordered, wanted, columns, rows, scale, snap))
            .OrderBy(candidate => candidate.Used > rows)
            .ThenBy(candidate => candidate.Used > rows ? candidate.Used : Empty(candidate.Items, columns, candidate.Used))
            .First();
        var fits = used <= rows;
        return new LayoutResult(Reorder(items, requests), fits, used, fits ? null : Overflow(requests.Count, used, rows));
    }

    /// <summary>Shrinks step by step until the packing fits, stopping at the readable minimums, then fills the space left.</summary>
    private static (List<GridItem> Items, int Used) Attempt(IReadOnlyList<LayoutRequest> ordered, (int Columns, int Rows)[] wanted, int columns, int rows, double scale, int snap)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var sizes = ordered.Select((request, index) => Snapped(Scaled(request.Sizing, wanted[index], scale, columns), snap, columns)).ToArray();
            var atMinimum = ordered.Select((request, index) => sizes[index] == Snapped(Minimum(request.Sizing, columns), snap, columns)).All(minimum => minimum);
            Strips(ordered, sizes, columns);
            var items = Pack(ordered, sizes, columns);
            var used = items.Max(item => item.Row + item.RowSpan);
            if (used <= rows || atMinimum)
            {
                Stretch(items, columns, Math.Max(rows, used));
                return (items, items.Max(item => item.Row + item.RowSpan));
            }

            scale *= 0.9;
        }

        throw new InvalidOperationException("The layout did not settle.");
    }

    /// <summary>
    /// A group that would fill most of a row on its own - a set of summaries,
    /// say - becomes a strip across the whole screen at one height, so nothing
    /// unrelated squeezes in beside it. A group wider than the screen wraps
    /// as usual.
    /// </summary>
    private static void Strips(IReadOnlyList<LayoutRequest> ordered, (int Columns, int Rows)[] sizes, int columns)
    {
        for (var start = 0; start < ordered.Count;)
        {
            var group = ordered[start].Group;
            var end = start + 1;
            while (group is { Length: > 0 } && end < ordered.Count && string.Equals(ordered[end].Group, group, StringComparison.OrdinalIgnoreCase))
            {
                end++;
            }

            var width = 0;
            for (var index = start; index < end; index++)
            {
                width += sizes[index].Columns;
            }

            if (end - start > 1 && width >= columns * 0.6 && width <= columns)
            {
                var height = 0;
                for (var index = start; index < end; index++)
                {
                    height = Math.Max(height, sizes[index].Rows);
                }

                // Shares out the row in proportion, the last widget taking the rounding.
                var left = columns;
                for (var index = start; index < end; index++)
                {
                    var share = index == end - 1 ? left : (int)Math.Round(sizes[index].Columns * columns / (double)width);
                    sizes[index] = (share, height);
                    left -= share;
                }
            }

            start = end;
        }
    }

    /// <summary>A width rounded up to the snapping unit, never past the canvas.</summary>
    private static (int Columns, int Rows) Snapped((int Columns, int Rows) size, int snap, int columns)
        => (Math.Min(columns, (size.Columns + snap - 1) / snap * snap), size.Rows);

    /// <summary>Cells left empty above the bottom of the layout - holes the stretch couldn't fill.</summary>
    private static int Empty(IReadOnlyList<GridItem> items, int columns, int used) => columns * used - items.Sum(item => item.ColumnSpan * item.RowSpan);

    /// <summary>The size one widget asks for on its own - for a change to an arranged dashboard, where nothing else is rearranged.</summary>
    public static (int Columns, int Rows) SizeFor(LayoutRequest request, int columns)
    {
        var (width, height) = Wanted(request, Math.Max(DashboardWidget.MinColumnSpan, columns));
        var minimum = Minimum(request.Sizing, Math.Max(DashboardWidget.MinColumnSpan, columns));
        return (Math.Max(minimum.Columns, width), Math.Max(minimum.Rows, height));
    }

    /// <summary>
    /// The first space, row by row, where a widget this size overlaps nothing
    /// and stays within <paramref name="columns"/> - the measured canvas (#765)
    /// rather than a fixed 30-column search, so a wide screen's right side is used.
    /// </summary>
    public static (int Column, int Row) FreeSpot(IReadOnlyList<GridItem> placed, int columnSpan, int rowSpan, int columns)
    {
        var limit = Math.Max(columns, columnSpan);
        var bottom = placed.Count == 0 ? 0 : placed.Max(item => item.Row + item.RowSpan);
        for (var row = 0; row <= bottom; row++)
        {
            for (var column = 0; column + columnSpan <= limit; column++)
            {
                var candidate = new GridItem(string.Empty, column, row, columnSpan, rowSpan);
                if (placed.All(other => !DashboardGrid.Overlaps(candidate, other)))
                {
                    return (column, row);
                }
            }
        }

        return (0, bottom);
    }

    /// <summary>"These 12 widgets need 26 rows to stay readable…" - said rather than squeezed.</summary>
    internal static string Overflow(int widgets, int needed, int available) => string.Create(CultureInfo.CurrentCulture,
        $"{(widgets == 1 ? "This widget needs" : $"These {widgets} widgets need")} {needed} rows to stay readable, but the screen shows {available}. The dashboard will scroll to show the rest.");

    /// <summary>
    /// The primary objective first, so it takes the top left; related widgets
    /// together, each group where its first member was asked for; and
    /// otherwise the order given.
    /// </summary>
    private static List<LayoutRequest> Order(IReadOnlyList<LayoutRequest> requests)
    {
        var first = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var priority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < requests.Count; index++)
        {
            if (requests[index].Group is { Length: > 0 } group)
            {
                first.TryAdd(group, index);
                priority[group] = Math.Min(priority.GetValueOrDefault(group, int.MaxValue), requests[index].Priority);
            }
        }

        return requests
            .Select((request, index) => request.Group is { Length: > 0 } group
                ? (request, index, rank: priority[group], anchor: first[group])
                : (request, index, rank: request.Priority, anchor: index))
            .OrderBy(item => item.rank <= 1 ? 0 : 1)
            .ThenBy(item => item.anchor)
            .ThenBy(item => item.index)
            .Select(item => item.request)
            .ToList();
    }

    /// <summary>The preferred size, adjusted for what was asked: a primary widget gets more room, a supporting one less.</summary>
    private static (int Columns, int Rows) Wanted(LayoutRequest request, int columns)
    {
        double width = request.Sizing.Columns;
        double height = request.Sizing.Rows;
        switch (request.Shape)
        {
            case "wide":
                width *= 1.5;
                break;
            case "tall":
                height *= 1.4;
                break;
            case "square":
                width = height = Math.Max(width, height);
                break;
            case "compact":
                (width, height) = (request.Sizing.MinColumns, request.Sizing.MinRows);
                break;
        }

        var factor = (request.Size switch { "small" => 0.75, "large" => 1.4, _ => 1.0 })
            * (request.Priority switch { <= 1 => 1.35, >= 3 => 0.85, _ => 1.0 });
        var root = Math.Sqrt(factor);
        return (Math.Min(columns, (int)Math.Round(width * root)), (int)Math.Round(height * root));
    }

    private static (int Columns, int Rows) Minimum(WidgetSizing sizing, int columns) => (Math.Min(columns, sizing.MinColumns), sizing.MinRows);

    private static (int Columns, int Rows) Scaled(WidgetSizing sizing, (int Columns, int Rows) wanted, double scale, int columns)
    {
        var minimum = Minimum(sizing, columns);
        return (Math.Clamp((int)Math.Floor(wanted.Columns * scale), minimum.Columns, columns),
            Math.Max(minimum.Rows, (int)Math.Floor(wanted.Rows * scale)));
    }

    /// <summary>
    /// Bottom-left skyline packing: each widget goes where its top edge is
    /// highest, then furthest left, so wide widgets run along the top and
    /// smaller ones stack beside taller ones. A widget that would leave a
    /// sliver beside it at the same height - too narrow for anything still to
    /// place - takes the sliver too, so it doesn't become a hole.
    /// </summary>
    private static List<GridItem> Pack(IReadOnlyList<LayoutRequest> requests, IReadOnlyList<(int Columns, int Rows)> sizes, int columns)
    {
        var skyline = new int[columns];
        var items = new List<GridItem>();
        for (var index = 0; index < requests.Count; index++)
        {
            var (width, height) = sizes[index];
            var bestColumn = 0;
            var bestRow = int.MaxValue;
            for (var column = 0; column + width <= columns; column++)
            {
                var row = 0;
                for (var offset = 0; offset < width; offset++)
                {
                    row = Math.Max(row, skyline[column + offset]);
                }

                if (row < bestRow)
                {
                    (bestRow, bestColumn) = (row, column);
                }
            }

            var narrowest = requests.Skip(index + 1).Select(request => Math.Min(columns, request.Sizing.MinColumns)).DefaultIfEmpty(columns).Min();
            var left = Run(skyline, bestColumn - 1, -1, bestRow);
            var right = Run(skyline, bestColumn + width, 1, bestRow);
            if (left > 0 && left < narrowest)
            {
                bestColumn -= left;
                width += left;
            }

            if (right > 0 && right < narrowest)
            {
                width += right;
            }

            for (var offset = 0; offset < width; offset++)
            {
                skyline[bestColumn + offset] = bestRow + height;
            }

            items.Add(new GridItem(requests[index].Id, bestColumn, bestRow, width, height));
        }

        return items;
    }

    /// <summary>How many columns from <paramref name="start"/>, stepping by <paramref name="step"/>, are free from exactly <paramref name="row"/>.</summary>
    private static int Run(int[] skyline, int start, int step, int row)
    {
        var count = 0;
        for (var column = start; column >= 0 && column < skyline.Length && skyline[column] == row; column += step)
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// Grows widgets into empty space: rightwards to close gaps at row ends,
    /// then downwards to the bottom of the screen, top-left first. Only into
    /// cells nothing else uses, so it never overlaps.
    /// </summary>
    private static void Stretch(List<GridItem> items, int columns, int rows)
    {
        foreach (var item in items.OrderBy(item => item.Row).ThenByDescending(item => item.Column))
        {
            while (item.Column + item.ColumnSpan < columns && Free(items, item, item.Column + item.ColumnSpan, item.Row, 1, item.RowSpan))
            {
                item.ColumnSpan++;
            }
        }

        foreach (var item in items.OrderByDescending(item => item.Row + item.RowSpan).ThenBy(item => item.Column))
        {
            while (item.Row + item.RowSpan < rows && Free(items, item, item.Column, item.Row + item.RowSpan, item.ColumnSpan, 1))
            {
                item.RowSpan++;
            }
        }
    }

    private static bool Free(List<GridItem> items, GridItem self, int column, int row, int columnSpan, int rowSpan)
    {
        var probe = new GridItem(string.Empty, column, row, columnSpan, rowSpan);
        return items.All(other => ReferenceEquals(other, self) || !DashboardGrid.Overlaps(probe, other));
    }

    /// <summary>Back in the order they were asked for, so callers can match results to requests by position as well as ID.</summary>
    private static IReadOnlyList<GridItem> Reorder(List<GridItem> items, IReadOnlyList<LayoutRequest> requests)
    {
        var byId = items.ToDictionary(item => item.Id, StringComparer.Ordinal);
        return requests.Select(request => byId[request.Id]).ToList();
    }
}
