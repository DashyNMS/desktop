using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Intelligence;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using DesktopNMS.Services.Intelligence;
using DesktopNMS.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Several dashboards on the Dashboard tab (#93): the switcher shows the
/// chosen dashboard's widgets, Undo starts again on each, a second empty
/// dashboard gets the plain empty state rather than the welcome, and delete
/// asks first.
/// </summary>
public sealed partial class DashboardSwitcherTests
{
    [Fact]
    public async Task Even_a_new_dashboard_reply_only_adds_to_the_current_dashboard()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"new","name":"Shift","changes":[{"library":0},{"kind":"Alerts","title":"Critical","warning":false}]}
            """));
        harness.Layout.AddWidget("AlertsGauge", "Original");
        var vm = harness.Vm;
        var definition = new CustomWidgetDefinition("devices", "stat", "status", "equals", "Down", "", "", "", 10);
        vm.Library.Save([definition.Create("Down devices")]);
        vm.IsEditMode = true;
        vm.OpenBuilderCommand.Execute("dashboard");
        var builder = Assert.IsType<DashboardBuilderViewModel>(vm.Builder);
        builder.Request = "Create a shift view";
        await builder.AskAsync();
        Assert.Null(builder.Error);
        Assert.Single(harness.Layout.Dashboards);
        foreach (var draft in builder.Drafts) draft.Included = false;
        Assert.False(builder.ApplyCommand.CanExecute(null));
        foreach (var draft in builder.Drafts) draft.Included = true;
        Assert.True(builder.ApplyCommand.CanExecute(null));
        builder.ApplyCommand.Execute(null);
        Assert.Single(harness.Layout.Dashboards);
        Assert.Equal("Original", harness.Layout.Widgets[0].Title);
        var widgets = harness.Layout.Widgets.Skip(1).ToList();
        Assert.Equal(2, widgets.Count);
        Assert.Equal(definition, CustomWidgetDefinition.Read(widgets[0]));
        Assert.NotEqual(Assert.Single(vm.Library.Load()).Id, widgets[0].Id);
        Assert.False(widgets[1].AlertsShowWarning);
        Assert.False(DashboardGrid.Overlaps(GridItem.From(widgets[0]), GridItem.From(widgets[1])));
        var imported = DashboardFile.Read(DashboardFile.Write(harness.Layout.Current));
        Assert.Equal(definition, CustomWidgetDefinition.Read(imported.Widgets[1]));
    }

    [Fact]
    public async Task Switching_creation_modes_and_a_failed_request_preserve_the_draft()
    {
        using var harness = new Harness(new Reply("unreadable"));
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        Assert.True(builder.CanAsk);
        builder.Request = "Show temperatures";
        builder.BuildCommand.Execute(null);
        builder.DescribeCommand.Execute(null);
        Assert.Empty(builder.Drafts);
        builder.BuildCommand.Execute(null);
        Assert.False(builder.CanAsk);
        var original = builder.Selected!;
        original.Source = "sensors";
        original.SensorClass = "temperature";
        original.Visual = "honeycomb";
        builder.DescribeCommand.Execute(null);
        Assert.Equal("Show temperatures", builder.Request);
        await builder.AskAsync();
        Assert.NotNull(builder.Error);
        Assert.Same(original, builder.Selected);
        builder.ApplyCommand.Execute(null);
        var definition = CustomWidgetDefinition.Read(Assert.Single(harness.Layout.Widgets));
        Assert.Equal("temperature", definition!.SensorClass);
        Assert.Equal("current", definition.Field);
    }

    [Fact]
    public async Task Identical_saved_widgets_are_only_proposed_once_on_the_open_dashboard()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"library":0},{"library":0,"title":"Another title"}]}
            """));
        var vm = harness.Vm;
        vm.Library.Save([new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "", 12).Create("Availability")]);
        vm.NewDashboardCommand.Execute(null);
        vm.OpenBuilderCommand.Execute("dashboard");
        var builder = vm.Builder!;
        builder.Request = "Show availability";
        await builder.AskAsync();
        Assert.False(vm.IsBuilderOpen);
        Assert.Equal(2, harness.Layout.Dashboards.Count);
        Assert.Single(harness.Layout.Widgets);
        Assert.Empty(harness.Layout.Default.Widgets);
    }

    [Fact]
    public async Task Only_confirmed_edits_apply_and_one_undo_restores_the_layout()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"target":0,"remove":true},{"target":1,"kind":"Alerts","title":"New"},{"kind":"AlertsGauge","title":"Totals"}]}
            """));
        harness.Layout.AddWidget("DeviceStatus", "Keep");
        harness.Layout.AddWidget("Alerts", "Original");
        var vm = harness.Vm;
        vm.IsEditMode = true;
        vm.OpenBuilderCommand.Execute("dashboard");
        var builder = Assert.IsType<DashboardBuilderViewModel>(vm.Builder);
        builder.Request = "Suggest improvements";
        await builder.AskAsync();
        Assert.Null(builder.Error);
        builder.Drafts[0].Included = false;
        builder.Drafts[1].Title = "Revised";
        builder.ApplyCommand.Execute(null);
        Assert.Equal(new[] { "Keep", "Revised", "Totals" }, harness.Layout.Widgets.Select(widget => widget.Title));
        vm.UndoCommand.Execute(null);
        Assert.Equal(new[] { "Keep", "Original" }, harness.Layout.Widgets.Select(widget => widget.Title));
    }

    [Fact]
    public async Task Dashboard_sharing_confirms_inline_once_and_persists_across_sessions()
    {
        var reply = new Reply("""{"mode":"edit","changes":[]}""");
        var sharingFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var harness = new Harness(reply, sharingFile: sharingFile, sharingAllowed: null);
            harness.Vm.OpenBuilderCommand.Execute("dashboard");
            var builder = harness.Vm.Builder!;
            builder.Request = "Review the layout";
            await builder.AskAsync();
            Assert.True(builder.ConfirmingSharing);
            Assert.Equal("Share dashboard data with Intelligence?", builder.ActiveHeading);
            Assert.Null(harness.LastConfirmMessage);
            Assert.Empty(reply.Prompt);

            builder.CancelSharingCommand.Execute(null);
            Assert.False(builder.ConfirmingSharing);
            Assert.Equal("Review the layout", builder.Request);
            Assert.Empty(reply.Prompt);

            await builder.AskAsync();
            Assert.True(builder.ConfirmingSharing);
            await builder.ConfirmSharingAsync();
            Assert.False(builder.ConfirmingSharing);
            Assert.Equal("Review the layout", reply.Prompt);
            Assert.True(DashboardSharingPreference.Load(sharingFile));

            // Subsequent sessions and restarts send directly without confirming again.
            builder.CloseCommand.Execute(null);
            harness.Vm.OpenBuilderCommand.Execute("dashboard");
            harness.Vm.Builder!.Request = "Another review";
            await harness.Vm.Builder.AskAsync();
            Assert.False(harness.Vm.Builder.ConfirmingSharing);
            Assert.Equal("Another review", reply.Prompt);

            using var restarted = new Harness(reply, sharingFile: sharingFile, sharingAllowed: null);
            restarted.Vm.OpenBuilderCommand.Execute("dashboard");
            restarted.Vm.Builder!.Request = "After restart";
            await restarted.Vm.Builder.AskAsync();
            Assert.False(restarted.Vm.Builder.ConfirmingSharing);
            Assert.Equal("After restart", reply.Prompt);
        }
        finally
        {
            if (File.Exists(sharingFile)) File.Delete(sharingFile);
        }
    }

    [Fact]
    public void Failed_save_retains_draft_and_retry_does_not_duplicate_library_entry()
    {
        using var harness = new Harness { SaveSucceeds = false };
        harness.Vm.OpenBuilderCommand.Execute("manual");
        var builder = harness.Vm.Builder!;
        builder.Selected!.Title = "Availability";
        builder.ApplyCommand.Execute(null);
        Assert.Same(builder, harness.Vm.Builder);
        Assert.NotNull(builder.Error);
        Assert.Empty(harness.Layout.Widgets);
        harness.SaveSucceeds = true;
        builder.ApplyCommand.Execute(null);
        Assert.Null(harness.Vm.Builder);
        Assert.Equal("Availability", Assert.Single(harness.Layout.Widgets).Title);
        Assert.Single(harness.Vm.Library.Load());
    }

    [Fact]
    public void Picker_refresh_preserves_chosen_templates_hidden_by_search()
    {
        using var harness = new Harness();
        var original = harness.Layout.AddWidget("Alerts", "Alerts");
        var vm = harness.Vm;
        vm.Library.Save([new CustomWidgetDefinition("devices", "stat", "status", "any", "", "", "", "", 10).Create("Inventory")]);
        vm.AddWidgetCommand.Execute(null);
        var picker = vm.WidgetPicker!;
        picker.Widgets.Single(entry => entry.Template != null).IsChosen = true;
        picker.SearchText = "Device status";
        picker.Widgets.Single(entry => entry.WidgetType == "DeviceStatus").IsChosen = true;
        harness.Layout.RemoveWidget(original.Id);
        vm.WidgetPicker!.AddCommand.Execute(null);
        Assert.Contains(harness.Layout.Widgets, widget => widget.Title == "Inventory");
        Assert.Contains(harness.Layout.Widgets, widget => widget.WidgetType == "DeviceStatus");
    }

    [Fact]
    public void Fit_command_refreshes_when_switching_dashboards()
    {
        using var harness = new Harness();
        var populated = harness.Layout.Current.Id;
        harness.Layout.AddWidget("Alerts", "Alerts");
        harness.Layout.Show(harness.Layout.CreateDashboard("Empty").Id);
        var fit = harness.Vm.FitToCanvasCommand;
        var enabled = fit.CanExecute(null);
        Assert.False(enabled);
        fit.CanExecuteChanged += (_, _) => enabled = fit.CanExecute(null);
        harness.Layout.Show(populated);
        Assert.True(enabled);
    }

    [Fact]
    public void Manual_widgets_are_saved_only_on_confirmation_and_reusable_from_the_picker()
    {
        using var harness = new Harness();
        var vm = harness.Vm;
        vm.OpenBuilderCommand.Execute("manual");
        vm.Builder!.CloseCommand.Execute(null);
        Assert.Empty(vm.Library.Load());
        vm.OpenBuilderCommand.Execute("manual");
        vm.Builder!.Selected!.Title = "Servers";
        vm.Builder.Selected.Group = "Servers";
        vm.Builder.ApplyCommand.Execute(null);
        var first = Assert.Single(harness.Layout.Widgets);
        vm.AddWidgetCommand.Execute(null);
        var picker = vm.WidgetPicker!;
        picker.SelectedCategory = picker.Categories.Single(category => category.Name == "Library");
        Assert.Single(picker.Widgets).IsChosen = true;
        picker.AddCommand.Execute(null);
        Assert.Equal(2, harness.Layout.Widgets.Count);
        Assert.NotEqual(first.Id, harness.Layout.Widgets[1].Id);
        Assert.Equal("Servers", CustomWidgetDefinition.Read(harness.Layout.Widgets[1])?.Group);
    }

    [Theory]
    [InlineData("{\"mode\":\"edit\",\"changes\":[{\"kind\":\"Script\"}]}")]
    [InlineData("{\"mode\":\"edit\",\"changes\":[{\"kind\":\"Alerts\",\"code\":\"ignored\"}]}")]
    [InlineData("{\"mode\":\"edit\",\"changes\":[{\"target\":0,\"remove\":true}]}")]
    [InlineData("{\"mode\":\"edit\",\"changes\":[{\"library\":9}]}")]
    [InlineData("{\"mode\":\"edit\",\"changes\":[{\"kind\":\"Custom\",\"custom\":{\"source\":\"sql\"}}]}")]
    public async Task Describe_widget_rejects_invalid_or_destructive_replies(string reply)
    {
        using var harness = new Harness(new Reply(reply));
        harness.Layout.AddWidget("Alerts", "Original");
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        builder.Request = "Add a widget";
        await builder.AskAsync();
        Assert.NotNull(builder.Error);
        Assert.Empty(builder.Drafts);
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);
        Assert.Empty(harness.Vm.Library.Load());
    }

    [Theory]
    [InlineData(30, 15)]
    [InlineData(22, 12)]
    public async Task Mixed_dashboard_uses_available_catalog_and_fits_the_viewport(int columns, int rows)
    {
        var reply = new Reply("""
            {"mode":"edit","changes":[{"library":0},{"library":1},{"kind":"Alerts"},{"kind":"TopInterfaces"}]}
            """);
        using var harness = new Harness(reply);
        var vm = harness.Vm;
        vm.Library.Save([new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "East", "", 100).Create("East"),
            new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "West", "", 100).Create("West")]);
        vm.UpdateCanvasCapacity(columns, rows);
        vm.OpenBuilderCommand.Execute("dashboard");
        var builder = vm.Builder!;
        builder.Request = "Show both groups, active alerts and fleet traffic";
        await builder.AskAsync();
        Assert.Null(builder.Error);
        Assert.Contains("Live ranking of the busiest ports", reply.Context);
        var widgets = harness.Layout.Widgets;
        Assert.Equal(new[] { "Custom", "Custom", "Alerts", "TopInterfaces" }, widgets.Select(widget => widget.WidgetType));
        Assert.All(widgets, widget =>
        {
            Assert.InRange(widget.ColumnSpan, 6, columns - widget.Column);
            Assert.InRange(widget.RowSpan, 4, rows - widget.Row);
        });
        Assert.Equal(rows * columns, widgets.Sum(widget => widget.ColumnSpan * widget.RowSpan));
        Assert.False(vm.ShowAddSpace);
        vm.UpdateCanvasCapacity(26, 13);
        vm.FitToCanvasCommand.Execute(null);
        Assert.All(harness.Layout.Widgets, widget => Assert.True(widget.Row + widget.RowSpan <= 13 && widget.Column + widget.ColumnSpan <= 26));
        vm.UndoCommand.Execute(null);

        // Too small for these at a readable size: they keep it and the toast says how far they run (#766).
        vm.UpdateCanvasCapacity(18, 10);
        vm.FitToCanvasCommand.Execute(null);
        Assert.Contains("so the dashboard will scroll to show the rest.", vm.ToastText);
        Assert.All(harness.Layout.Widgets, widget => Assert.True(widget.Column + widget.ColumnSpan <= 18));
        vm.UndoCommand.Execute(null);
        Assert.Equal(rows, harness.Layout.Widgets.Max(widget => widget.Row + widget.RowSpan));
    }

    [Fact]
    public async Task First_generation_sizes_by_content_and_undo_restores_the_blank_dashboard()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"library":0},{"kind":"Alerts"},{"kind":"DeviceStatus"}]}
            """));
        var vm = harness.Vm;
        vm.Library.Save([new CustomWidgetDefinition("devices", "honeycomb", "status", "any", "", "", "", "", 60).Create("Fleet")]);
        vm.OpenBuilderCommand.Execute("dashboard");
        var builder = vm.Builder!;
        Assert.True(builder.FirstLayout);
        builder.Request = "Create a monitoring view";
        await builder.AskAsync();
        Assert.Null(builder.Error);
        Assert.False(vm.IsBuilderOpen);
        var widgets = harness.Layout.Widgets;
        Assert.Equal(3, widgets.Count);

        // The 60-cell honeycomb gets the most room; the counts stack beside it, and nothing is left empty (#766).
        Assert.All(widgets.Skip(1), other => Assert.True(widgets[0].ColumnSpan * widgets[0].RowSpan > other.ColumnSpan * other.RowSpan));
        Assert.Equal(widgets[1].Column, widgets[2].Column);
        Assert.Equal(widgets[1].Row + widgets[1].RowSpan, widgets[2].Row);
        Assert.Equal(30 * 16, widgets.Sum(widget => widget.ColumnSpan * widget.RowSpan));
        vm.UndoCommand.Execute(null);
        Assert.Empty(harness.Layout.Widgets);
    }

    [Fact]
    public async Task Refinement_uses_selected_edits_and_keeps_the_layout_until_confirmation()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts","title":"Alerts"},{"kind":"AlertsGauge","title":"Skipped"}]}""");
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Original");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Monitor incidents";
        await builder.AskAsync();
        Assert.Empty(builder.Request);
        Assert.Equal("Refine proposal", builder.AskText);
        builder.Drafts[0].Title = "Edited title";
        builder.Drafts[1].Included = false;
        builder.Request = "Only critical";
        reply.Json = """{"mode":"edit","changes":[{"kind":"Alerts","title":"Revised","warning":false}]}""";
        await builder.AskAsync();
        Assert.Contains("Monitor incidents", reply.Prompt);
        Assert.Contains("Only critical", reply.Prompt);
        Assert.Contains("Edited title", reply.Context);
        Assert.DoesNotContain("Skipped", reply.Context);
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);
        Assert.Equal("Revised", Assert.Single(builder.Drafts).Title);
        builder.ApplyCommand.Execute(null);
        Assert.Equal(2, harness.Layout.Widgets.Count);
    }

    [Theory]
    [InlineData("widget")]
    [InlineData("dashboard")]
    public async Task Unfinished_edits_can_be_refined_but_not_applied(string mode)
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Graph","deviceId":42,"graph":"traffic"}]}""");
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Original");
        harness.Vm.OpenBuilderCommand.Execute(mode);
        var builder = harness.Vm.Builder!;
        builder.Request = "Show traffic";
        await builder.AskAsync();
        builder.Selected!.DeviceId = "unknown switch";
        builder.ApplyCommand.Execute(null);
        Assert.NotNull(builder.Error);
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);

        builder.Request = "Find the right device";
        reply.Json = """{"mode":"edit","changes":[{"kind":"Graph","deviceId":17,"graph":"traffic"}]}""";
        await builder.AskAsync();
        Assert.Null(builder.Error);
        Assert.Contains("unknown switch", reply.Context);
        Assert.Equal("17", Assert.Single(builder.Drafts).DeviceId);
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);
    }

    [Theory]
    [InlineData("""{"mode":"edit","changes":[],"explanation":"Withdrawn"}""", "Withdrawn")]
    [InlineData("""{"mode":"edit","changes":[{"library":0}]}""", "These widgets are already on this dashboard.")]
    public async Task Refinement_without_changes_clears_the_previous_proposal(string revision, string explanation)
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"}]}""");
        using var harness = new Harness(reply);
        var original = new CustomWidgetDefinition("devices", "table", "status", "any", "", "", "", "", 10).Create("Original");
        harness.Vm.Library.Save([original]);
        harness.Layout.AddWidget(original.WidgetType, original.Title).Extra = original.Extra;
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Add alerts";
        await builder.AskAsync();
        Assert.True(builder.ApplyCommand.CanExecute(null));

        reply.Json = revision;
        builder.Request = "Keep only the original";
        await builder.AskAsync();
        Assert.Equal(explanation, builder.Explanation);
        Assert.Empty(builder.Drafts);
        Assert.Null(builder.Selected);
        Assert.Null(builder.Sample);
        Assert.False(builder.ApplyCommand.CanExecute(null));
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);
        builder.Request = "New goal";
        await builder.AskAsync();
        Assert.Equal("New goal", reply.Prompt);
    }

    [Fact]
    public async Task Stopping_refinement_keeps_edits_and_ignores_late_replies()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"}]}""");
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Original");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Show alerts";
        await builder.AskAsync();
        builder.Selected!.Title = "My changes";
        builder.Request = "Filter these";
        reply.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = builder.AskAsync();
        Assert.True(builder.Busy);
        Assert.False(harness.Vm.IsGenerating);
        Assert.True(harness.Vm.ShowBuilderPanel);
        Assert.Equal("Stop request", builder.CloseText);
        builder.CloseCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        reply.Pending.SetResult(reply.Json);
        Assert.Same(builder, harness.Vm.Builder);
        Assert.False(builder.Busy);
        Assert.True(harness.Vm.ShowBuilderPanel);
        Assert.False(harness.Vm.IsGenerating);
        Assert.Equal("My changes", builder.Selected.Title);
        Assert.Equal("Filter these", builder.Request);
        Assert.Equal("Original", Assert.Single(harness.Layout.Widgets).Title);
    }

    [Fact]
    public async Task First_generation_never_overwrites_widgets_added_while_waiting()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"}]}""") { Pending = new() };
        using var harness = new Harness(reply);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Show alerts";
        var pending = builder.AskAsync();
        harness.Layout.AddWidget("DeviceStatus", "Added meanwhile");
        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.NotNull(builder.Error);
        Assert.Equal("Added meanwhile", Assert.Single(harness.Layout.Widgets).Title);
    }

    [Fact]
    public async Task First_generation_takes_the_whole_canvas_then_announces_the_result()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"},{"kind":"DeviceStatus"}]}""") { Pending = new() };
        using var harness = new Harness(reply);
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Show the fleet";
        var pending = builder.AskAsync();
        Assert.True(harness.Vm.IsGenerating);
        Assert.False(harness.Vm.ShowBuilderDialog);
        Assert.False(harness.Vm.ShowBuilderPanel);
        Assert.Empty(builder.Slots);
        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.False(harness.Vm.IsGenerating);
        Assert.False(harness.Vm.IsBuilderOpen);
        Assert.Equal(2, harness.Layout.Widgets.Count);
        Assert.Contains("Added 2 widgets", harness.Vm.GenerationAnnouncement);
        Assert.Contains("Undo", harness.Vm.GenerationAnnouncement);
    }

    [Fact]
    public async Task Proposal_preview_outlines_additions_labels_removals_and_saves_exactly_what_it_showed()
    {
        var reply = new Reply("""
            {"mode":"edit","changes":[{"target":0,"remove":true},{"target":1,"kind":"Alerts","title":"Critical alerts","width":20,"height":10},{"kind":"AlertsGauge","title":"Totals"}]}
            """);
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Retired");
        harness.Layout.AddWidget("Alerts", "Original");
        var before = harness.Layout.Snapshot();
        harness.Vm.IsEditMode = true;
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Focus on incidents";
        await builder.AskAsync();

        Assert.True(harness.Vm.ShowBuilderPanel);
        Assert.True(harness.Vm.LocksDashboard);
        var removal = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Remove);
        Assert.Equal("Will be removed", removal.Label);
        Assert.Equal((before[0].Column, before[0].Row), (removal.Column, removal.Row));
        var replacement = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Replace);
        Assert.StartsWith("Replaces Original", replacement.Label);
        Assert.Contains("resized", replacement.Label);
        Assert.Equal((20, 10), (replacement.ColumnSpan, replacement.RowSpan));
        var addition = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Add);
        Assert.Equal("Totals", addition.Title);
        Assert.All(builder.Slots, slot => Assert.False(slot.Animate));
        Assert.Equal(before.Select(widget => widget.Title), harness.Layout.Widgets.Select(widget => widget.Title));

        reply.Pending = new();
        builder.Request = "Keep it compact";
        var refining = builder.AskAsync();
        Assert.False(harness.Vm.IsGenerating);
        Assert.True(replacement.Animate);
        Assert.False(addition.Animate);
        Assert.False(removal.Animate);
        builder.CloseCommand.Execute(null);
        await refining;
        Assert.Same(builder, harness.Vm.Builder);
        Assert.False(replacement.Animate);

        builder.Drafts[2].Included = false;
        Assert.DoesNotContain(builder.Slots, slot => slot.Kind == ProposalSlotKind.Add);
        var expected = (replacement.Column, replacement.Row, replacement.ColumnSpan, replacement.RowSpan);
        builder.ApplyCommand.Execute(null);
        var applied = Assert.Single(harness.Layout.Widgets);
        Assert.Equal("Critical alerts", applied.Title);
        Assert.Equal(expected, (applied.Column, applied.Row, applied.ColumnSpan, applied.RowSpan));
    }

    [Fact]
    public async Task A_widget_that_grows_keeps_its_place_and_moves_only_what_is_in_the_way()
    {
        using var harness = new Harness(new Reply("""
            {"mode":"edit","changes":[{"target":0,"kind":"Alerts","title":"Wider alerts","width":30,"height":8},{"kind":"AlertsGauge","title":"Totals","width":12,"height":8}]}
            """));
        harness.Layout.AddWidget("Alerts", "Alerts");
        harness.Layout.AddWidget("DeviceStatus", "Beside");
        var before = harness.Layout.Snapshot();
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Wider alerts";
        await builder.AskAsync();
        var replacement = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Replace);
        Assert.Equal("Replaces Alerts, resized", replacement.Label);
        Assert.Equal((before[0].Column, before[0].Row), (replacement.Column, replacement.Row));

        // The neighbour it now covers moves straight down, and says so; the addition goes below both (#768).
        var moved = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Move);
        Assert.Equal("Beside moves here", moved.Label);
        Assert.Equal(before[1].Column, moved.Column);
        Assert.Equal(replacement.Row + replacement.RowSpan, moved.Row);
        var addition = Assert.Single(builder.Slots, slot => slot.Kind == ProposalSlotKind.Add);
        Assert.True(builder.Slots.IndexOf(moved) < builder.Slots.IndexOf(addition));
        Assert.Equal(before.Select(widget => widget.Title), harness.Layout.Widgets.Select(widget => widget.Title));

        builder.ApplyCommand.Execute(null);
        var beside = harness.Layout.Widgets.Single(widget => widget.Title == "Beside");
        Assert.Equal((moved.Column, moved.Row, before[1].ColumnSpan, before[1].RowSpan), (beside.Column, beside.Row, beside.ColumnSpan, beside.RowSpan));
        harness.Vm.UndoCommand.Execute(null);
        Assert.Equal(before.Select(widget => (widget.Title, widget.Column, widget.Row)), harness.Layout.Widgets.Select(widget => (widget.Title, widget.Column, widget.Row)));
    }

    [Fact]
    public async Task A_single_widget_is_built_inline_while_the_dashboard_stays_usable()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"Alert totals","width":12,"height":6}]}""") { Pending = new() };
        using var harness = new Harness(reply);
        harness.Layout.AddWidget("DeviceStatus", "Fleet");
        harness.Vm.IsEditMode = true;
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        Assert.True(harness.Vm.ShowBuilderPanel);
        Assert.False(harness.Vm.LocksDashboard);
        builder.Request = "Alert totals";
        var pending = builder.AskAsync();

        Assert.False(harness.Vm.IsGenerating);
        Assert.True(harness.Vm.ShowBuilderPanel);
        var slot = Assert.Single(builder.Slots);
        Assert.Equal(ProposalSlotKind.Add, slot.Kind);
        Assert.True(slot.Animate);
        Assert.Equal((DashboardWidget.DefaultColumnSpan, DashboardWidget.DefaultRowSpan), (slot.ColumnSpan, slot.RowSpan));
        var occupied = harness.Layout.AddWidget("Alerts", "Added meanwhile");
        Assert.False(DashboardGrid.Overlaps(GridItem.From(occupied), new GridItem("slot", slot.Column, slot.Row, slot.ColumnSpan, slot.RowSpan)));

        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.Null(builder.Error);
        Assert.Same(slot, Assert.Single(builder.Slots));
        Assert.False(slot.Animate);
        Assert.True(slot.ShowsSample);
        Assert.Equal((12, 6), (slot.ColumnSpan, slot.RowSpan));
        Assert.False(builder.ShowBuilderPreview);
        Assert.Equal(new[] { "Fleet", "Added meanwhile" }, harness.Layout.Widgets.Select(widget => widget.Title));

        var expected = (slot.Column, slot.Row);
        builder.ApplyCommand.Execute(null);
        Assert.False(harness.Vm.IsBuilderOpen);
        var added = harness.Layout.Widgets.Single(widget => widget.Title == "Alert totals");
        Assert.Equal(expected, (added.Column, added.Row));
        Assert.Equal("Alert totals is on the dashboard.", harness.Vm.GenerationAnnouncement);
    }

    [Fact]
    public async Task A_widget_without_room_on_screen_keeps_its_preview_in_the_builder()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","changes":[{"kind":"AlertsGauge","title":"Totals"}]}"""));
        harness.Layout.AddWidget("DeviceStatus", "Fleet");
        var widgets = harness.Layout.Snapshot();
        (widgets[0].Column, widgets[0].Row, widgets[0].ColumnSpan, widgets[0].RowSpan) = (0, 0, 30, 8);
        harness.Layout.Restore(widgets);
        harness.Vm.UpdateCanvasCapacity(30, 8);
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        builder.Request = "Alert totals";
        await builder.AskAsync();
        Assert.False(builder.PlacementFits);
        Assert.Empty(builder.Slots);
        Assert.True(builder.ShowBuilderPreview);
        Assert.Contains("isn't room on screen", builder.Status);
        builder.ApplyCommand.Execute(null);
        Assert.Equal((0, 0, 30, 8), (harness.Layout.Widgets[0].Column, harness.Layout.Widgets[0].Row, harness.Layout.Widgets[0].ColumnSpan, harness.Layout.Widgets[0].RowSpan));
        Assert.True(harness.Layout.Widgets[1].Row >= 8);
    }

    [Fact]
    public async Task A_reply_to_an_older_draft_never_overwrites_edits_made_while_waiting()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts","title":"First"}]}""");
        using var harness = new Harness(reply);
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        builder.Request = "Alerts";
        await builder.AskAsync();
        reply.Json = """{"mode":"edit","changes":[{"kind":"Alerts","title":"From Intelligence"}]}""";
        reply.Pending = new();
        builder.Request = "Only critical";
        var pending = builder.AskAsync();
        builder.Selected!.Title = "Mine";
        builder.Request = "And acknowledged too";
        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.Contains("set aside", builder.Error);
        Assert.Equal("Mine", Assert.Single(builder.Drafts).Title);
        Assert.Equal("And acknowledged too", builder.Request);
        Assert.Empty(harness.Layout.Widgets);
    }

    [Fact]
    public async Task Switching_dashboards_stops_an_inline_request_and_leaves_nothing_behind()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Alerts"}]}""") { Pending = new() };
        using var harness = new Harness(reply);
        var other = harness.Layout.CreateDashboard("Other");
        harness.Vm.ShowDashboard(harness.Settings.Dashboards[0].Id);
        harness.Vm.OpenBuilderCommand.Execute("widget");
        var builder = harness.Vm.Builder!;
        builder.Request = "Alerts";
        var pending = builder.AskAsync();
        harness.Vm.ShowDashboard(other.Id);
        Assert.Null(harness.Vm.Builder);
        Assert.Empty(builder.Slots);
        reply.Pending.SetResult(reply.Json);
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.All(harness.Layout.Dashboards, dashboard => Assert.Empty(dashboard.Widgets));
    }

    [Fact]
    public async Task Replacing_a_widget_animates_only_its_slot_and_discard_keeps_the_original()
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Custom","title":"Down devices","custom":{"source":"devices","visual":"stat","field":"status","operator":"equals","value":"Down","devices":"","group":"","location":"","limit":10}}]}""")
        { Pending = new() };
        using var harness = new Harness(reply, Proxy<IDeviceGroupMembershipService>((method, _) => method.ReturnType == typeof(IReadOnlyList<string>) ? Array.Empty<string>() : null));
        harness.Layout.AddWidget("Alerts", "Unrelated");
        var widgets = harness.Layout.Snapshot();
        var original = new CustomWidgetDefinition("devices", "table", "status", "any", "", "", "", "", 10).Create("Devices");
        (original.Column, original.Row, original.ColumnSpan, original.RowSpan) = (0, widgets[0].Row + widgets[0].RowSpan, 14, 8);
        harness.Layout.Restore([.. widgets, original]);
        var target = harness.Layout.Widgets[1];
        harness.Vm.SetUp(harness.Vm.Widgets.Single(widget => widget.Id == target.Id));
        var builder = harness.Vm.Builder!;
        Assert.True(builder.CanSwitch);
        Assert.False(builder.CanAsk);
        Assert.Equal("Devices", builder.Selected!.Title);
        Assert.False(harness.Vm.LocksDashboard);
        builder.DescribeCommand.Execute(null);
        Assert.Equal("Refine widget", builder.AskText);
        builder.Request = "Only down devices";
        var pending = builder.AskAsync();
        var slot = Assert.Single(builder.Slots);
        Assert.Equal(ProposalSlotKind.Replace, slot.Kind);
        Assert.True(slot.Animate);
        Assert.Equal((target.Column, target.Row), (slot.Column, slot.Row));
        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.Null(builder.Error);
        Assert.Equal("Apply changes", builder.ConfirmText);
        Assert.Equal("Replaces Devices", slot.Label);
        Assert.Equal("Discard", builder.CloseText);
        builder.CloseCommand.Execute(null);
        Assert.Equal(new[] { "Unrelated", "Devices" }, harness.Layout.Widgets.Select(widget => widget.Title));
        Assert.Equal("table", CustomWidgetDefinition.Read(harness.Layout.Widgets[1])!.Visual);
        Assert.Empty(harness.Vm.Library.Load());
    }

    [Fact]
    public void Set_up_is_disabled_with_a_reason_while_the_builder_is_open()
    {
        using var harness = new Harness(new Reply("""{"mode":"edit","changes":[]}"""));
        harness.Layout.AddWidget("Alerts", "Alerts");
        harness.Layout.AddWidget(DashboardWidgetTypes.EventLog, "Events");
        var alerts = harness.Vm.Widgets.Single(widget => widget.Title == "Alerts");
        var events = harness.Vm.Widgets.OfType<LogFeedWidgetViewModel>().Single();
        var changed = 0;
        alerts.SetUpCommand.CanExecuteChanged += (_, _) => changed++;
        Assert.True(alerts.SetUpCommand.CanExecute(null));
        Assert.Null(alerts.SetUpUnavailableReason);

        harness.Vm.OpenBuilderCommand.Execute("widget");
        Assert.Equal(1, changed);
        Assert.False(alerts.SetUpCommand.CanExecute(null));
        Assert.False(events.ChooseSpotlightCommand.CanExecute(null));
        Assert.False(harness.Vm.ToastSetUpCommand.CanExecute(null));
        Assert.Contains("discard the widget you're building", alerts.SetUpUnavailableReason);
        Assert.Equal(alerts.SetUpUnavailableReason, events.SpotlightToolTip);

        harness.Vm.Builder!.CloseCommand.Execute(null);
        Assert.Equal(2, changed);
        Assert.True(alerts.SetUpCommand.CanExecute(null));
        Assert.True(events.ChooseSpotlightCommand.CanExecute(null));
        Assert.True(harness.Vm.ToastSetUpCommand.CanExecute(null));
        Assert.Null(alerts.SetUpUnavailableReason);
        Assert.NotEqual(alerts.SetUpUnavailableReason, events.SpotlightToolTip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_the_widget_being_replaced_voids_apply_and_says_how_to_recover(bool duringRequest)
    {
        var reply = new Reply("""{"mode":"edit","changes":[{"kind":"Custom","title":"Down devices","custom":{"source":"devices","visual":"stat","field":"status","operator":"equals","value":"Down","devices":"","group":"","location":"","limit":10}}]}""")
        { Pending = new() };
        using var harness = new Harness(reply, Proxy<IDeviceGroupMembershipService>((method, _) => method.ReturnType == typeof(IReadOnlyList<string>) ? Array.Empty<string>() : null));
        harness.Layout.AddWidget("Alerts", "Unrelated");
        var widgets = harness.Layout.Snapshot();
        var original = new CustomWidgetDefinition("devices", "table", "status", "any", "", "", "", "", 10).Create("Devices");
        (original.Column, original.Row, original.ColumnSpan, original.RowSpan) = (0, widgets[0].Row + widgets[0].RowSpan, 14, 8);
        harness.Layout.Restore([.. widgets, original]);
        var target = harness.Layout.Widgets[1];
        harness.Vm.SetUp(harness.Vm.Widgets.Single(widget => widget.Id == target.Id));
        var builder = harness.Vm.Builder!;
        builder.DescribeCommand.Execute(null);
        builder.Request = "Only down devices";
        var pending = builder.AskAsync();
        if (!duringRequest)
        {
            reply.Pending.SetResult(reply.Json);
            await pending;
            Assert.Null(builder.Error);
            Assert.True(builder.ApplyCommand.CanExecute(null));
        }

        harness.Layout.RemoveWidget(target.Id);
        if (duringRequest)
        {
            reply.Pending.SetResult(reply.Json);
            await pending;
        }

        Assert.Contains("was removed from the dashboard", builder.Error);
        Assert.Contains("Discard", builder.Error);
        Assert.False(builder.ApplyCommand.CanExecute(null));
        Assert.Empty(builder.Slots);
        builder.ApplyCommand.Execute(null);
        Assert.Equal("Unrelated", Assert.Single(harness.Layout.Widgets).Title);
        Assert.Empty(harness.Vm.Library.Load());
        builder.RefreshPreviewCommand.Execute(null);
        Assert.Contains("was removed from the dashboard", builder.Error);
        harness.Layout.Restore([.. widgets, original]);
        Assert.Null(builder.Error);
        Assert.True(builder.ApplyCommand.CanExecute(null));
        builder.CloseCommand.Execute(null);
        Assert.False(harness.Vm.IsBuilderOpen);
    }

    [Fact]
    public async Task The_builder_names_who_answers_as_it_changes_and_keeps_it_while_a_request_runs()
    {
        var reply = new Reply("""{"mode":"edit","changes":[]}""") { Pending = new() };
        using var harness = new Harness(reply);
        reply.SetFallback("Second answers instead.");
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        var raised = 0;
        builder.PropertyChanged += (_, change) => raised += change.PropertyName == nameof(builder.FallbackText) ? 1 : 0;
        Assert.Equal("Second answers instead.", builder.FallbackText);

        reply.SetFallback(null);
        Assert.Equal(1, raised);
        Assert.Null(builder.FallbackText);

        reply.SetFallback("Second answers instead.");
        builder.Request = "Show alerts";
        var pending = builder.AskAsync();
        reply.SetFallback(null);
        Assert.Equal("Second answers instead.", builder.FallbackText);

        reply.Pending.SetResult(reply.Json);
        await pending;
        Assert.Null(builder.FallbackText);
        builder.Dispose();
        raised = 0;
        reply.SetFallback("Second answers instead.");
        Assert.Equal(0, raised);
    }

    private sealed class Reply(string json) : IDashboardIntelligence
    {
        public TaskCompletionSource<string>? Pending { get; set; }
        public string Json { get; set; } = json;
        public string Prompt { get; private set; } = "";
        public string Context { get; private set; } = "";
        public string? FallbackText { get; private set; }
        public event EventHandler? FallbackChanged;
        public void SetFallback(string? text)
        {
            FallbackText = text;
            FallbackChanged?.Invoke(this, EventArgs.Empty);
        }
        public Task<string> AskAsync(string instructions, string request, string dashboardContext, CancellationToken cancellationToken)
        {
            Prompt = request;
            Context = dashboardContext;
            return Pending?.Task ?? Task.FromResult(Json);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switching_shows_readings_received_while_no_sensor_widget_was_visible(bool showAlerts)
    {
        using var harness = new Harness();
        var sensor = new Sensor { SensorId = 7, DeviceId = 1, SensorClass = "temperature", Current = 24.5 };
        var original = harness.Layout.Current.Id;
        var widget = harness.Layout.AddWidget(DashboardWidgetTypes.Sensors, "Temperatures");
        harness.Layout.AddSensor(widget.Id, sensor, "Switch");
        harness.Vm.ShowDashboard(harness.Layout.CreateDashboard("Other").Id);
        if (showAlerts) harness.Layout.AddWidget(DashboardWidgetTypes.Alerts, "Active alerts");

        harness.Vm.ApplyPollResult(new SensorPollResult { Succeeded = true, CompletedAt = DateTimeOffset.Now, Sensors = [sensor] });
        harness.Vm.ShowDashboard(original);

        var temperatures = Assert.IsType<SensorWidgetViewModel>(Assert.Single(harness.Vm.Widgets));
        Assert.Equal(sensor.SensorId, Assert.Single(temperatures.Sensors).SensorId);
    }

    [Fact]
    public void Showing_another_dashboard_swaps_the_widgets_and_starts_Undo_again()
    {
        using var harness = new Harness();
        harness.Layout.AddWidget(DashboardWidgetTypes.Alerts, "Active alerts");
        var wireless = harness.Layout.CreateDashboard("Wireless");

        harness.Vm.ShowDashboard(wireless.Id);

        Assert.Empty(harness.Vm.Widgets);
        Assert.Equal("Wireless", harness.Vm.DashboardName);
        Assert.False(harness.Vm.UndoCommand.CanExecute(null));

        harness.Vm.ShowDashboard(harness.Settings.Dashboards[0].Id);

        Assert.Equal("Active alerts", Assert.Single(harness.Vm.Widgets).Title);
        Assert.False(harness.Vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void The_switcher_lists_every_dashboard_marking_the_shown_one_and_the_default()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Optics");

        harness.Vm.ShowDashboard(second.Id);

        Assert.Equal(new[] { "Dashboard", "Optics" }, harness.Vm.DashboardChoices.Select(c => c.Name));
        Assert.True(harness.Vm.DashboardChoices[1].IsCurrent);
        Assert.True(harness.Vm.DashboardChoices[0].IsDefault);
        Assert.Equal("Optics, shown", harness.Vm.DashboardChoices[1].AutomationName);
    }

    [Fact]
    public void Switching_is_ignored_while_editing()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Second");
        harness.Vm.IsEditMode = true;

        harness.Vm.ShowDashboard(second.Id);

        Assert.Equal("Dashboard", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_new_dashboard_opens_with_its_name_ready_to_type()
    {
        using var harness = new Harness();

        harness.Vm.NewDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "Core switches";
        harness.Vm.FinishRenamingDashboard(keep: true);

        Assert.Equal("Core switches", harness.Vm.DashboardName);
        Assert.Equal(2, harness.Vm.DashboardChoices.Count);
        Assert.False(harness.Vm.IsRenamingDashboard);
    }

    [Fact]
    public void Escape_leaves_the_name_as_it_was()
    {
        using var harness = new Harness();

        harness.Vm.RenameDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "Typo";
        harness.Vm.FinishRenamingDashboard(keep: false);

        Assert.Equal("Dashboard", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_cleared_name_keeps_the_old_one()
    {
        using var harness = new Harness();
        harness.Layout.RenameDashboard(harness.Layout.Current.Id, "Core switches");

        harness.Vm.RenameDashboardCommand.Execute(null);
        harness.Vm.DashboardNameDraft = "   ";
        harness.Vm.FinishRenamingDashboard(keep: true);

        Assert.Equal("Core switches", harness.Vm.DashboardName);
    }

    [Fact]
    public void A_duplicate_opens_with_its_name_ready_to_type()
    {
        using var harness = new Harness();

        harness.Vm.DuplicateDashboardCommand.Execute(null);

        Assert.Equal("Dashboard (copy)", harness.Vm.DashboardName);
        Assert.True(harness.Vm.IsRenamingDashboard);
    }

    [Fact]
    public void Deleting_the_start_dashboard_says_which_opens_instead()
    {
        using var harness = new Harness();
        harness.Layout.CreateDashboard("Wireless");
        harness.ConfirmAnswer = false;

        harness.Vm.DeleteDashboardCommand.Execute(null);

        Assert.Contains("\"Wireless\" will open at start instead.", harness.LastConfirmMessage);
    }

    [Fact]
    public void Only_the_first_dashboard_ever_shows_the_welcome()
    {
        using var harness = new Harness();
        Assert.True(harness.Vm.ShowWelcome);

        harness.Vm.NewDashboardCommand.Execute(null);

        Assert.False(harness.Vm.ShowWelcome);
    }

    [Fact]
    public void Delete_asks_first_and_is_not_offered_for_the_last_dashboard()
    {
        using var harness = new Harness();
        Assert.False(harness.Vm.DeleteDashboardCommand.CanExecute(null));

        harness.Vm.NewDashboardCommand.Execute(null);
        harness.Vm.FinishRenamingDashboard(keep: false);
        Assert.True(harness.Vm.DeleteDashboardCommand.CanExecute(null));

        harness.ConfirmAnswer = false;
        harness.Vm.DeleteDashboardCommand.Execute(null);
        Assert.Equal(2, harness.Layout.Dashboards.Count);

        harness.ConfirmAnswer = true;
        harness.Vm.DeleteDashboardCommand.Execute(null);
        Assert.Single(harness.Layout.Dashboards);
        Assert.Equal("Dashboard", harness.Vm.DashboardName);
        Assert.Contains("Delete \"Dashboard 2\"?", harness.LastConfirmMessage);
    }

    [Fact]
    public void Open_at_start_and_moving_follow_the_shown_dashboard()
    {
        using var harness = new Harness();
        var second = harness.Layout.CreateDashboard("Second");
        harness.Vm.ShowDashboard(second.Id);

        Assert.False(harness.Vm.IsDefaultDashboard);
        Assert.True(harness.Vm.MoveDashboardUpCommand.CanExecute(null));
        Assert.False(harness.Vm.MoveDashboardDownCommand.CanExecute(null));

        harness.Vm.SetDefaultDashboardCommand.Execute(null);
        harness.Vm.MoveDashboardUpCommand.Execute(null);

        Assert.True(harness.Vm.IsDefaultDashboard);
        Assert.Equal(new[] { "Second", "Dashboard" }, harness.Vm.DashboardChoices.Select(c => c.Name));
    }

    /// <summary>The Dashboard tab against the real layout service and an in-memory settings object, signed in.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly AlertMonitor _alertMonitor;
        private readonly DeviceMonitor _deviceMonitor;
        private readonly SensorMonitor _sensorMonitor;

        private readonly string _library = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        private readonly string _sharingFile;
        private readonly bool _ownsSharingFile;

        public Harness(IDashboardIntelligence? intelligence = null, IDeviceGroupMembershipService? groups = null, ILibreNmsClient? client = null,
            string? sharingFile = null, bool? sharingAllowed = true)
        {
            _ownsSharingFile = sharingFile is null;
            _sharingFile = sharingFile ?? Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            Settings.Normalise();
            Settings.IntelligenceEnabled = intelligence != null;
            if (intelligence != null) IntelligenceConsent.Accept(Settings);
            ConfirmAnswer = intelligence != null;
            var store = Proxy<ICheckedSettingsStore>((method, _) => method.Name switch
            {
                "get_Current" => Settings,
                "TrySave" => SaveSucceeds,
                _ => null,
            });
            var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
            var activity = Proxy<IAppActivity>((method, _) => method.Name == "get_IsInBackground" ? false : null);
            var cache = Proxy<IDeviceCache>((method, _) => method.Name switch { "get_All" => Array.Empty<Device>(), "get_IsLoaded" => false, _ => null });
            var windows = Proxy<IWindowService>((method, args) =>
            {
                if (method.Name != nameof(IWindowService.Confirm))
                {
                    return null;
                }

                LastConfirmMessage = (string?)args![1];
                return ConfirmAnswer;
            });
            var fleetPorts = Proxy<IFleetPorts>((_, _) => null);
            var graylog = Proxy<IGraylogApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
            var unimus = Proxy<IUnimusApi>((method, _) => method.Name == "get_IsConfigured" ? false : null);
            client ??= Proxy<ILibreNmsClient>((_, _) => null);
            var notifications = Proxy<INotificationStateStore>((_, _) => null);

            Layout = new DashboardLayoutService(store);
            _alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
            _deviceMonitor = new DeviceMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
            _sensorMonitor = new SensorMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
            Vm = new DashboardViewModel(_sensorMonitor, session, store, cache, windows, Layout, _alertMonitor, _deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance, intelligence: intelligence, groups: groups)
            {
                Library = new WidgetLibrary(_library),
                SharingPreference = new DashboardSharingPreference(_sharingFile, sharingAllowed),
            };
        }

        public AppSettings Settings { get; } = new();

        public DashboardLayoutService Layout { get; }

        public DashboardViewModel Vm { get; }

        public bool ConfirmAnswer { get; set; }
        public bool SaveSucceeds { get; set; } = true;

        public string? LastConfirmMessage { get; private set; }

        public void Dispose()
        {
            Vm.Dispose();
            if (File.Exists(_library)) File.Delete(_library);
            if (_ownsSharingFile && File.Exists(_sharingFile)) File.Delete(_sharingFile);
            _sensorMonitor.Dispose();
            _deviceMonitor.Dispose();
            _alertMonitor.Dispose();
        }
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }
}
