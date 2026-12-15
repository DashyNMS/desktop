using System.Globalization;
using System.Text.RegularExpressions;
using DesktopNMS.Core.Graphs;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// Restyles a LibreNMS-rendered graph SVG in the app's current theme and
/// accent (issue #14, mockups) - see <see cref="GraphSvgStyle"/>, which does
/// the work and is shared with DashyNMS Mobile. The colours come from the
/// front end's theme (<see cref="UiPlatform.GraphTheme"/>, #249).
/// </summary>
public static partial class GraphSvgTheming
{
    /// <summary>Minimum legible font size in pixels for graph axis and unit labels (#673).</summary>
    public const double MinimumFontSizePx = 12;

    public static string ApplyCurrentTheme(string svg) => GraphSvgStyle.Apply(svg, UiPlatform.GraphTheme.Palette);

    /// <summary>
    /// Restyles a graph SVG for a Dashboard widget, flooring embedded axis and
    /// unit text sizes at <see cref="MinimumFontSizePx"/> so compact charts
    /// stay legible (#673).
    /// </summary>
    public static string ApplyCurrentThemeForWidget(string svg)
        => EnforceMinimumFontSize(ApplyCurrentTheme(svg), MinimumFontSizePx);

    /// <summary>Raises any SVG <c>font-size</c> attribute or CSS declaration below <paramref name="minimumPx"/> to the floor.</summary>
    public static string EnforceMinimumFontSize(string svg, double minimumPx = MinimumFontSizePx)
    {
        if (string.IsNullOrEmpty(svg))
        {
            return svg;
        }

        var raisedAny = false;

        var floored = FontSizeAttributeRegex().Replace(svg, match =>
        {
            if (double.TryParse(match.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size)
                && size > 0
                && size < minimumPx)
            {
                raisedAny = true;
                var unit = match.Groups["unit"].Value;
                var value = minimumPx.ToString("0.##", CultureInfo.InvariantCulture);
                return $"{match.Groups["prefix"].Value}{value}{unit}{match.Groups["quote"].Value}";
            }

            return match.Value;
        });

        floored = FontSizeStyleRegex().Replace(floored, match =>
        {
            if (double.TryParse(match.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size)
                && size > 0
                && size < minimumPx)
            {
                raisedAny = true;
                var unit = match.Groups["unit"].Value;
                var value = minimumPx.ToString("0.##", CultureInfo.InvariantCulture);
                return $"{match.Groups["prefix"].Value}{value}{unit}";
            }

            return match.Value;
        });

        // Enlarging small axis labels can push the rightmost X-axis timestamp a few
        // pixels past the original viewBox edge and crowd the bottom-left Y-axis 0 label.
        // Pad the viewBox slightly and nudge bottom-edge X-axis labels down so they stay legible.
        if (raisedAny)
        {
            double? originalHeight = null;
            floored = ViewBoxRegex().Replace(floored, match =>
            {
                if (double.TryParse(match.Groups["w"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                    && double.TryParse(match.Groups["h"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                {
                    originalHeight = h;
                    var paddedW = (w + 14).ToString("0.##", CultureInfo.InvariantCulture);
                    var paddedH = (h + 6).ToString("0.##", CultureInfo.InvariantCulture);
                    return $"{match.Groups["prefix"].Value}{paddedW}{match.Groups["sep"].Value}{paddedH}{match.Groups["suffix"].Value}";
                }

                return match.Value;
            }, 1);

            if (originalHeight is { } height)
            {
                var threshold = height - 10;
                floored = TextYAttributeRegex().Replace(floored, match =>
                {
                    if (double.TryParse(match.Groups["y"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                        && y >= threshold)
                    {
                        var shifted = (y + 4).ToString("0.##", CultureInfo.InvariantCulture);
                        return $"{match.Groups["prefix"].Value}{shifted}{match.Groups["quote"].Value}";
                    }

                    return match.Value;
                });
            }
        }

        return floored;
    }

    [GeneratedRegex(@"(?<prefix>font-size\s*=\s*(?<quote>[""']))(?<num>\d+(?:\.\d+)?)(?<unit>px|pt)?\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex FontSizeAttributeRegex();

    [GeneratedRegex(@"(?<prefix>font-size\s*:\s*)(?<num>\d+(?:\.\d+)?)(?<unit>px|pt)?", RegexOptions.IgnoreCase)]
    private static partial Regex FontSizeStyleRegex();

    [GeneratedRegex(@"(?<prefix>viewBox\s*=\s*[""']\s*-?\d+(?:\.\d+)?[\s,]+-?\d+(?:\.\d+)?[\s,]+)(?<w>\d+(?:\.\d+)?)(?<sep>[\s,]+)(?<h>\d+(?:\.\d+)?)(?<suffix>\s*[""'])", RegexOptions.IgnoreCase)]
    private static partial Regex ViewBoxRegex();

    [GeneratedRegex(@"(?<prefix><text\b[^>]*\by\s*=\s*(?<quote>[""']))(?<y>\d+(?:\.\d+)?)\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex TextYAttributeRegex();

    /// <summary>Restyled with some series left out - for the Graphs section's own legend.</summary>
    /// <param name="mainColour">The colour for the first series instead of the accent - a single sensor's own graph, kept in the colour its legend entry shows.</param>
    /// <param name="cropLegend">Cut LibreNMS's legend off - the app draws its own.</param>
    /// <param name="comparison">The graph has its previous period drawn in it (#749) - only when the image says so, as older graphs share those colours.</param>
    public static StyledGraph Restyle(string svg, IReadOnlySet<int>? hidden = null, string? mainColour = null, bool cropLegend = false, bool comparison = false)
    {
        var palette = UiPlatform.GraphTheme.Palette;
        return GraphSvgStyle.Restyle(svg, mainColour is null ? palette : palette with { Accent = mainColour }, hidden, cropLegend, comparison);
    }
}