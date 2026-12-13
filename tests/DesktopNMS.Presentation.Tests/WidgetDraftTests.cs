using System;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

public sealed class WidgetDraftTests
{
    [Theory]
    [InlineData(31, 17)]
    [InlineData(DashboardWidget.MaxSpan, DashboardWidget.MaxSpan)]
    public void Renaming_preserves_supported_sizes(int columns, int rows)
    {
        var model = new DashboardWidget { WidgetType = "DeviceStatus", ColumnSpan = columns, RowSpan = rows };
        var draft = new WidgetDraft(model, model) { Title = "Renamed" };

        var result = draft.Build([]);

        Assert.Equal((columns, rows), (result.ColumnSpan, result.RowSpan));
    }

    [Fact]
    public void Existing_custom_range_can_be_kept_or_replaced_by_a_preset()
    {
        var model = new DashboardWidget
        {
            WidgetType = "Graph", Title = "Uptime", GraphDeviceId = 1, GraphName = "device_uptime",
            GraphTimeRangePreset = GraphTimeRangePreset.Custom,
            GraphCustomFrom = new DateTime(2025, 1, 1), GraphCustomTo = new DateTime(2025, 1, 3),
        };
        var draft = new WidgetDraft(model, model) { Title = "Renamed" };

        Assert.Contains("Custom", draft.Ranges);
        var kept = draft.Build([]);
        Assert.Equal(GraphTimeRangePreset.Custom, kept.GraphTimeRangePreset);
        Assert.Equal(model.GraphCustomFrom, kept.GraphCustomFrom);
        Assert.Equal(model.GraphCustomTo, kept.GraphCustomTo);

        draft.Range = "Week";
        var replaced = draft.Build([]);
        Assert.Equal(GraphTimeRangePreset.Week, replaced.GraphTimeRangePreset);
        Assert.Null(replaced.GraphCustomFrom);
        Assert.Null(replaced.GraphCustomTo);
        var preset = new WidgetDraft(replaced);
        Assert.DoesNotContain("Custom", preset.Ranges);
        preset.Range = "Custom";
        Assert.Throws<FormatException>(() => preset.Build([]));
    }
}
