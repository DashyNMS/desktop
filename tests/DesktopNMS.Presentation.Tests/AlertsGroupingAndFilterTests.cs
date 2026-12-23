using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>
/// Unit tests for #671: rule-grouped alerts, draft-backed device-group filter
/// dropdown with Apply/Reset and count, and alert item display helpers.
/// </summary>
public sealed class AlertsGroupingAndFilterTests
{
    private static AlertItemViewModel MakeAlert(
        int id,
        int deviceId,
        int ruleId,
        string hostname,
        string ruleName,
        string severity = "critical",
        int stateValue = 1)
    {
        var alert = new Alert
        {
            Id = id,
            DeviceId = deviceId,
            RuleId = ruleId,
            Hostname = hostname,
            RuleName = ruleName,
            SeverityText = severity,
            StateValue = stateValue,
            Timestamp = DateTime.UtcNow.AddMinutes(-15),
        };
        return new AlertItemViewModel(alert, new AlertDisplayContext(false, null, DeviceNameStyle.Hostname, null));
    }

    [Fact]
    public void AlertFilterPopoverViewModel_keeps_changes_in_draft_until_apply()
    {
        var appliedCount = 0;
        var facet = new FilterFacet(() => { });
        facet.Apply(new[]
        {
            ("core", "Core switches", 5),
            ("edge", "Edge routers", 3),
            ("wan", "WAN", 2),
        });

        var dialog = new AlertFilterPopoverViewModel(facet, () => appliedCount++);
        dialog.Open();

        Assert.Equal("Apply", dialog.ApplyButtonText);
        Assert.False(dialog.ResetCommand.CanExecute(null));

        // Ticking two groups updates Apply(2) without mutating the live facet yet.
        dialog.Group.Options.Single(o => o.Key == "core").IsChecked = true;
        dialog.Group.Options.Single(o => o.Key == "wan").IsChecked = true;

        Assert.Equal("Apply (2)", dialog.ApplyButtonText);
        Assert.True(dialog.ResetCommand.CanExecute(null));
        Assert.False(facet.HasActiveFilter);
        Assert.Equal(0, appliedCount);

        var appliedRaised = false;
        dialog.Applied += (_, _) => appliedRaised = true;
        dialog.ApplyCommand.Execute(null);

        Assert.True(appliedRaised);
        Assert.Equal(1, appliedCount);
        Assert.True(facet.HasActiveFilter);
        Assert.True(facet.Allows("core"));
        Assert.True(facet.Allows("wan"));
        Assert.False(facet.Allows("edge"));
    }

    [Fact]
    public void AlertFilterPopoverViewModel_reset_restores_every_group()
    {
        var appliedCount = 0;
        var facet = new FilterFacet(() => { });
        facet.Apply(new[]
        {
            ("core", "Core switches", 5),
            ("edge", "Edge routers", 3),
        });
        facet.IsolateOne("core", notify: false);

        var dialog = new AlertFilterPopoverViewModel(facet, () => appliedCount++);
        dialog.Open();

        Assert.Equal("Apply (1)", dialog.ApplyButtonText);
        Assert.True(dialog.ResetCommand.CanExecute(null));

        dialog.ResetCommand.Execute(null);

        Assert.Equal(1, appliedCount);
        Assert.False(facet.HasActiveFilter);
        Assert.True(facet.Allows("core"));
        Assert.True(facet.Allows("edge"));
    }

    [Fact]
    public async Task AlertRuleGroupViewModel_tracks_tri_state_selection_summary_and_actions()
    {
        var a1 = MakeAlert(1, 10, 100, "access-sw-14.example.net", "Device offline", "critical", 1);
        var a2 = MakeAlert(2, 11, 100, "access-sw-15.example.net", "Device offline", "warning", 2);

        var expandedEvents = new List<(int RuleId, bool Expanded)>();
        var filteredRuleId = 0;
        var acknowledgedRuleId = 0;

        var group = new AlertRuleGroupViewModel(
            ruleId: 100,
            ruleName: "Device offline",
            alerts: new[] { a1, a2 },
            isExpanded: false,
            onExpandedChanged: (id, exp) => expandedEvents.Add((id, exp)),
            onToggleSelectAll: g =>
            {
                var select = !g.Alerts.All(a => a.IsSelected);
                foreach (var item in g.Alerts)
                {
                    item.IsSelected = select;
                }

                g.RefreshState();
            },
            onFilterByRule: g => filteredRuleId = g.RuleId,
            onAcknowledgeRule: g =>
            {
                acknowledgedRuleId = g.RuleId;
                return Task.CompletedTask;
            },
            canExecuteActions: () => true);

        Assert.Equal(AlertSeverity.Critical, group.Severity);
        Assert.True(group.IsCritical);
        Assert.Equal("2", group.CountText);
        Assert.Equal("1 active · 1 acknowledged", group.SummaryText);
        Assert.Equal("Acknowledge", group.AcknowledgeButtonLabel);
        Assert.Equal("Acknowledge 1 active alert for Device offline", group.AcknowledgeAccessibleName);
        Assert.Equal(false, group.IsAllSelected);

        // Selecting one alert makes the group checkbox indeterminate.
        a1.IsSelected = true;
        group.RefreshState();
        Assert.Null(group.IsAllSelected);

        // Toggling select-all selects the remaining alert.
        group.ToggleSelectAllCommand.Execute(null);
        Assert.Equal(true, group.IsAllSelected);
        Assert.True(a2.IsSelected);

        // Expanding notifies the host so expanded state persists across refreshes.
        group.ToggleExpandedCommand.Execute(null);
        Assert.True(group.IsExpanded);
        Assert.Single(expandedEvents);
        Assert.Equal((100, true), expandedEvents[0]);

        group.FilterByRuleCommand.Execute(null);
        Assert.Equal(100, filteredRuleId);

        group.AcknowledgeRuleCommand.Execute(null);
        await Task.Delay(10);
        Assert.Equal(100, acknowledgedRuleId);
    }

    [Fact]
    public void AlertItemViewModel_exposes_device_tooltip_and_accessible_selection_name()
    {
        var alert = MakeAlert(42, 7, 9, "very-long-access-switch-04.prod.example.net", "Device offline");

        Assert.Equal("very-long-access-switch-04.prod.example.net", alert.DeviceTooltip);
        Assert.Equal("Select Device offline on very-long-access-switch-04.prod.example.net", alert.SelectionAccessibleName);
        Assert.True(alert.IsCritical);
        Assert.False(alert.IsWarning);
    }
}
