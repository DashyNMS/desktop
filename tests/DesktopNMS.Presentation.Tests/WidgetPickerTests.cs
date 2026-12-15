using System;
using System.Linq;
using DesktopNMS.Core.Configuration;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Presentation unit tests for #674: widget picker drawer defaults to All,
/// shows at most one status tag per card, marks unavailable cards recessed,
/// and keeps the primary action count-aware.
/// </summary>
public sealed class WidgetPickerTests
{
    [Fact]
    public void WidgetPicker_defaults_to_All_category_with_all_widgets_visible()
    {
        var context = new WidgetPickerContext(
            OnDashboard: [DashboardWidgetTypes.RecentlyViewed],
            PinnedDevicesEnabled: true,
            PinnedDeviceCount: 2,
            GraylogConfigured: true);
        var catalog = WidgetPickerViewModel.DefaultCatalog(context);
        var picker = new WidgetPickerViewModel(catalog);

        Assert.Equal(WidgetPickerViewModel.AllCategory, picker.SelectedCategory.Name);
        Assert.True(picker.SelectedCategory.IsSelected);
        Assert.Equal(catalog.Count, picker.Widgets.Count);

        // Actionable widgets sort ahead of unavailable ("On dashboard" / "Needs setup") cards.
        Assert.True(picker.Widgets[0].IsAvailable);
        var firstUnavailable = picker.Widgets.ToList().FindIndex(w => !w.IsAvailable);
        Assert.True(firstUnavailable > 0);
        Assert.All(picker.Widgets.Skip(firstUnavailable), w => Assert.False(w.IsAvailable));
    }

    [Fact]
    public void WidgetPicker_primary_action_and_footer_reflect_selection_count()
    {
        var catalog = WidgetPickerViewModel.DefaultCatalog(
            new WidgetPickerContext(Array.Empty<string>(), true, 0, false));
        var picker = new WidgetPickerViewModel(catalog);

        Assert.Equal("Add widgets", picker.AddText);
        Assert.Equal("Select widgets to add", picker.ChosenText);
        Assert.False(picker.AddCommand.CanExecute(null));

        picker.Toggle(catalog[0]);
        Assert.Equal("Add 1 widget", picker.AddText);
        Assert.Equal("1 selected", picker.ChosenText);
        Assert.True(picker.AddCommand.CanExecute(null));

        picker.Toggle(catalog[1]);
        Assert.Equal("Add 2 widgets", picker.AddText);
        Assert.Equal("2 selected", picker.ChosenText);

        picker.Toggle(catalog[0]);
        Assert.Equal("Add 1 widget", picker.AddText);
        Assert.Equal("1 selected", picker.ChosenText);
    }

    [Fact]
    public void WidgetPicker_cards_have_at_most_one_status_tag_and_recessed_unavailable_state()
    {
        var context = new WidgetPickerContext(
            OnDashboard: [DashboardWidgetTypes.RecentlyViewed, DashboardWidgetTypes.TopInterfaces],
            PinnedDevicesEnabled: true,
            PinnedDeviceCount: 3,
            GraylogConfigured: false);
        var catalog = WidgetPickerViewModel.DefaultCatalog(context);

        var alerts = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.RecentlyViewed);
        Assert.False(alerts.IsAvailable);
        Assert.True(alerts.IsRecessed);
        Assert.Equal("On dashboard", alerts.StatusTagText);
        Assert.False(alerts.IsAccentStatusTag);

        var graylog = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.Graylog);
        Assert.False(graylog.IsAvailable);
        Assert.True(graylog.IsRecessed);
        Assert.Equal("Needs setup", graylog.StatusTagText);
        Assert.False(graylog.IsAccentStatusTag);

        var topInterfaces = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.TopInterfaces);
        Assert.True(topInterfaces.IsAvailable);
        Assert.False(topInterfaces.IsRecessed);
        Assert.Equal("Add again", topInterfaces.StatusTagText);
        Assert.True(topInterfaces.IsAccentStatusTag);

        var pinned = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.PinnedDevices);
        Assert.True(pinned.IsAvailable);
        Assert.False(pinned.IsRecessed);
        Assert.Equal("You've pinned 3 devices", pinned.StatusTagText);
        Assert.True(pinned.IsAccentStatusTag);

        var topErrors = catalog.Single(e => e.WidgetType == DashboardWidgetTypes.TopErrors);
        Assert.True(topErrors.IsAvailable);
        Assert.False(topErrors.IsRecessed);
        Assert.Null(topErrors.StatusTagText);
        Assert.False(topErrors.HasStatusTag);
    }
}
