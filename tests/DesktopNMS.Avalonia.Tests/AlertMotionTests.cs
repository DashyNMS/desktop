using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.Presentation.Tests;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// The Alerts tab moving (#832, #833), on the real view, view model and grid:
/// what animates, and what mustn't be disturbed by it.
/// </summary>
public sealed class AlertMotionTests : IDisposable
{
    private readonly AlertListTestHost _host = new();
    private readonly AlertsView _view = new();
    private readonly Window _window;

    public AlertMotionTests()
    {
        ReducedMotion.Override = false;
        _view.DataContext = _host.Main;
        _window = new Window { Width = 1280, Height = 800, RequestedThemeVariant = ThemeVariant.Dark };
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = palette["DisplayFont"] = palette["MonoFont"] = FontFamily.Default;
        _window.Resources.MergedDictionaries.Add(palette);
        _window.Styles.Add(new StyleInclude(new Uri("avares://DesktopNMS.Avalonia.Tests")) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        _window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
        _window.Content = _view;
        _window.Show();
    }

    public void Dispose()
    {
        ReducedMotion.Override = false;
        _window.Close();
        _host.Dispose();
    }

    private DataGrid Grid => _view.FindControl<DataGrid>("AlertGrid")!;

    private RowMotionLayer Layer => _view.FindControl<RowMotionLayer>("AlertMotionLayer")!;

    private void Load(int first, int count)
    {
        _host.Server.AddRange(Enumerable.Range(first, count).Select(i => AlertListTestHost.Alert(i)));
        _host.Poll();
        _window.UpdateLayout();
    }

    private void Arrive(params int[] ids)
    {
        _host.Server.AddRange(ids.Select(i => AlertListTestHost.Alert(i)));
        _host.Poll();
    }

    private void Clear(int id)
    {
        _host.Server.RemoveAll(a => a.Id == id);
        _host.Poll();
    }

    private List<DataGridRow> Rows() => Grid.GetVisualDescendants().OfType<DataGridRow>()
        .Where(r => r is { IsVisible: true, DataContext: AlertItemViewModel, Index: >= 0 }).OrderBy(r => r.Index).ToList();

    private DataGridRow Row(int id) => Rows().Single(r => ((AlertItemViewModel)r.DataContext!).Id == id);

    private double Top(int id) => Row(id).TranslatePoint(default, _view)!.Value.Y;

    private async Task Frame()
    {
        await Task.Delay(10);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        _window.UpdateLayout();
    }

    private async Task Settle()
    {
        for (var i = 0; i < 400 && Layer.IsMoving; i++)
        {
            await Frame();
        }

        Assert.False(Layer.IsMoving);
        Assert.All(Rows(), r => Assert.True(r.RenderTransform is null && r.Clip is null));
    }

    [AvaloniaFact]
    public async Task The_first_load_is_still_and_a_new_alert_opens_and_pushes_the_rest_down()
    {
        Load(10, 5);
        Assert.False(Layer.IsMoving);
        var before = Top(10);

        Arrive(1);
        Assert.True(Layer.IsMoving);
        Assert.Equal(before, Top(10), 1);
        Assert.Equal(before, Top(1), 1);
        Assert.Equal(0, Row(1).Clip!.Bounds.Height, 1);
        Assert.Equal(_host.Row(1), Assert.Single(Layer.Tinted));

        await Frame();
        await Frame();
        await Frame();
        Assert.InRange(Top(10), before + 0.5, before + Row(1).Bounds.Height - 0.5);

        await Settle();
        Assert.Equal(before + Row(1).Bounds.Height, Top(10), 1);
        Assert.Empty(Layer.Tinted);
    }

    [AvaloniaFact]
    public async Task A_cleared_alert_closes_up()
    {
        Load(1, 5);
        var (second, third) = (Top(2), Top(3));

        Clear(2);
        Assert.Equal(third, Top(3), 1);

        await Settle();
        Assert.Equal(second, Top(3), 1);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task The_first_alert_into_an_empty_list_opens_and_the_last_one_out_closes(bool isGrouped, bool isReduced)
    {
        ReducedMotion.Override = isReduced;
        _host.Main.IsGroupedByRule = isGrouped;
        Load(1, 0);
        var layer = isGrouped ? _view.FindControl<RowMotionLayer>("RuleGroupMotionLayer")! : Layer;

        Arrive(1);
        Assert.Equal(!isReduced, layer.IsMoving);
        Assert.Equal(isReduced, layer.IsStill);
        Assert.Single(layer.Tinted);
        if (isReduced)
        {
            return;
        }

        for (var i = 0; i < 400 && layer.IsMoving; i++)
        {
            await Frame();
        }

        Clear(1);
        Assert.True(layer.IsMoving);
        await Frame();
        Assert.True(layer.IsMoving);
        for (var i = 0; i < 400 && layer.IsMoving; i++)
        {
            await Frame();
        }

        Assert.False(layer.IsMoving);
    }

    [AvaloniaFact]
    public async Task An_app_that_drew_no_frames_while_hidden_shows_nothing_on_return()
    {
        Load(10, 5);
        Arrive(1);

        // Asleep rather than delayed, or the test's own timer would draw them.
        Thread.Sleep(1100);
        Arrive(2);
        Assert.True(Layer.IsMoving);

        await Frame();
        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);
    }

    [AvaloniaFact]
    public void Scrolled_off_the_page_nothing_moves()
    {
        _window.Content = null;
        _window.Content = new ScrollViewer { Content = new StackPanel { Children = { new Border { Height = 3000 }, new Border { Height = 600, Child = _view } } } };
        Load(10, 5);
        Arrive(1);
        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);
    }

