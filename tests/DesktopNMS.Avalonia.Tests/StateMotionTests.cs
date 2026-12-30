using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.Maps;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>The smaller movements: a device's status, on tags and maps (#834), and counts, rings and the badge (#835).</summary>
public sealed class StateMotionTests : IDisposable
{
    private readonly Window _window = new() { Width = 400, Height = 300 };

    public StateMotionTests() => ReducedMotion.Override = false;

    public void Dispose()
    {
        ReducedMotion.Override = false;
        _window.Close();
    }

    private T Show<T>(T control, bool isLive = true) where T : Control
    {
        Motion.SetIsLive(_window, isLive);
        _window.Content = control;
        _window.Show();
        _window.UpdateLayout();
        return control;
    }

    private static async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Delay(10);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task A_count_ticks_to_its_new_value_while_its_text_is_already_final()
    {
        var count = Show(new CountText { Text = "1,200 devices" });
        var size = count.Bounds.Size;

        count.Text = "1,300 devices";
        Assert.Equal("1,300 devices", count.Text);
        Assert.Equal("1,200 devices", count.ShownText);

        await Frames(3);
        Assert.NotEqual("1,200 devices", count.ShownText);
        Assert.NotEqual("1,300 devices", count.ShownText);
        Assert.EndsWith(" devices", count.ShownText);
        Assert.Equal(size.Height, count.Bounds.Height);

        await Frames(40);
        Assert.Equal("1,300 devices", count.ShownText);
    }

    [AvaloniaFact]
    public async Task A_count_beside_other_text_goes_straight_to_a_shorter_number_but_a_centred_one_ticks()
    {
        var beside = new CountText { Text = "1204", HorizontalAlignment = HorizontalAlignment.Left };
        var centred = new CountText { Text = "1204", HorizontalAlignment = HorizontalAlignment.Center };
        Show(new StackPanel { Children = { beside, centred } });

        beside.Text = centred.Text = "9";
        Assert.Equal("9", beside.ShownText);
        Assert.Equal("1204", centred.ShownText);
        await Frames(2);
        Assert.Equal("9", beside.ShownText);
    }

    [AvaloniaFact]
    public void A_count_whose_words_change_too_does_not_tick()
    {
        var count = Show(new CountText { Text = "3 devices" });
        count.Text = "1 device";
        Assert.Equal("1 device", count.ShownText);
    }

    [AvaloniaTheory]
    [InlineData("first load")]
    [InlineData("reduced motion")]
    [InlineData("paused")]
    [InlineData("scrolled away")]
    [InlineData("hidden")]
    [InlineData("minimised")]
    public void Counts_and_rings_go_straight_there_when_they_should_not_move(string why)
    {
        var count = new CountText { Text = "3" };
        var ring = new RingArc { Fraction = 0.2 };
        var panel = new StackPanel { Children = { new Border { Height = why == "scrolled away" ? 2000 : 0 }, count, ring } };
        Show(new ScrollViewer { Content = panel }, isLive: why != "first load");
        ReducedMotion.Override = why == "reduced motion";
        Motion.SetIsPaused(panel, why == "paused");
        panel.IsVisible = why != "hidden";
        if (why == "minimised")
        {
            _window.WindowState = WindowState.Minimized;
        }

        count.Text = "9";
        ring.Fraction = 0.8;

        Assert.Equal("9", count.ShownText);
        Assert.Equal(0.8, ring.ShownFraction);
    }

    [AvaloniaFact]
    public async Task Scrolled_away_part_way_a_count_and_a_ring_finish_at_once()
    {
        var count = new CountText { Text = "100" };
        var ring = new RingArc { Fraction = 0.2, Width = 40, Height = 40 };
        var scroller = Show(new ScrollViewer { Content = new StackPanel { Children = { count, ring, new Border { Height = 2000 } } } });
        count.Text = "900";
        ring.Fraction = 0.8;
        await Frames(2);
        Assert.NotEqual("900", count.ShownText);
        Assert.NotEqual(0.8, ring.ShownFraction);

        scroller.Offset = new Vector(0, 1000);
        _window.UpdateLayout();
        await Frames(1);

        Assert.Equal("900", count.ShownText);
        Assert.Equal(0.8, ring.ShownFraction);
    }

    [AvaloniaFact]
    public async Task A_ring_sweeps_from_where_it_was()
    {
        var ring = Show(new RingArc { Width = 50, Height = 50 });
        ring.Fraction = 0.8;
        Assert.Equal(0, ring.ShownFraction);
        await Frames(3);
        Assert.InRange(ring.ShownFraction, 0.01, 0.79);

        // Changed again part-way, it carries on from there.
        var part = ring.ShownFraction;
        ring.Fraction = 0.1;
        Assert.Equal(part, ring.ShownFraction);
        await Frames(40);
        Assert.Equal(0.1, ring.ShownFraction, 6);
    }

