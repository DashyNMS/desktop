using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Which changes to the alert list count as news to animate (#832), and how an acknowledgement is shown (#833).</summary>
public sealed class AlertChangeTests
{
    private static AlertListTestHost Loaded(params Alert[] alerts)
    {
        var host = new AlertListTestHost();
        host.Server.AddRange(alerts);
        host.Poll();
        return host;
    }

    private static List<ListChange> Watch(ListMotion motion)
    {
        var seen = new List<ListChange>();
        motion.Changed += seen.Add;
        return seen;
    }

    [Fact]
    public void The_first_load_is_not_news_and_later_arrivals_and_clearances_are()
    {
        using var host = new AlertListTestHost();
        var seen = Watch(host.Main.AlertMotion);
        host.Server.AddRange([AlertListTestHost.Alert(2), AlertListTestHost.Alert(3)]);
        host.Poll();
        Assert.Empty(seen);

        host.Server.Add(AlertListTestHost.Alert(1, "warning"));
        host.Poll();
        var arrived = Assert.Single(seen);
        Assert.Equal(host.Row(1), Assert.Single(arrived.Added));
        Assert.Equal(MotionTone.Warning, arrived.Tints[host.Row(1)]);
        Assert.Empty(arrived.Removed);
        Assert.Empty(arrived.Moved);

        var cleared = host.Row(2);
        host.Server.RemoveAll(a => a.Id == 2);
        host.Poll();
        Assert.Equal(cleared, Assert.Single(seen[1].Removed));
        Assert.Empty(seen[1].Tints);
    }

    [Fact]
    public void A_poll_that_changes_nothing_says_nothing()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2));
        var seen = Watch(host.Main.AlertMotion);
        var resets = 0;
        host.Main.AlertsView.CollectionChanged += (_, _) => resets++;

        host.Poll();

        Assert.Empty(seen);
        Assert.Equal(0, resets);
    }

    [Fact]
    public void Searching_and_filtering_are_not_news()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2, "warning"));
        var seen = Watch(host.Main.AlertMotion);
        var grouped = Watch(host.Main.RuleGroupMotion);

        host.Main.SearchText = "switch-001";
        host.Main.SearchText = string.Empty;
        host.Main.ShowWarning = false;
        host.Main.ShowWarning = true;

        Assert.Empty(seen);
        Assert.Empty(grouped);
    }

    [Fact]
    public void One_alert_going_to_the_top_is_one_move()
    {
        var items = Enumerable.Range(0, 6).Select(i => new object()).ToList();
        var after = new List<object> { items[4], items[0], items[1], items[2], items[3], items[5] };

        Assert.Equal(items[4], Assert.Single(ListMotion.Moved(items, after)));
        Assert.Empty(ListMotion.Moved(items, items));
        Assert.Empty(ListMotion.Moved(items, items.Skip(2).Prepend(new object()).ToList()));
    }

    [Fact]
    public void Cards_stay_the_same_ones_and_a_new_alert_tints_the_card_it_is_hidden_in()
    {
        using var host = Loaded(AlertListTestHost.Alert(2), AlertListTestHost.Alert(3), AlertListTestHost.Alert(4, rule: 2));
        var seen = Watch(host.Main.RuleGroupMotion);
        var card = host.Main.AlertRuleGroups[0];
        Assert.False(card.IsExpanded);

        host.Server.Add(AlertListTestHost.Alert(1));
        host.Poll();
        Assert.Same(card, host.Main.AlertRuleGroups[0]);
        Assert.Equal("3", card.CountText);
        Assert.Equal(card, Assert.Single(seen[0].Tints).Key);
        Assert.Empty(seen[0].Added);

        card.IsExpanded = true;
        host.Server.Add(AlertListTestHost.Alert(9));
        host.Poll();
        Assert.Equal(host.Row(9), Assert.Single(seen[1].Tints).Key);
        Assert.Equal(host.Row(9), Assert.Single(seen[1].Added));
    }

    [Fact]
    public async Task An_acknowledgement_changes_the_rows_and_the_counts_together_and_the_next_poll_does_not_repeat_it()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2), AlertListTestHost.Alert(3, "warning"));
        host.Main.UpdateSelectedAlerts([host.Row(1), host.Row(3)]);
        var states = new List<(int Critical, int Warning, int Acknowledged)>();
        host.Main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.AcknowledgedCount))
            {
                states.Add((host.Main.CriticalCount, host.Main.WarningCount, host.Main.AcknowledgedCount));
            }
        };

        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);

        Assert.Equal((1, 0, 2), Assert.Single(states));
        var change = host.Row(1).StateChange;
        Assert.NotNull(change);
        Assert.Equal("Active", change.FromText);
        Assert.Equal(AlertState.Active, change.From);
        Assert.NotNull(host.Row(3).StateChange);
        Assert.Null(host.Row(2).StateChange);
        Assert.False(host.Row(1).IsUpdating);

        host.Poll();
        Assert.Same(change, host.Row(1).StateChange);
    }

    [Fact]
    public async Task Undo_plays_it_in_reverse()
    {
        using var host = Loaded(AlertListTestHost.Alert(1));
        host.Main.UpdateSelectedAlerts([host.Row(1)]);
        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);

        await AlertListTestHost.Run(host.Main.UndoAcknowledgeCommand);

        Assert.Equal(AlertState.Active, host.Row(1).State);
        Assert.Equal("Acknowledged", host.Row(1).StateChange!.FromText);
    }

    [Theory]
    [InlineData(null, 1, "Returned to active 2 faults")]
    [InlineData(2, 2, "1 fault")]
    public async Task Undo_of_several_faults_shows_every_one_that_went_back(int? readsBeforeFailing, int acknowledgedAfter, string said)
    {
        // Fault 1 was acknowledged already, so undo goes fault by fault through the other two.
        using var host = Loaded(AlertListTestHost.Fault(1, state: 2), AlertListTestHost.Fault(2), AlertListTestHost.Fault(3));
        var row = Assert.Single(host.Main.Alerts);
        host.Main.UpdateSelectedAlerts([row]);
        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);
        Assert.Equal(3, row.Group.AcknowledgedCount);

        host.ReadsLeft = readsBeforeFailing;
        await AlertListTestHost.Run(host.Main.UndoAcknowledgeCommand);

        Assert.Equal(acknowledgedAfter, row.Group.AcknowledgedCount);
        Assert.Contains(said, host.Main.ActionToastText);
        Assert.Equal(readsBeforeFailing is not null, host.Main.ActionToastIsError);
    }

    [Fact]
    public async Task The_buttons_for_the_selected_alert_follow_its_state_without_waiting_for_a_poll()
    {
        using var host = Loaded(AlertListTestHost.Alert(1));
        host.Main.UpdateSelectedAlerts([host.Row(1)]);
        var shown = new Dictionary<string, bool>();
        host.Main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ShowAcknowledgeAction) or nameof(MainViewModel.ShowUnacknowledgeAction)
                or nameof(MainViewModel.ShowAcknowledgeNoteInput) or nameof(MainViewModel.IsUnacknowledgePrimary))
            {
                shown[e.PropertyName] = (bool)typeof(MainViewModel).GetProperty(e.PropertyName)!.GetValue(host.Main)!;
            }
        };

        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);
        AssertShown(acknowledged: true);

        await AlertListTestHost.Run(host.Main.UnacknowledgeCommand);
        AssertShown(acknowledged: false);

        // The desktop notification's own button, which doesn't go through the selection.
        await host.Main.AcknowledgeAsync(host.Row(1).Identity);
        AssertShown(acknowledged: true);

        void AssertShown(bool acknowledged)
        {
            Assert.Equal(!acknowledged, shown[nameof(MainViewModel.ShowAcknowledgeAction)]);
            Assert.Equal(!acknowledged, shown[nameof(MainViewModel.ShowAcknowledgeNoteInput)]);
            Assert.Equal(acknowledged, shown[nameof(MainViewModel.ShowUnacknowledgeAction)]);
            Assert.Equal(acknowledged, shown[nameof(MainViewModel.IsUnacknowledgePrimary)]);
            shown.Clear();
        }
    }

    [Fact]
    public async Task A_refused_acknowledgement_never_looks_accepted()
    {
        using var host = Loaded(AlertListTestHost.Alert(1));
        host.RefusesWrites = true;
        host.Main.UpdateSelectedAlerts([host.Row(1)]);

        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);

        Assert.Equal(AlertState.Active, host.Row(1).State);
        Assert.Null(host.Row(1).StateChange);
        Assert.Equal(0, host.Main.AcknowledgedCount);
        Assert.True(host.Main.ActionToastIsError);
    }

    [Fact]
    public async Task A_poll_already_on_its_way_does_not_take_an_acknowledgement_back()
    {
        using var host = Loaded(AlertListTestHost.Alert(1));
        var before = host.Server.ToList();
        host.Main.UpdateSelectedAlerts([host.Row(1)]);
        host.StartPoll();
        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);
        var change = host.Row(1).StateChange;

        host.Poll(stale: before);
        Assert.Equal(AlertState.Acknowledged, host.Row(1).State);
        Assert.Same(change, host.Row(1).StateChange);

        // The one after it is the truth again: someone has unacknowledged it in LibreNMS.
        host.Set(1, 1);
        host.Poll();
        Assert.Equal(AlertState.Active, host.Row(1).State);
    }

    [Fact]
    public void One_acknowledged_elsewhere_shows_and_is_announced_the_same_way()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2));
        var said = new List<string>();
        host.Main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.StateAnnouncement) && host.Main.StateAnnouncement.Length > 0)
            {
                said.Add(host.Main.StateAnnouncement);
            }
        };

        host.Set(1, 2);
        host.Poll();
        host.Poll();

        Assert.Equal("Active", host.Row(1).StateChange!.FromText);
        Assert.Equal("switch-001.example.net · Rule 1: acknowledged", Assert.Single(said));
    }

    [Fact]
    public async Task With_acknowledged_ones_hidden_the_row_stays_long_enough_to_show_it()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2));
        host.Main.ShowAcknowledged = false;
        var row = host.Row(1);
        host.Main.UpdateSelectedAlerts([row]);

        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);
        host.Poll();
        Assert.Contains(row, host.Main.AlertsView);
        Assert.Contains(row, host.Main.AlertRuleGroups[0].Alerts);

        var seen = Watch(host.Main.AlertMotion);
        host.Main.EndLinger();
        Assert.DoesNotContain(row, host.Main.AlertsView);
        Assert.Equal(row, Assert.Single(Assert.Single(seen).Removed));
        Assert.Equal(1, host.Main.VisibleCount);
    }

    [Fact]
    public async Task Changing_a_filter_does_not_keep_a_row_it_hides()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2, "warning"));
        host.Main.ShowAcknowledged = false;
        host.Main.UpdateSelectedAlerts([host.Row(1)]);
        await AlertListTestHost.Run(host.Main.AcknowledgeCommand);

        host.Main.ShowWarning = false;

        Assert.Equal(0, host.Main.VisibleCount);
    }

    [Fact]
    public void The_rail_count_bumps_when_it_goes_up_and_only_then()
    {
        using var host = Loaded(AlertListTestHost.Alert(1), AlertListTestHost.Alert(2));
        Assert.Equal(0, host.Main.AlertBadgeBumps);

        host.Server.Add(AlertListTestHost.Alert(3));
        host.Poll();
        Assert.Equal(1, host.Main.AlertBadgeBumps);

        host.Server.RemoveAt(0);
        host.Poll();
        host.Poll();
        Assert.Equal(1, host.Main.AlertBadgeBumps);
    }

    [Fact]
    public void A_change_nobody_saw_start_is_missed_rather_than_saved_up()
    {
        var change = new Change("Up");
        Assert.False(change.IsMissed);
        Thread.Sleep(1050);
        Assert.True(change.IsMissed);

        // Two controls drawing the same frame move it on once, and a late frame by no more than a step.
        var seen = new Change("Up");
        seen.Advance(TimeSpan.FromSeconds(5));
        seen.Advance(TimeSpan.FromSeconds(5.016));
        seen.Advance(TimeSpan.FromSeconds(5.016));
        Assert.Equal(16, seen.Elapsed.TotalMilliseconds, 3);
        Assert.Equal(50, seen.Advance(TimeSpan.FromSeconds(7)).TotalMilliseconds, 3);

        // Hidden half-way through, it doesn't pick up where it left off on return.
        Assert.False(seen.IsMissed);
        Thread.Sleep(1050);
        Assert.True(seen.IsMissed);
    }

    private sealed class Change(string from) : StateChange(from);
}