    [AvaloniaFact]
    public async Task An_alert_that_changes_place_slides_there()
    {
        Load(1, 6);
        var (first, fifth) = (Top(1), Top(5));

        _host.Server.Single(a => a.Id == 5).Timestamp = new DateTime(2026, 1, 2);
        _host.Poll();
        Assert.Equal(fifth, Top(5), 1);
        Assert.Equal(first, Top(1), 1);
        Assert.Empty(Layer.Tinted);

        await Settle();
        Assert.Equal(first, Top(5), 1);
    }

    [AvaloniaFact]
    public void Fifty_at_once_take_no_longer_than_five()
    {
        Load(100, 3);
        Arrive(1, 2, 3, 4, 5);
        var five = Layer.LastDelay;

        _host.Main.AlertMotion.Interrupt();
        Arrive(Enumerable.Range(10, 50).ToArray());
        Assert.True(Layer.IsMoving);
        Assert.True(Layer.LastDelay <= five);
        Assert.Equal(Motion.LongestStagger, five);
    }

    [AvaloniaFact]
    public void Searching_and_filtering_move_nothing()
    {
        Load(1, 5);
        _host.Main.SearchText = "switch-003";
        _window.UpdateLayout();
        Assert.False(Layer.IsMoving);
        _host.Main.SearchText = string.Empty;
        _window.UpdateLayout();
        Assert.False(Layer.IsMoving);
        Assert.All(Rows(), r => Assert.Null(r.RenderTransform));
    }

    [AvaloniaFact]
    public async Task Selection_and_focus_survive_and_a_moving_row_can_be_clicked()
    {
        Load(10, 8);
        _host.Main.UpdateSelectedAlerts([_host.Row(12)]);
        Grid.SelectedItem = _host.Row(12);
        Grid.Focus();
        _window.UpdateLayout();
        Assert.True(Grid.IsKeyboardFocusWithin);

        Arrive(1);
        Assert.Same(_host.Row(12), Grid.SelectedItem);
        Assert.Same(_host.Row(12), _host.Main.SelectedAlert);
        Assert.True(Grid.IsKeyboardFocusWithin);

        await Frame();
        await Frame();
        Assert.True(Layer.IsMoving);
        var row = Row(14);
        var point = row.TranslatePoint(new Point(400, row.Bounds.Height / 2), _window)!.Value;
        _window.MouseDown(point, MouseButton.Left);
        _window.MouseUp(point, MouseButton.Left);
        Assert.Same(_host.Row(14), Grid.SelectedItem);

        await Settle();
        _window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Same(_host.Row(15), Grid.SelectedItem);
    }