    [AvaloniaFact]
    public async Task The_alert_badge_bumps_once_going_up_and_never_coming_down()
    {
        var badge = Show(new Border { Width = 20, Height = 20 });
        Motion.SetBumps(badge, 1);
        await Frames(4);
        Assert.True(Assert.IsType<ScaleTransform>(badge.RenderTransform).ScaleX > 1);
        await Frames(40);
        Assert.Null(badge.RenderTransform);

        Motion.SetBumps(badge, 0);
        Assert.Null(badge.RenderTransform);

        ReducedMotion.Override = true;
        Motion.SetBumps(badge, 5);
        Assert.Null(badge.RenderTransform);
    }

    [AvaloniaFact]
    public async Task A_status_tag_eases_from_the_old_colour_and_is_left_with_the_real_one()
    {
        var tag = Show(new Border { Background = new SolidColorBrush(Colors.Red), Width = 60, Height = 20 });
        StateMotion.SetFromBrush(tag, new SolidColorBrush(Colors.Lime));
        StateMotion.SetChange(tag, new DeviceStateChange("Up", DeviceState.Up, DeviceState.Down));
        Assert.Equal(Colors.Lime, Assert.IsType<SolidColorBrush>(tag.Background).Color);

        await Frames(3);
        Assert.InRange(Assert.IsType<SolidColorBrush>(tag.Background).Color.R, 1, 254);

        await Frames(120);
        Assert.Equal(Colors.Red, Assert.IsType<SolidColorBrush>(tag.Background).Color);
        Assert.Equal(default, tag.BoxShadow);
    }

    [AvaloniaFact]
    public void A_status_tag_is_instant_with_reduced_motion()
    {
        ReducedMotion.Override = true;
        var tag = Show(new Border { Background = Brushes.Red });
        StateMotion.SetFromBrush(tag, new SolidColorBrush(Colors.Lime));
        StateMotion.SetChange(tag, new DeviceStateChange("Up", DeviceState.Up, DeviceState.Down));
        Assert.Same(Brushes.Red, tag.Background);
    }

    [AvaloniaFact]
    public void A_status_tag_scrolled_away_is_instant()
    {
        var tag = new Border { Background = Brushes.Red, Height = 20 };
        Show(new ScrollViewer { Content = new StackPanel { Children = { new Border { Height = 2000 }, tag } } });
        StateMotion.SetFromBrush(tag, new SolidColorBrush(Colors.Lime));
        StateMotion.SetChange(tag, new DeviceStateChange("Up", DeviceState.Up, DeviceState.Down));
        Assert.Same(Brushes.Red, tag.Background);
    }

    [AvaloniaFact]
    public async Task A_map_moves_once_for_a_change_of_status_and_then_is_still()
    {
        var nodes = Enumerable.Range(1, 200).Select(i => new MapNode(i) { X = i * 5, Y = 10, Name = $"switch-{i:000}" }).ToList();
        nodes.ForEach(n => n.Refresh(DeviceState.Up));
        var map = Show(new NetworkMapCanvas { Nodes = nodes, Edges = [] });
        await Frames(1);
        Assert.False(map.IsStatusMoving);

        nodes.ForEach(n => n.Refresh(DeviceState.Down));
        map.RenderVersion++;
        Assert.True(map.IsStatusMoving);
        await Frames(80);
        Assert.False(map.IsStatusMoving);

        // Redrawn for new readings, the same change isn't shown again.
        nodes.ForEach(n => n.Refresh(DeviceState.Down));
        map.RenderVersion++;
        Assert.False(map.IsStatusMoving);

        ReducedMotion.Override = true;
        nodes.ForEach(n => n.Refresh(DeviceState.Up));
        map.RenderVersion++;
        Assert.False(map.IsStatusMoving);
    }

    [AvaloniaFact]
    public async Task Only_a_device_going_down_swells_and_it_settles_at_its_own_size()
    {
        var map = Show(new Border());
        var motion = new MapStatusMotion(map);
        var down = new DeviceStateChange("Up", DeviceState.Up, DeviceState.Down);
        var up = new DeviceStateChange("Down", DeviceState.Down, DeviceState.Up);
        motion.Play([down, up]);

        var largest = 1.0;
        for (var i = 0; i < 100 && motion.IsRunning; i++)
        {
            await Frames(1);
            largest = Math.Max(largest, motion.Scale(down, true, 10));
            Assert.Equal(1, motion.Scale(up, false, 10));
        }

        Assert.InRange(largest, 1.4, 1.7);
        Assert.False(motion.IsRunning);
        Assert.Equal(1, motion.Scale(down, true, 10));
    }
}
