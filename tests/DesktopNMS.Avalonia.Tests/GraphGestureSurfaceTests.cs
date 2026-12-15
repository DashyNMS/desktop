using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Real pointer gestures over a graph (#749): a drag zooms or pans once, a click still clicks.</summary>
public sealed class GraphGestureSurfaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static (Window Window, GraphTimeRangeViewModel Range, List<GraphTimeRange> Loads, Func<int> Clicks) Show()
    {
        var range = new GraphTimeRangeViewModel(GraphTimeRangePreset.Day, navigable: true, time: new FixedTime(Now), zone: TimeZoneInfo.Utc, settleTimer: new InertTimer());
        var loads = new List<GraphTimeRange>();
        range.Changed += (_, _) => loads.Add(range.ToFixedRange());
        var clicks = 0;

        // A 400px graph whose whole width is the plot, at the window's top left.
        var surface = new GraphGestureSurface
        {
            TimeRange = range,
            PlotArea = GraphPlotArea.Whole,
            ClickCommand = new RelayCommand(() => clicks++),
            Width = 400,
            Height = 200,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top,
        };
        surface.Children.Add(new Border { Width = 400, Height = 200 });
        var window = new Window { Content = surface, Width = 500, Height = 300 };
        window.Show();
        return (window, range, loads, () => clicks);
    }

    [AvaloniaFact]
    public void A_drag_across_the_graph_zooms_to_that_stretch_once()
    {
        var (window, range, loads, clicks) = Show();
        try
        {
            window.MouseDown(new Point(100, 100), MouseButton.Left);
            window.MouseMove(new Point(200, 100));
            window.MouseMove(new Point(300, 100));
            window.MouseUp(new Point(300, 100), MouseButton.Left);

            // A quarter to three quarters of the last day.
            Assert.Equal(Now.AddHours(-18), range.ToFixedRange().Start);
            Assert.Equal(Now.AddHours(-6), range.ToFixedRange().End);
            Assert.Single(loads);
            Assert.Equal(0, clicks());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_shift_drag_pans_by_the_distance_moved()
    {
        var (window, range, loads, clicks) = Show();
        try
        {
            window.MouseDown(new Point(300, 100), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(new Point(250, 100), RawInputModifiers.Shift);
            window.MouseMove(new Point(200, 100), RawInputModifiers.Shift);
            window.MouseUp(new Point(200, 100), MouseButton.Left, RawInputModifiers.Shift);

            // Dragged right to left by a quarter: a quarter of a day later, held at now.
            Assert.Equal(Now, range.ToFixedRange().End);
            window.MouseDown(new Point(100, 100), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(new Point(150, 100), RawInputModifiers.Shift);
            window.MouseMove(new Point(200, 100), RawInputModifiers.Shift);
            window.MouseUp(new Point(200, 100), MouseButton.Left, RawInputModifiers.Shift);

            Assert.Equal(Now.AddHours(-6), range.ToFixedRange().End);
            Assert.Single(loads);
            Assert.Equal(0, clicks());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_click_without_a_drag_still_clicks()
    {
        var (window, range, loads, clicks) = Show();
        try
        {
            window.MouseDown(new Point(100, 100), MouseButton.Left);
            window.MouseMove(new Point(102, 100));
            window.MouseUp(new Point(102, 100), MouseButton.Left);

            Assert.Equal(1, clicks());
            Assert.Empty(loads);
            Assert.False(range.IsExplored);
        }
        finally { window.Close(); }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class InertTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }

        public bool IsEnabled { get; private set; }

        public event EventHandler? Tick { add { } remove { } }

        public void Start() => IsEnabled = true;

        public void Stop() => IsEnabled = false;
    }
}
