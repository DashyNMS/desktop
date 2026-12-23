using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using DesktopNMS.Infrastructure;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>The navigation rail's subtab lists sliding open and closed as the section changes (#719).</summary>
public sealed class SlidingPanelTests : IDisposable
{
    private const double FullHeight = 90;

    public void Dispose() => ReducedMotion.Override = false;

    [AvaloniaFact]
    public async Task Switching_sections_slides_one_list_closed_and_the_other_open()
    {
        var (window, first, second) = Rail();

        first.IsOpen = false;
        second.IsOpen = true;
        window.UpdateLayout();

        // Neither has jumped to its end, and the closing one can no longer be picked from.
        Assert.True(first.Bounds.Height > 0);
        Assert.True(second.Bounds.Height < FullHeight);
        Assert.False(first.Child!.IsHitTestVisible);
        Assert.True(second.Child!.IsVisible);

        await Settle(window, () => first.Bounds.Height == 0 && second.Bounds.Height == FullHeight);
        Assert.False(first.Child!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Quick_switching_leaves_only_the_last_list_open()
    {
        var (window, first, second) = Rail();

        for (var i = 0; i < 5; i++)
        {
            first.IsOpen = i % 2 == 1;
            second.IsOpen = i % 2 == 0;
            await Settle(window, () => first.Bounds.Height is > 0 and < FullHeight && second.Bounds.Height is > 0 and < FullHeight);
        }

        // Opening again part-way through closing carries on from there rather than starting from nothing.
        var height = first.Bounds.Height;
        first.IsOpen = !first.IsOpen;
        second.IsOpen = !second.IsOpen;
        await Frame(window);
        Assert.InRange(first.Bounds.Height, height, FullHeight);
        first.IsOpen = false;
        second.IsOpen = true;

        await Settle(window, () => first.Bounds.Height == 0 && second.Bounds.Height == FullHeight);
        Assert.False(first.Child!.IsVisible);
        Assert.True(second.Child!.IsHitTestVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Reduced_motion_switches_at_once()
    {
        ReducedMotion.Override = true;
        var (window, first, second) = Rail();

        first.IsOpen = false;
        second.IsOpen = true;
        window.UpdateLayout();

        Assert.Equal(0, first.Bounds.Height);
        Assert.False(first.Child!.IsVisible);
        Assert.Equal(FullHeight, second.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public void A_list_changed_while_the_rail_is_narrow_is_already_there_when_it_widens()
    {
        var (window, first, second) = Rail();
        first.IsVisible = second.IsVisible = false;

        first.IsOpen = false;
        second.IsOpen = true;
        first.IsVisible = second.IsVisible = true;
        window.UpdateLayout();

        Assert.Equal(0, first.Bounds.Height);
        Assert.Equal(FullHeight, second.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public void An_open_list_grows_with_its_content()
    {
        var (window, first, _) = Rail();

        ((Border)first.Child!).Height = 120;
        window.UpdateLayout();

        Assert.Equal(120, first.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_list_being_closed_is_out_of_the_tab_order()
    {
        var (window, first, _) = Rail();
        var before = new Button();
        var inside = new Button { Height = FullHeight };
        var after = new Button();
        first.Child = inside;
        ((StackPanel)window.Content!).Children.Insert(0, before);
        ((StackPanel)window.Content!).Children.Add(after);
        window.UpdateLayout();
        Assert.Same(inside, TabFrom(window, before));

        first.IsOpen = false;
        Assert.Same(after, TabFrom(window, before));

        await Settle(window, () => first.Bounds.Height == 0);
        Assert.Same(after, TabFrom(window, before));
        window.Close();
    }

    private static object? TabFrom(Window window, Control control)
    {
        control.Focus();
        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        return window.FocusManager!.GetFocusedElement();
    }

    private static (Window Window, SlidingPanel Open, SlidingPanel Closed) Rail()
    {
        var open = new SlidingPanel { IsOpen = true, Child = new Border { Height = FullHeight } };
        var closed = new SlidingPanel { Child = new Border { Height = FullHeight } };
        var window = new Window { Width = 208, Height = 400, Content = new StackPanel { Children = { open, closed } } };
        window.Show();
        window.UpdateLayout();
        Assert.Equal(FullHeight, open.Bounds.Height);
        Assert.Equal(0, closed.Bounds.Height);
        Assert.False(closed.Child!.IsVisible);
        return (window, open, closed);
    }

    private static async Task Settle(Window window, Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Frame(window);
        }

        Assert.True(done());
    }

    private static async Task Frame(Window window)
    {
        await Task.Delay(10);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
