using DesktopNMS.Core.Configuration;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Content-aware layouts (#766): readable sizes, two-dimensional packing, no gaps or overlaps, and an honest impossible fit.</summary>
public sealed class DashboardLayoutEngineTests
{
    private static readonly WidgetSizing Summary = WidgetSizing.Of(8, 4, 10, 5);
    private static readonly WidgetSizing Ranking = WidgetSizing.Of(8, 5, 12, 7);
    private static readonly WidgetSizing Graph = WidgetSizing.Of(10, 5, 16, 7);
    private static readonly WidgetSizing Feed = WidgetSizing.Of(10, 6, 12, 9);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(24)]
    public void Any_number_of_widgets_is_placed_without_overlaps_inside_the_canvas_at_readable_sizes(int count)
    {
        var mix = new[] { Summary, Ranking, Graph, Feed };
        var requests = Enumerable.Range(0, count).Select(index => new LayoutRequest("w" + index, mix[index % mix.Length])).ToList();

        var result = DashboardLayoutEngine.Arrange(requests, 48, 20);

        Assert.Equal(count, result.Items.Count);
        AssertNoOverlaps(result.Items);
        Assert.All(result.Items, item => Assert.True(item.Column >= 0 && item.Column + item.ColumnSpan <= 48, item.Id));
        for (var index = 0; index < count; index++)
        {
            Assert.True(result.Items[index].ColumnSpan >= requests[index].Sizing.MinColumns);
            Assert.True(result.Items[index].RowSpan >= requests[index].Sizing.MinRows);
        }

        if (result.Fits)
        {
            Assert.Null(result.Explanation);
            Assert.True(result.RowsUsed <= 20);
        }
        else
        {
            Assert.Contains("scroll", result.Explanation);
        }
    }

    [Fact]
    public void A_few_widgets_use_the_whole_screen_with_no_gaps()
    {
        var result = DashboardLayoutEngine.Arrange(
            [new("a", Summary), new("b", Summary), new("c", Graph), new("d", Feed)], 48, 20);

        Assert.True(result.Fits);
        Assert.Equal(48 * 20, result.Items.Sum(item => item.ColumnSpan * item.RowSpan));
    }

    [Theory]
    [InlineData(41, 22)]
    [InlineData(25, 15)]
    [InlineData(80, 22)]
    public void Fitting_a_typical_dashboard_leaves_no_holes(int columns, int rows)
    {
        string[] kinds = [DashboardWidgetTypes.Alerts, DashboardWidgetTypes.AlertsGauge, DashboardWidgetTypes.DeviceStatus, DashboardWidgetTypes.Sensors,
            DashboardWidgetTypes.Graph, DashboardWidgetTypes.PinnedDevices, DashboardWidgetTypes.TopInterfaces, DashboardWidgetTypes.RecentlyViewed, DashboardWidgetTypes.EventLog];
        var requests = kinds.Select((kind, index) => new LayoutRequest("w" + index, WidgetCapability.SizingOf(new DashboardWidget { WidgetType = kind }))).ToList();

        var result = DashboardLayoutEngine.Arrange(requests, columns, rows);

        AssertNoOverlaps(result.Items);
        Assert.Equal(columns * result.RowsUsed, result.Items.Sum(item => item.ColumnSpan * item.RowSpan));
    }

    [Fact]
    public void A_summary_strip_sits_above_a_graph_and_a_feed()
    {
        var result = DashboardLayoutEngine.Arrange(
            [new("s1", Summary, Group: "summary"), new("s2", Summary, Group: "summary"), new("s3", Summary, Group: "summary"),
             new("graph", Graph, Shape: "wide"), new("feed", Feed)], 48, 20);

        var strip = result.Items.Take(3).ToList();
        Assert.All(strip, item => Assert.Equal(0, item.Row));
        var graph = result.Items[3];
        var feed = result.Items[4];
        Assert.All(strip, item => Assert.True(item.Row + item.RowSpan <= graph.Row));
        Assert.Equal(graph.Row, feed.Row);
        Assert.True(graph.ColumnSpan > strip[0].ColumnSpan);
    }

    [Fact]
    public void A_honeycomb_sits_beside_two_stacked_rankings()
    {
        var honeycomb = WidgetSizing.Of(8, 5, 13, 9);
        var result = DashboardLayoutEngine.Arrange(
            [new("honeycomb", honeycomb, Priority: 1, Shape: "tall"), new("top1", Ranking, Group: "rankings"), new("top2", Ranking, Group: "rankings")], 48, 20);

        var (hex, top1, top2) = (result.Items[0], result.Items[1], result.Items[2]);
        Assert.Equal((0, 0), (hex.Column, hex.Row));
        Assert.Equal(top1.Column, top2.Column);
        Assert.True(top1.Column >= hex.Column + hex.ColumnSpan);
        Assert.Equal(top1.Row + top1.RowSpan, top2.Row);
        Assert.True(top2.Row < hex.Row + hex.RowSpan, "the stack sits beside the honeycomb, not under it");
    }

    [Fact]
    public void The_primary_widget_gets_the_most_room()
    {
        var result = DashboardLayoutEngine.Arrange(
            [new("main", Graph, Priority: 1, Size: "large"), new("b", Ranking, Priority: 3), new("c", Ranking, Priority: 3), new("d", Summary, Priority: 3)], 48, 20);

        var main = result.Items[0];
        Assert.All(result.Items.Skip(1), other => Assert.True(main.ColumnSpan * main.RowSpan > other.ColumnSpan * other.RowSpan));
    }

    [Fact]
    public void Equal_inputs_give_equal_geometry()
    {
        LayoutRequest[] requests = [new("a", Summary), new("b", Graph, Priority: 1), new("c", Feed, Group: "logs"), new("d", Ranking)];

        var first = DashboardLayoutEngine.Arrange(requests, 40, 18).Items.Select(item => (item.Column, item.Row, item.ColumnSpan, item.RowSpan));
        var second = DashboardLayoutEngine.Arrange(requests, 40, 18).Items.Select(item => (item.Column, item.Row, item.ColumnSpan, item.RowSpan));

        Assert.Equal(first, second);
    }

    [Fact]
    public void Wider_screens_get_wider_widgets_not_just_more_per_row()
    {
        LayoutRequest[] requests = [new("a", Summary), new("b", Graph), new("c", Feed)];

        var laptop = DashboardLayoutEngine.Arrange(requests, 30, 16);
        var ultrawide = DashboardLayoutEngine.Arrange(requests, 80, 20);

        Assert.True(ultrawide.Items.Max(item => item.Column + item.ColumnSpan) > 30);
        Assert.True(ultrawide.Items[1].ColumnSpan > laptop.Items[1].ColumnSpan);
    }

    [Fact]
    public void An_impossible_fit_keeps_readable_sizes_and_says_how_far_it_runs()
    {
        var requests = Enumerable.Range(0, 12).Select(index => new LayoutRequest("w" + index, Feed)).ToList();

        var result = DashboardLayoutEngine.Arrange(requests, 24, 10);

        Assert.False(result.Fits);
        Assert.True(result.RowsUsed > 10);
        Assert.All(result.Items, item => Assert.True(item.ColumnSpan >= 10 && item.RowSpan >= 6));
        Assert.Equal($"These 12 widgets need {result.RowsUsed} rows to stay readable, but the screen shows 10. The dashboard will scroll to show the rest.", result.Explanation);
        AssertNoOverlaps(result.Items);
    }

    private static void AssertNoOverlaps(IReadOnlyList<GridItem> items)
    {
        for (var a = 0; a < items.Count; a++)
        {
            for (var b = a + 1; b < items.Count; b++)
            {
                Assert.False(DashboardGrid.Overlaps(items[a], items[b]), $"{items[a].Id} overlaps {items[b].Id}");
            }
        }
    }
}
