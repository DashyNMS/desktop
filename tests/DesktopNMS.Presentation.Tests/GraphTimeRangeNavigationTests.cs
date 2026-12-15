using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using Xunit;

namespace DesktopNMS.Presentation.Tests;

/// <summary>Exploring a graph's window (#749): previous and next, zoom, pan, history, gestures and custom times.</summary>
public sealed class GraphTimeRangeNavigationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 30, 0, TimeSpan.Zero);

    // The UK's rules, built here so every host reads them the same: clocks
    // forward at 01:00 UTC on 29 March 2026 and back at 01:00 UTC on 25 October.
    private static readonly TimeZoneInfo London = TimeZoneInfo.CreateCustomTimeZone(
        "Test/London", TimeSpan.Zero, "Test London", "GMT", "BST",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday)),
        ]);

    private static readonly TimeZoneInfo Kolkata = TimeZoneInfo.CreateCustomTimeZone("Test/Kolkata", TimeSpan.FromHours(5.5), "Test Kolkata", "IST");

    private static (GraphTimeRangeViewModel Range, Clock Clock, ManualTimer Timer, List<GraphTimeRange> Loads) Create(
        GraphTimeRangePreset preset = GraphTimeRangePreset.Day, bool navigable = true, TimeZoneInfo? zone = null)
    {
        var clock = new Clock(Start);
        var timer = new ManualTimer();
        var range = new GraphTimeRangeViewModel(preset, navigable: navigable, time: clock, zone: zone ?? TimeZoneInfo.Utc, settleTimer: timer);
        var loads = new List<GraphTimeRange>();
        range.Changed += (_, _) => loads.Add(range.ToFixedRange());
        return (range, clock, timer, loads);
    }

    [Fact]
    public void A_preset_is_resolved_once_so_its_window_stays_put_as_time_passes()
    {
        var (range, clock, _, _) = Create();

        var first = range.ToFixedRange();
        clock.Advance(TimeSpan.FromMinutes(20));

        Assert.Equal(first, range.ToFixedRange());
        Assert.Equal(GraphTimeRange.LastDay, range.ToTimeRange());
        Assert.Equal("Last 24 hours", range.WindowText);
    }

    [Fact]
    public void Previous_and_next_step_a_whole_interval_and_next_stops_at_now()
    {
        var (range, _, _, loads) = Create();
        var latest = range.ToFixedRange();
        Assert.False(range.NextCommand.CanExecute(null));

        range.PreviousCommand.Execute(null);

        Assert.Equal(latest.Step(-1, Start), range.ToFixedRange());
        Assert.True(range.IsExplored);
        Assert.False(range.IsDaySelected);
        Assert.False(range.ShowsPresent);
        Assert.Equal("13 Dec, 09:30 – 14 Dec, 09:30", range.WindowText);
        Assert.True(range.NextCommand.CanExecute(null));

        range.NextCommand.Execute(null);

        Assert.Equal(latest, range.ToFixedRange());
        Assert.False(range.NextCommand.CanExecute(null));
        Assert.Equal(2, loads.Count);
    }

    [Fact]
    public void Back_forward_and_reset_revisit_windows()
    {
        var (range, clock, _, _) = Create();
        var latest = range.ToFixedRange();
        range.Step(-1);
        var yesterday = range.ToFixedRange();
        range.ZoomInCommand.Execute(null);

        range.BackCommand.Execute(null);
        Assert.Equal(yesterday, range.ToFixedRange());
        range.BackCommand.Execute(null);
        Assert.Equal(latest, range.ToFixedRange());
        Assert.False(range.BackCommand.CanExecute(null));
        range.ForwardCommand.Execute(null);
        Assert.Equal(yesterday, range.ToFixedRange());

        // Reset returns to the live preset, now ending at the current time.
        clock.Advance(TimeSpan.FromHours(1));
        range.ResetCommand.Execute(null);
        Assert.False(range.IsExplored);
        Assert.Equal(Start.AddHours(1), range.ToFixedRange().End);
        Assert.True(range.BackCommand.CanExecute(null));
    }

    [Fact]
    public void Zoom_stays_within_bounds_and_a_selection_zooms_to_its_stretch()
    {
        var (range, _, _, _) = Create(GraphTimeRangePreset.Hour);

        range.ZoomTo(0.25, 0.75);
        Assert.Equal(TimeSpan.FromMinutes(30), range.ToFixedRange().Duration);
        Assert.Equal(Start.AddMinutes(-45), range.ToFixedRange().Start);

        range.ZoomAt(0.01, 0.5);
        Assert.Equal(GraphTimeRange.MinimumDuration, range.ToFixedRange().Duration);
        Assert.False(range.ZoomInCommand.CanExecute(null));
        Assert.True(range.ZoomOutCommand.CanExecute(null));
    }

    [Fact]
    public void A_burst_of_gestures_loads_once_and_is_one_step_back()
    {
        var (range, _, timer, loads) = Create();
        var latest = range.ToFixedRange();

        range.Pan(-0.1);
        range.Pan(-0.1);
        range.ZoomAt(0.8, 0.5, settle: true);

        // The window moves at once; the load waits for the pause.
        Assert.Empty(loads);
        Assert.NotEqual(latest, range.ToFixedRange());
        Assert.True(timer.IsEnabled);

        timer.Fire();

        Assert.Equal([range.ToFixedRange()], loads);
        range.Back();
        Assert.Equal(latest, range.ToFixedRange());
    }

    [Fact]
    public void A_button_during_a_burst_replaces_its_pending_load()
    {
        var (range, _, timer, loads) = Create();
        range.Pan(-0.5);

        range.PreviousCommand.Execute(null);

        Assert.False(timer.IsEnabled);
        Assert.Single(loads);
        timer.Fire();
        Assert.Single(loads);
    }

    [Fact]
    public void A_drag_released_loads_at_once()
    {
        var (range, _, timer, loads) = Create();

        range.Pan(-0.5, settle: false);

        Assert.Single(loads);
        Assert.False(timer.IsEnabled);
    }

    [Fact]
    public void Picking_a_preset_starts_history_again()
    {
        var (range, _, _, _) = Create();
        range.Step(-1);

        range.SetWeekCommand.Execute(null);

        Assert.Equal(GraphTimeRange.LastWeek, range.ToTimeRange());
        Assert.False(range.BackCommand.CanExecute(null));
        Assert.False(range.IsExplored);
    }

    [Fact]
    public void Picking_the_same_preset_again_returns_to_it()
    {
        var (range, _, _, loads) = Create();
        range.Step(-1);

        range.SetDayCommand.Execute(null);

        Assert.False(range.IsExplored);
        Assert.True(range.IsDaySelected);
        Assert.Equal(2, loads.Count);
    }

    [Fact]
    public void A_gesture_moves_the_window_at_once_so_old_replies_can_be_dropped()
    {
        var (range, _, timer, loads) = Create();
        var moves = 0;
        range.Moved += (_, _) => moves++;

        range.Pan(-0.2);

        Assert.Equal(1, moves);
        Assert.Empty(loads);
        timer.Fire();
        Assert.Single(loads);
    }

    [Fact]
    public void A_dashboard_widgets_picker_doesnt_navigate()
    {
        var (range, _, _, loads) = Create(navigable: false);

        range.Step(-1);
        range.Pan(0.5, settle: false);
        range.ZoomTo(0.1, 0.2);

        Assert.Empty(loads);
        Assert.Equal(GraphTimeRange.LastDay, range.ToTimeRange());
    }

    [Fact]
    public void Custom_times_are_wall_clock_times_where_the_person_is()
    {
        var (range, _, _, _) = Create(zone: Kolkata);
        range.SetCustomCommand.Execute(null);

        range.CustomFromDate = new DateTime(2026, 6, 1);
        range.CustomFromTime = "09:00";
        range.CustomToDate = new DateTime(2026, 6, 1);
        range.CustomToTime = "1730";

        Assert.Equal(new DateTimeOffset(2026, 6, 1, 3, 30, 0, TimeSpan.Zero), range.ToTimeRange().Start);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero), range.ToTimeRange().End);
        Assert.Equal("1 Jun, 09:00 – 17:30", range.WindowText);
        Assert.False(range.HasCustomError);
    }

    [Fact]
    public void A_custom_day_over_the_clocks_going_forward_is_23_hours()
    {
        var (range, _, _, _) = Create(zone: London);
        range.SetCustomCommand.Execute(null);

        range.CustomFrom = new DateTime(2026, 3, 29, 0, 0, 0);
        range.CustomTo = new DateTime(2026, 3, 30, 0, 0, 0);
        range.Step(-1);

        Assert.Equal(TimeSpan.FromHours(23), range.ToFixedRange().Duration);
        // A step is the window's own 23 hours, so the day before starts an hour into it.
        Assert.Equal("28 Mar, 01:00 – 29 Mar, 00:00", range.WindowText);
    }

    [Fact]
    public void An_impossible_custom_range_says_why_and_keeps_the_last_good_one()
    {
        var (range, _, _, _) = Create();
        range.SetCustomCommand.Execute(null);
        var good = range.ToTimeRange();

        range.CustomTo = range.CustomFrom.AddHours(-1);
        Assert.Equal("The end must be after the start.", range.CustomError);
        Assert.Equal(good, range.ToTimeRange());

        range.CustomFromTime = "25:00";
        Assert.Equal("Use a 24-hour time, such as 09:00 or 17:30.", range.CustomError);

        // Put right to the time it already had: the error goes, and the good range is kept.
        range.CustomTo = range.CustomFrom.AddHours(2);
        range.CustomFromTime = "26:00";
        range.CustomFromTime = range.CustomFrom.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.False(range.HasCustomError);
    }

    [Fact]
    public void A_window_explored_elsewhere_can_be_shown()
    {
        var (range, _, _, loads) = Create();
        var window = GraphTimeRange.Between(Start.AddDays(-3), Start.AddDays(-2));

        range.ShowWindow(window);

        Assert.Equal(window, range.ToFixedRange());
        Assert.Single(loads);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class ManualTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }

        public bool IsEnabled { get; private set; }

        public event EventHandler? Tick;

        public void Start() => IsEnabled = true;

        public void Stop() => IsEnabled = false;

        public void Fire()
        {
            if (IsEnabled)
            {
                Tick?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
