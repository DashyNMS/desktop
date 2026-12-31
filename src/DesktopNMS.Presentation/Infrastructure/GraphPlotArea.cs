using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Where the time axis runs across a LibreNMS graph, as shares of the
/// image's width (#749) - so a drag or a wheel turn over the graph can be
/// turned into a time, and a selection drawn over the right stretch of it.
/// Only the axis is read: no value is ever taken from the drawing.
/// </summary>
/// <param name="Left">The axis's start, 0 the image's left edge and 1 its right.</param>
/// <param name="Right">The axis's end.</param>
public sealed partial record GraphPlotArea(double Left, double Right)
{
    /// <summary>The whole width - for an image whose axis can't be found.</summary>
    public static GraphPlotArea Whole { get; } = new(0, 1);

    /// <summary>How far along the window a point is, 0 its start and 1 its end, from its share of the image's width.</summary>
    public double ToWindow(double imageShare) => Math.Clamp((imageShare - Left) / (Right - Left), 0, 1);

    /// <summary>
    /// The axis of an rrdtool SVG as LibreNMS sends it: the longest horizontal
    /// line in rrdtool's axis colour (#1F1F1F). rrdtool draws it 4px past each
    /// end of the plot, which is exactly the width of the graph asked for.
    /// Null when there's none - an error image. LibreNMS has a graph under
    /// 350px wide drawn at three quarters of its size: its image is scaled, and
    /// its lines keep their full-size coordinates with a transform beside them.
    /// </summary>
    public static GraphPlotArea? Find(string? svg)
    {
        if (string.IsNullOrEmpty(svg) || RootWidth(svg) is not { } width || width <= 0)
        {
            return null;
        }

        var axis = AxisPath().Matches(svg)
            .Select(m => (Scale: m.Groups["scale"].Success ? Number(m.Groups["scale"].Value) : 1, From: Number(m.Groups["x1"].Value), To: Number(m.Groups["x2"].Value), Y1: Number(m.Groups["y1"].Value), Y2: Number(m.Groups["y2"].Value)))
            .Where(line => Math.Abs(line.Y1 - line.Y2) < 0.01 && line.To > line.From)
            .OrderByDescending(line => (line.To - line.From) * line.Scale)
            .FirstOrDefault();
        if ((axis.To - axis.From) * axis.Scale < width / 4)
        {
            return null;
        }

        return new GraphPlotArea((axis.From + AxisOverhang) * axis.Scale / width, (axis.To - AxisOverhang) * axis.Scale / width);
    }

    private const double AxisOverhang = 4;

    private static double? RootWidth(string svg)
    {
        var root = RootViewBox().Match(svg);
        return root.Success ? Number(root.Groups["w"].Value) : null;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"<svg\b[^>]*\bviewBox=""\s*[-\d.]+[\s,]+[-\d.]+[\s,]+(?<w>[\d.]+)")]
    private static partial Regex RootViewBox();

    [GeneratedRegex(@"<path\b[^>]*\bstroke=""rgb\(12(?:\.\d+)?%, 12(?:\.\d+)?%, 12(?:\.\d+)?%\)""[^>]*\bd=""M (?<x1>[\d.]+) (?<y1>[\d.]+) L (?<x2>[\d.]+) (?<y2>[\d.]+) ""(?: transform=""matrix\((?<scale>[\d.]+), 0, 0, [\d.]+, 0, 0\)"")?")]
    private static partial Regex AxisPath();
}
