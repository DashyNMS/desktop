using System.Text.Json.Nodes;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Generation for the screen and the request (#767), and whole-proposal
/// review and refinement (#768), through the dashboard's builder.
/// </summary>
public sealed partial class DashboardSwitcherTests
{
    [Fact]
    public async Task Generation_is_told_the_canvas_and_only_the_capabilities_this_app_offers()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"}]}""");
        using var harness = new Harness(reply);
        harness.Vm.UpdateCanvasCapacity(64, 22);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        harness.Vm.Builder!.Request = "Wall display of incidents";
        await harness.Vm.Builder.AskAsync();

        var context = JsonNode.Parse(reply.Context)!;
        Assert.Equal(64, context["canvas"]!["columns"]!.GetValue<int>());
        Assert.Equal(2560, context["canvas"]!["widthPixels"]!.GetValue<int>());
        var top = context["capabilities"]!.AsArray().Single(capability => capability!["kind"]!.GetValue<string>() == "TopInterfaces")!;
        Assert.Equal("live", top["data"]!.GetValue<string>());
        Assert.True(top["spotlight"]!.GetValue<bool>());
        Assert.Contains("3, 5 or 10", top["options"]!["count"]!.GetValue<string>());
        Assert.DoesNotContain(context["capabilities"]!.AsArray(), capability => capability!["kind"]!.GetValue<string>() == "Graylog");
    }

    [Fact]
    public async Task A_first_layout_with_unmet_requests_is_reviewed_instead_of_applied()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","gaps":["Wireless clients: no wireless controllers in the evidence"],"changes":[{"kind":"Alerts"},{"kind":"TopInterfaces","hideQuiet":true}]}
            """));
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Incidents, traffic and wireless clients";
        await builder.AskAsync();

        Assert.Empty(harness.Layout.Widgets);
        Assert.Equal("Alerts", Assert.Single(builder.Drafts).Model.WidgetType);
        Assert.Equal("2 requests Intelligence couldn't cover", builder.GapsText);
        Assert.Equal("Top interfaces can't use hideQuiet.", builder.Gaps[1]);
        Assert.False(builder.ShowGaps);
        builder.ToggleGapsCommand.Execute(null);
        Assert.True(builder.ShowGaps);
    }

    [Fact]
    public async Task A_first_layout_too_big_for_one_screen_is_explained_before_it_is_applied()
    {
        var changes = string.Join(",", Enumerable.Range(0, 8).Select(index => $$"""{"kind":"EventLog","title":"Log {{index}}","search":"s{{index}}"}"""));
        using var harness = new Harness(new Reply($$"""{"mode":"edit","changes":[{{changes}}]}"""));
        harness.Vm.UpdateCanvasCapacity(20, 10);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Eight log searches";
        await builder.AskAsync();

        Assert.Empty(harness.Layout.Widgets);
        Assert.Equal(8, builder.Drafts.Count);
        Assert.Contains("so the dashboard will scroll to show the rest.", builder.LayoutNote);
        builder.ApplyCommand.Execute(null);
        Assert.Equal(8, harness.Layout.Widgets.Count);
        Assert.All(harness.Layout.Widgets, widget => Assert.True(widget.ColumnSpan >= 10 && widget.RowSpan >= 6));
    }

    [Fact]
    public async Task Restricting_only_alerts_to_a_group_leaves_everything_else_as_it_was()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"target":0,"spotlight":[{"kind":"group","id":5}]}]}""");
        using var harness = new Harness(reply, client: Groups());
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Layout.AddWidget("Graph", "Core traffic");
        var widgets = harness.Layout.Snapshot();
        (widgets[0].Column, widgets[0].Row, widgets[0].ColumnSpan, widgets[0].RowSpan, widgets[0].AlertsShowWarning) = (3, 2, 9, 6, false);
        (widgets[1].Column, widgets[1].Row, widgets[1].GraphDeviceId, widgets[1].GraphName, widgets[1].GraphTimeRangePreset) = (14, 0, 1, "device_bits", GraphTimeRangePreset.Week);
        harness.Layout.Restore(widgets);
        var before = harness.Layout.Snapshot();
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Restrict only alerts to North site";
        await builder.AskAsync();

        var draft = Assert.Single(builder.Drafts);
        Assert.Equal("North site", draft.SpotlightText);
        builder.ApplyCommand.Execute(null);

        var after = harness.Layout.Widgets;
        Assert.Equal(("Active alerts", 3, 2, 9, 6, false), (after[0].Title, after[0].Column, after[0].Row, after[0].ColumnSpan, after[0].RowSpan, after[0].AlertsShowWarning));
        Assert.Equal(5, Assert.Single(after[0].Spotlight).Id);
        Assert.Equal(ProposalReview.Coverage(before[1]), ProposalReview.Coverage(after[1]));
        Assert.Equal((before[1].Column, before[1].Row), (after[1].Column, after[1].Row));
        harness.Vm.UndoCommand.Execute(null);
        Assert.Empty(harness.Layout.Widgets[0].Spotlight);
    }

    [Fact]
    public async Task A_Spotlight_LibreNMS_does_not_have_is_held_back_rather_than_widened()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"kind":"DeviceStatus","title":"Retired site","spotlight":[{"kind":"group","id":99}]},{"kind":"AlertsGauge","title":"Spare site","spotlight":[{"kind":"group","id":8}]}]}
            """), client: Groups());
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Status for the retired and spare sites";
        await builder.AskAsync();

        var (retired, spare) = (builder.Drafts[0], builder.Drafts[1]);
        Assert.Equal("group 99 isn't in LibreNMS, so it can't be kept to it.", retired.Issue);
        Assert.False(retired.Included);
        Assert.Null(spare.Issue);
        Assert.Equal("Spare has no devices yet, so this widget will be empty until it does.", spare.Note);
        Assert.True(spare.Included);

        retired.Included = true;
        builder.ApplyCommand.Execute(null);
        Assert.StartsWith("Retired site: group 99 isn't in LibreNMS", builder.Error);
        Assert.Single(harness.Layout.Widgets);
    }

    [Fact]
    public async Task Moving_a_widget_on_request_moves_only_that_widget()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","changes":[{"target":0,"column":20}]}"""));
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Layout.AddWidget("DeviceStatus", "Status");
        var widgets = harness.Layout.Snapshot();
        (widgets[0].Column, widgets[0].Row, widgets[0].ColumnSpan, widgets[0].RowSpan) = (0, 0, 10, 7);
        (widgets[1].Column, widgets[1].Row, widgets[1].ColumnSpan, widgets[1].RowSpan) = (0, 7, 10, 5);
        harness.Layout.Restore(widgets);
        harness.Vm.UpdateCanvasCapacity(40, 16);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Move alerts right";
        await builder.AskAsync();
        builder.ApplyCommand.Execute(null);

        var after = harness.Layout.Widgets;
        Assert.Equal((20, 0, 10, 7), (after[0].Column, after[0].Row, after[0].ColumnSpan, after[0].RowSpan));
        Assert.Equal((0, 7, 10, 5), (after[1].Column, after[1].Row, after[1].ColumnSpan, after[1].RowSpan));
    }

    [Fact]
    public async Task A_widget_moved_on_request_is_never_pushed_aside_by_another_change()
    {
        // As a provider replied to "make the alerts prominent and move them to the right".
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"target":0,"column":13,"row":0,"width":26,"height":10,"priority":1,"size":"large"},{"target":1,"column":0,"row":0},{"target":2,"priority":2,"size":"medium"}]}
            """));
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Layout.AddWidget("DeviceStatus", "Status");
        harness.Layout.AddWidget("AlertsGauge", "Totals");
        harness.Layout.AddWidget("EventLog", "Events");
        var widgets = harness.Layout.Snapshot();
        (widgets[0].Column, widgets[0].Row, widgets[0].ColumnSpan, widgets[0].RowSpan) = (0, 0, 26, 10);
        (widgets[1].Column, widgets[1].Row, widgets[1].ColumnSpan, widgets[1].RowSpan) = (26, 0, 13, 10);
        (widgets[2].Column, widgets[2].Row, widgets[2].ColumnSpan, widgets[2].RowSpan) = (39, 0, 9, 10);
        (widgets[3].Column, widgets[3].Row, widgets[3].ColumnSpan, widgets[3].RowSpan) = (0, 10, 48, 10);
        harness.Layout.Restore(widgets);
        harness.Vm.UpdateCanvasCapacity(48, 20);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Make the alerts prominent and move them to the right";
        await builder.AskAsync();
        builder.ApplyCommand.Execute(null);

        var after = harness.Layout.Widgets;
        Assert.Equal((13, 0, 26, 10), (after[0].Column, after[0].Row, after[0].ColumnSpan, after[0].RowSpan));
        Assert.Equal((0, 0), (after[1].Column, after[1].Row));
        Assert.False(DashboardGrid.Overlaps(GridItem.From(after[0]), GridItem.From(after[2])));
        for (var a = 0; a < after.Count; a++)
            for (var b = a + 1; b < after.Count; b++)
                Assert.False(DashboardGrid.Overlaps(GridItem.From(after[a]), GridItem.From(after[b])), $"{after[a].Title} overlaps {after[b].Title}");
        Assert.Equal(widgets[3].Column, after[3].Column);
    }

    [Fact]
    public async Task Using_the_available_space_rearranges_everything_as_one_undo_step()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","arrange":true,"changes":[{"target":1,"priority":1,"size":"large"}]}"""));
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Layout.AddWidget("TopInterfaces", "Busiest ports");
        harness.Layout.AddWidget("DeviceStatus", "Status");
        var before = harness.Layout.Snapshot();
        harness.Vm.UpdateCanvasCapacity(48, 20);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Use the available space and make traffic prominent";
        await builder.AskAsync();
        Assert.Contains(builder.Slots, slot => slot.Kind == ProposalSlotKind.Move);
        builder.ApplyCommand.Execute(null);

        var after = harness.Layout.Widgets;
        Assert.Equal(48 * 20, after.Sum(widget => widget.ColumnSpan * widget.RowSpan));
        var traffic = after.Single(widget => widget.Title == "Busiest ports");
        Assert.All(after.Where(widget => widget != traffic), other => Assert.True(traffic.ColumnSpan * traffic.RowSpan > other.ColumnSpan * other.RowSpan));
        harness.Vm.UndoCommand.Execute(null);
        Assert.Equal(before.Select(widget => (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan)),
            harness.Layout.Widgets.Select(widget => (widget.Column, widget.Row, widget.ColumnSpan, widget.RowSpan)));
    }

    [Fact]
    public async Task A_failed_refinement_keeps_the_draft_under_review()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts","title":"Kept"}]}""");
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Status");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Add alerts";
        await builder.AskAsync();
        builder.Drafts[0].Title = "Edited";

        reply.Json = "not json";
        builder.Request = "Make it bigger";
        await builder.AskAsync();

        Assert.Equal("Intelligence returned an unreadable proposal. Try again.", builder.Error);
        Assert.Equal("Edited", Assert.Single(builder.Drafts).Title);
        Assert.True(builder.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Refining_a_pending_widget_keeps_the_Spotlight_the_reply_leaves_out()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"TopInterfaces","title":"North ports","spotlight":[{"kind":"group","id":5}]}]}""");
        using var harness = new Harness(reply, client: Groups());
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Busiest ports at North site";
        await builder.AskAsync();

        reply.Json = """{"mode":"edit","changes":[{"kind":"TopInterfaces","title":"North site ports","count":10}]}""";
        builder.Request = "Rename it and show ten";
        await builder.AskAsync();

        var draft = Assert.Single(builder.Drafts);
        Assert.Equal(("North site ports", 10), (draft.Title, draft.Model.TopCount));
        Assert.Equal(5, Assert.Single(draft.Model.Spotlight).Id);
    }

    [Fact]
    public async Task Refining_a_single_new_widget_keeps_its_Spotlight()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"North totals","spotlight":[{"kind":"group","id":5}]}]}""");
        using var harness = new Harness(reply, client: Groups());
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        builder.Request = "Alert totals for North site";
        await builder.AskAsync();
        Assert.Equal("North site", Assert.Single(builder.Drafts).SpotlightText);

        reply.Json = """{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"North site alert totals"}]}""";
        builder.Request = "Rename it";
        await builder.AskAsync();

        var draft = Assert.Single(builder.Drafts);
        Assert.Equal("North site alert totals", draft.Title);
        Assert.Equal(5, Assert.Single(draft.Model.Spotlight).Id);
    }

    [Fact]
    public async Task An_unclear_revision_of_one_of_several_scoped_widgets_is_held_back()
    {
        var reply = new Reply("""
            {"mode":"edit","changes":[{"kind":"AlertsGauge","title":"North totals","spotlight":[{"kind":"group","id":5}]},{"kind":"AlertsGauge","title":"Spare totals","spotlight":[{"kind":"group","id":8}]}]}
            """);
        using var harness = new Harness(reply, client: Groups());
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Totals for both sites";
        await builder.AskAsync();

        reply.Json = """{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"Site totals"}]}""";
        builder.Request = "Rename the totals";
        await builder.AskAsync();

        var draft = Assert.Single(builder.Drafts);
        Assert.StartsWith("Intelligence didn't say which of your pending Alert totals widgets", draft.Issue);
        Assert.False(draft.Included);
        Assert.False(builder.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task An_edit_made_while_a_Spotlight_is_checked_is_kept()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts","title":"First"},{"kind":"AlertsGauge","title":"Second"}]}""");
        var members = new TaskCompletionSource<IReadOnlyList<int>>();
        using var harness = new Harness(reply, client: Groups(members.Task));
        harness.Layout.AddWidget("DeviceStatus", "Status");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Alerts";
        await builder.AskAsync();

        reply.Json = """{"mode":"edit","changes":[{"kind":"Alerts","title":"North alerts","spotlight":[{"kind":"group","id":5}]}]}""";
        builder.Request = "Only North site";
        var refining = builder.AskAsync();
        builder.Drafts[1].Included = false;
        members.SetResult([1, 2]);
        await refining;

        Assert.Contains("You changed the draft", builder.Error);
        Assert.Equal(["First", "Second"], builder.Drafts.Select(draft => draft.Title));
        Assert.False(builder.Drafts[1].Included);
    }

    [Fact]
    public async Task A_port_graph_needs_a_port_graph_type_and_an_edit_can_correct_it()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","changes":[{"kind":"Graph","title":"Uplink","deviceId":1,"graph":"not_a_port_graph","port":"eth1"}]}"""));
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Uplink traffic";
        await builder.AskAsync();

        var draft = Assert.Single(builder.Drafts);
        Assert.Equal("not_a_port_graph isn't a port graph.", draft.Issue);
        Assert.False(draft.Included);

        draft.Model.GraphName = "port_bits";
        draft.Included = true;
        builder.ApplyCommand.Execute(null);
        Assert.Null(builder.Error);
        Assert.Equal("port_bits", harness.Layout.Widgets.Single(widget => widget.Title == "Uplink").GraphName);
    }

    [Fact]
    public async Task An_edit_that_breaks_a_checked_widget_is_caught_at_Apply()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","changes":[{"kind":"Graph","title":"Uplink","deviceId":1,"graph":"port_bits","port":"eth1"}]}"""));
        harness.Layout.AddWidget("Alerts", "Active alerts");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Uplink traffic";
        await builder.AskAsync();
        Assert.Null(Assert.Single(builder.Drafts).Issue);

        builder.Drafts[0].Model.GraphName = "made_up";
        builder.ApplyCommand.Execute(null);

        Assert.Equal("Uplink: made_up isn't a port graph.", builder.Error);
        Assert.Single(harness.Layout.Widgets);
    }

    /// <summary>Synthetic groups for Spotlight checks: North site with two devices, Spare with none.</summary>
    private static ILibreNmsClient Groups(Task<IReadOnlyList<int>>? northMembers = null)
    {
        var groups = Proxy<IDeviceGroupsApi>((method, args) => method.Name switch
        {
            nameof(IDeviceGroupsApi.ListAsync) => Task.FromResult<IReadOnlyList<DeviceGroup>>([new() { Id = 5, Name = "North site" }, new() { Id = 8, Name = "Spare" }]),
            nameof(IDeviceGroupsApi.GetMemberDeviceIdsAsync) => (int)args![0]! == 5
                ? northMembers ?? Task.FromResult<IReadOnlyList<int>>([1, 2])
                : Task.FromResult<IReadOnlyList<int>>([]),
            _ => null,
        });
        return Proxy<ILibreNmsClient>((method, _) => method.Name == "get_DeviceGroups" ? groups : null);
    }
}
