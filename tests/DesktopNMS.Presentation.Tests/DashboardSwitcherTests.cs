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
public sealed class DashboardSwitcherTests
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
    public async Task Dashboard_sharing_needs_permission_for_each_builder_session()
    {
        var reply = new Reply("""{"mode":"edit","changes":[]}""");
        using var harness = new Harness(reply) { ConfirmAnswer = false };
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        var builder = harness.Vm.Builder!;
        builder.Request = "Review the layout";
        await builder.AskAsync();
        Assert.Contains("saved widget definitions", harness.LastConfirmMessage);
        Assert.Empty(reply.Prompt);
        harness.ConfirmAnswer = true;
        await builder.AskAsync();
        Assert.Equal("Review the layout", reply.Prompt);
        builder.CloseCommand.Execute(null);
        harness.ConfirmAnswer = false;
        harness.Vm.OpenBuilderCommand.Execute("dashboard");
        harness.Vm.Builder!.Request = "Another review";
        await harness.Vm.Builder.AskAsync();
        Assert.Equal("Review the layout", reply.Prompt);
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
        Assert.Contains("The busiest ports in the fleet", reply.Context);
        var widgets = harness.Layout.Widgets;
        Assert.Equal(new[] { "Custom", "Custom", "Alerts", "TopInterfaces" }, widgets.Select(widget => widget.WidgetType));
        Assert.All(widgets, widget =>
        {
            Assert.InRange(widget.ColumnSpan, 6, columns - widget.Column);
            Assert.InRange(widget.RowSpan, 4, rows - widget.Row);
        });
        Assert.Equal(rows * columns, widgets.Sum(widget => widget.ColumnSpan * widget.RowSpan));
        Assert.False(vm.ShowAddSpace);
        vm.UpdateCanvasCapacity(18, 10);
        vm.FitToCanvasCommand.Execute(null);
        Assert.All(harness.Layout.Widgets, widget => Assert.True(widget.Row + widget.RowSpan <= 10 && widget.Column + widget.ColumnSpan <= 18));
        vm.UndoCommand.Execute(null);
        Assert.Equal(rows, harness.Layout.Widgets.Max(widget => widget.Row + widget.RowSpan));
    }

    [Fact]
    public async Task First_generation_fills_rows_by_content_and_undo_restores_the_blank_dashboard()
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
        Assert.Equal(30, widgets[0].ColumnSpan);
        Assert.True(widgets[0].RowSpan > widgets[1].RowSpan);
        Assert.Equal(widgets[0].RowSpan, widgets[1].Row);
        Assert.Equal(widgets[1].Row, widgets[2].Row);
        Assert.Equal(20, widgets[1].ColumnSpan);
        Assert.Equal(20, widgets[2].Column);
        Assert.Equal(10, widgets[2].ColumnSpan);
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
        Assert.True(harness.Vm.IsGenerating);
        Assert.False(harness.Vm.ShowBuilderDialog);
        builder.CloseCommand.Execute(null);
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        reply.Pending.SetResult(reply.Json);
        Assert.Same(builder, harness.Vm.Builder);
        Assert.False(builder.Busy);
        Assert.True(harness.Vm.ShowBuilderDialog);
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

    private sealed class Reply(string json) : IDashboardIntelligence
    {
        public TaskCompletionSource<string>? Pending { get; set; }
        public string Json { get; set; } = json;
        public string Prompt { get; private set; } = "";
        public string Context { get; private set; } = "";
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

        public Harness(IDashboardIntelligence? intelligence = null)
        {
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
            var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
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
            var client = Proxy<ILibreNmsClient>((_, _) => null);
            var notifications = Proxy<INotificationStateStore>((_, _) => null);

            Layout = new DashboardLayoutService(store);
            _alertMonitor = new AlertMonitor(client, session, store, notifications, cache, NullLogger<AlertMonitor>.Instance);
            _deviceMonitor = new DeviceMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<DeviceMonitor>.Instance);
            _sensorMonitor = new SensorMonitor(client, session, store, cache, _alertMonitor, activity, NullLogger<SensorMonitor>.Instance);
            Vm = new DashboardViewModel(_sensorMonitor, session, store, cache, windows, Layout, _alertMonitor, _deviceMonitor, client, fleetPorts, graylog, unimus, NullLogger<DashboardViewModel>.Instance, intelligence: intelligence)
            {
                Library = new WidgetLibrary(_library),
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
            File.Delete(_library);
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