    [AvaloniaFact]
    public async Task Open_details_stay_open_and_move_with_their_row()
    {
        // The same rule twice on one device is one row, with both faults in its details.
        _host.Server.Add(AlertListTestHost.Alert(50));
        _host.Server.Add(new Core.Models.Alert { Id = 51, DeviceId = 50, RuleId = 1, Hostname = "switch-050.example.net", RuleName = "Rule 1", SeverityText = "critical", StateValue = 1, Timestamp = new DateTime(2026, 1, 1) });
        Load(60, 3);
        var item = _host.Main.Alerts.Single(a => a.DeviceId == 50);
        item.IsExpanded = true;
        _window.UpdateLayout();
        Assert.True(Of(item).AreDetailsVisible);

        Arrive(1);
        await Frame();
        Assert.True(Of(item).AreDetailsVisible);
        await Settle();
        Assert.True(Of(item).AreDetailsVisible);
        Assert.True(Of(item).Bounds.Height > Row(1).Bounds.Height + 10);

        DataGridRow Of(AlertItemViewModel alert) => Rows().Single(r => ReferenceEquals(r.DataContext, alert));
    }

    [AvaloniaFact]
    public async Task Scrolled_down_the_rows_being_read_stay_put()
    {
        Load(100, 200);
        Grid.ScrollIntoView(_host.Row(200), null);
        _window.UpdateLayout();
        var reading = Rows().Where(r => r.Bounds.Y >= 0).Select(r => (AlertItemViewModel)r.DataContext!).Skip(2).First().Id;
        var top = Top(reading);

        Arrive(1, 2, 3);
        Assert.Equal(top, Top(reading), 1);
        await Settle();
        Assert.Equal(top, Top(reading), 1);

        // The same however many arrive, and when one above has gone.
        Arrive(Enumerable.Range(10, 40).ToArray());
        Clear(100);
        Assert.Equal(top, Top(reading), 1);
        await Settle();
        Assert.Equal(top, Top(reading), 1);
    }

    [AvaloniaFact]
    public async Task Scrolled_down_with_a_row_selected_above_the_place_is_still_kept()
    {
        Load(100, 200);
        Grid.SelectedItem = _host.Row(101);
        Grid.ScrollIntoView(_host.Row(200), null);
        _window.UpdateLayout();
        var reading = Rows().Select(r => (AlertItemViewModel)r.DataContext!).Skip(3).First().Id;
        var top = Top(reading);

        Arrive(1);
        await Settle();

        Assert.Equal(top, Top(reading), 1);
        Assert.Same(_host.Row(101), _host.Main.SelectedAlert);
    }

    [AvaloniaFact]
    public async Task Scrolling_a_new_row_away_and_back_does_not_replay_it()
    {
        Load(100, 200);
        Arrive(1);
        await Settle();

        Grid.ScrollIntoView(_host.Row(250), null);
        await Frame();
        Grid.ScrollIntoView(_host.Row(1), null);
        await Frame();

        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);
    }

    [AvaloniaFact]
    public async Task Reduced_motion_keeps_still_and_points_out_what_is_new()
    {
        ReducedMotion.Override = true;
        Load(10, 5);
        var before = Top(10);

        Arrive(1);
        _window.UpdateLayout();

        Assert.False(Layer.IsMoving);
        Assert.True(Layer.IsStill);
        Assert.Equal(before + Row(1).Bounds.Height, Top(10), 1);
        Assert.Null(Row(1).Clip);
        await Frame();
        Assert.True(Layer.IsStill);
    }

    [AvaloniaFact]
    public async Task Hidden_or_minimised_nothing_moves_and_nothing_is_saved_up()
    {
        Load(10, 5);
        _view.IsVisible = false;
        Arrive(1);
        Assert.False(Layer.IsMoving);
        _view.IsVisible = true;
        await Frame();
        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);

        _window.WindowState = WindowState.Minimized;
        Arrive(2);
        Assert.False(Layer.IsMoving);
        _window.WindowState = WindowState.Normal;
        await Frame();
        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);

        // Hidden part-way, it ends there and then.
        Arrive(3);
        await Frame();
        _view.IsVisible = false;
        await Frame();
        await Frame();
        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);
    }

    [AvaloniaFact]
    public async Task Grouped_by_rule_behaves_the_same()
    {
        _host.Server.AddRange([AlertListTestHost.Alert(10), AlertListTestHost.Alert(11), AlertListTestHost.Alert(12), AlertListTestHost.Alert(20, rule: 2)]);
        _host.Poll();
        _host.Main.IsGroupedByRule = true;
        _host.Main.AlertRuleGroups[0].IsExpanded = true;
        _window.UpdateLayout();
        var layer = _view.FindControl<RowMotionLayer>("RuleGroupMotionLayer")!;
        var second = Card(2);
        var place = second.TranslatePoint(default, _view)!.Value.Y;
        var box = Buttons(_host.Row(11)).First();
        box.Focus(NavigationMethod.Tab);

        Arrive(1);
        Assert.True(layer.IsMoving);
        Assert.False(Layer.IsMoving);
        Assert.Equal(_host.Row(1), Assert.Single(layer.Tinted));
        Assert.Equal(place, second.TranslatePoint(default, _view)!.Value.Y, 1);
        Assert.Same(_host.Row(11), (TopLevel.GetTopLevel(_view)!.FocusManager!.GetFocusedElement() as Control)!.DataContext);

        for (var i = 0; i < 400 && layer.IsMoving; i++)
        {
            await Frame();
        }

        Assert.True(second.TranslatePoint(default, _view)!.Value.Y > place + 10);

        Control Card(int rule) => _view.GetVisualDescendants().OfType<Border>()
            .Single(b => b.Classes.Contains("ruleGroupCard") && ((AlertRuleGroupViewModel)b.DataContext!).RuleId == rule);
        IEnumerable<Button> Buttons(AlertItemViewModel item) => _view.GetVisualDescendants().OfType<Button>()
            .Where(b => ReferenceEquals(b.DataContext, item) && b.Classes.Contains("bare"));
    }

    [AvaloniaFact]
    public async Task An_acknowledgement_fades_the_state_and_eases_the_row_once()
    {
        Load(1, 4);
        var label = Row(2).GetVisualDescendants().OfType<CrossFadeText>().Single();
        _host.Main.UpdateSelectedAlerts([_host.Row(2)]);

        await AlertListTestHost.Run(_host.Main.AcknowledgeCommand);
        Assert.Equal("Acknowledged", label.Text);
        Assert.Equal(0, label.Progress, 2);
        Assert.Equal(1, Dimmed(), 2);
        Assert.False(Layer.IsMoving);

        await Frame();
        await Frame();
        await Frame();
        Assert.InRange(label.Progress, 0.05, 0.99);
        Assert.InRange(Dimmed(), 0.73, 0.99);

        for (var i = 0; i < 100; i++)
        {
            await Frame();
        }

        Assert.Equal(0.72, Dimmed(), 2);
        Assert.Equal(1, label.Progress);

        _host.Poll();
        Assert.Equal(1, label.Progress);
        Assert.Equal(0.72, Dimmed(), 2);

        double Dimmed() => Row(2).GetVisualDescendants().OfType<MiddleEllipsisTextBlock>().Single().FindAncestorOfType<StackPanel>()!.Opacity;
    }

    [AvaloniaFact]
    public async Task With_reduced_motion_an_acknowledgement_is_instant()
    {
        ReducedMotion.Override = true;
        Load(1, 4);
        _host.Main.UpdateSelectedAlerts([_host.Row(2)]);
        await AlertListTestHost.Run(_host.Main.AcknowledgeCommand);
        Assert.Equal(1, Row(2).GetVisualDescendants().OfType<CrossFadeText>().Single().Progress);
    }

    [AvaloniaFact]
    public void Sorting_by_a_column_stops_the_movement_and_the_tint()
    {
        Load(10, 5);
        Arrive(1);
        Assert.True(Layer.IsMoving);
        Assert.NotEmpty(Layer.Tinted);

        Grid.Columns.Single(c => c.SortMemberPath == "DeviceName").Sort();
        Dispatcher.UIThread.RunJobs();

        Assert.False(Layer.IsMoving);
        Assert.Empty(Layer.Tinted);
        Assert.All(Rows(), r => Assert.True(r.RenderTransform is null && r.Clip is null));
    }

    [AvaloniaFact]
    public async Task A_burst_into_a_thousand_alerts_keeps_every_frame_short()
    {
        Load(1000, 1000);
        Arrive(Enumerable.Range(1, 50).ToArray());

        // Only the rows on screen are touched, however long the list is. A few milliseconds here; the limit allows for a busy build machine.
        var frames = new List<double>();
        while (Layer.IsMoving && frames.Count < 2000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            frames.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(1);
        }

        Assert.False(Layer.IsMoving);
        frames.Sort();
        var slow = frames[(int)(frames.Count * 0.95)];
        Assert.True(slow < 50, $"1 frame in 20 took {slow:F1} ms or more, of {frames.Count}");
        Assert.True(frames[^1] < 500, $"The longest frame took {frames[^1]:F1} ms");
        Assert.InRange(Rows().Count, 5, 60);
    }
}
