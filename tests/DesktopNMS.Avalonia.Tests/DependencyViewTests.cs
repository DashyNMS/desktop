using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Presentation.Tests;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views;
using DesktopNMS.Views.DeviceDetail;
using DesktopNMS.Views.Maps;
using Xunit;
using static DesktopNMS.Presentation.Tests.DependencyTestHost;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>Headless UI tests for the Dependencies page, dialogs, map and Device Details card (#306-#308).</summary>
public sealed class DependencyViewTests
{
    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void The_page_shows_the_picked_device_beside_the_table(string theme)
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        var view = new DependenciesView { DataContext = page };
        Show(view, theme, window =>
        {
            page.Selected = page.Devices.Single(d => d.Name == "dist");
            Settle(window);
            Assert.Contains(Texts(view.FindControl<Border>("DetailPane")!), t => t == "2 devices behind it");
            Assert.False(view.FindControl<Border>("BulkBar")!.IsEffectivelyVisible);

            // Its parents are links, and lead to their own rows.
            var parent = view.FindControl<Border>("DetailPane")!.GetVisualDescendants().OfType<Button>().First(b => b.DataContext is DependencyLink { Name: "core-a" });
            Press(parent);
            Settle(window);
            Assert.Equal("core-a", page.Selected!.Name);

            page.ToggleSelectAllCommand.Execute(null);
            Settle(window);
            Assert.True(view.FindControl<Border>("BulkBar")!.IsEffectivelyVisible);
            AssertNamed(view);
        });
    }

    /// <summary>A grid drops its selection as its rows are read again, more so while the page is still being laid out.</summary>
    [AvaloniaTheory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    public void A_refresh_keeps_the_picked_device(bool wasShown, bool laidOut, bool deviceAdded)
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        var view = new DependenciesView { DataContext = page, IsVisible = wasShown };
        Show(view, "Dark", window =>
        {
            view.IsVisible = true;
            page.Show(Dist);
            if (laidOut)
            {
                Settle(window);
            }

            for (var poll = 0; poll < 3; poll++)
            {
                host.Fleet[^1].Status = !host.Fleet[^1].Status;
                if (deviceAdded)
                {
                    host.Fleet.Insert(0, At(50 + poll, $"new-{poll}"));
                }

                host.Poll();
                Assert.Equal("dist", page.Selected?.Name);
                Settle(window);
                Assert.Equal("dist", page.Selected?.Name);
                Assert.Same(page.Selected, view.FindControl<DataGrid>("DevicesGrid")!.SelectedItem);
            }
        });
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_refresh_leaves_the_table_where_it_was_scrolled_to(bool onTheMap, bool somethingChanged)
    {
        using var host = new DependencyTestHost(h =>
        {
            for (var id = 100; id < 300; id++)
            {
                h.Fleet.Add(At(id, $"sw-{id}", "Big site"));
            }
        }).Load();
        using var page = host.Page();
        using var map = host.Map();
        map.IsListView = true;
        var scope = onTheMap ? map.Scope : page.Scope;
        scope.SelectedLocation = scope.Locations.Single(l => l.GroupName == "Big site");
        Control view = onTheMap ? new DependencyMapView { DataContext = map } : new DependenciesView { DataContext = page };
        Show(view, "Dark", window =>
        {
            var grid = view.FindControl<DataGrid>(onTheMap ? "DeviceListGrid" : "DevicesGrid")!;
            var items = onTheMap ? map.ListView : page.DevicesView;
            grid.ScrollIntoView(items[150], null);
            Settle(window);
            var before = RowsInSight(grid);
            Assert.Contains("sw-250", before);

            host.Fleet[^1].Status = !somethingChanged;
            host.Poll();
            Settle(window);
            var after = RowsInSight(grid);
            Assert.Contains("sw-250", after);
            if (!somethingChanged)
            {
                Assert.Equal(before, after);
            }
        });
    }

    private static List<string> RowsInSight(DataGrid grid) =>
        grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible).Select(r => ((DependencyItemViewModel)r.DataContext!).Name).Order().ToList();

    [AvaloniaFact]
    public void Clicking_the_filter_in_use_keeps_it_on()
    {
        using var host = new DependencyTestHost().Load();
        using var page = host.Page();
        var view = new DependenciesView { DataContext = page };
        Show(view, "Dark", window =>
        {
            var chip = view.FindControl<ToggleButton>("NoParentChip")!;
            for (var click = 0; click < 2; click++)
            {
                chip.IsChecked = !chip.IsChecked;
                Press(chip);
                Settle(window);
                Assert.True(chip.IsChecked);
                Assert.Equal(1, page.DevicesView.Count);
            }
        });
    }

    [AvaloniaFact]
    public void A_device_that_would_make_a_loop_is_greyed_out_in_the_dialog()
    {
        using var host = new DependencyTestHost().Load();
        var window = new EditParentsWindow(host.Editor(ParentChangeKind.Set, CoreA));
        ShowWindow(window, "Dark", () =>
        {
            var boxes = window.FindControl<ListBox>("OptionsList")!.GetVisualDescendants().OfType<CheckBox>().ToDictionary(b => ((ParentOptionViewModel)b.DataContext!).Name);
            Assert.False(boxes["dist"].IsEffectivelyEnabled);
            Assert.True(boxes["core-b"].IsEffectivelyEnabled);
            Assert.False(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);

            boxes["core-b"].IsChecked = true;
            Settle(window);
            Assert.True(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
            Assert.Equal("core-b, edge", string.Join(", ", window.FindControl<TextBlock>("ChosenText")!.Text!.Split(", ").Order()));
            AssertNamed(window);

            // Put back, or closing would stop to ask about the unsaved change.
            boxes["core-b"].IsChecked = false;
        });
    }

    /// <summary>A drop-down writes null, and a tick box its old value, as a row is reused for another device.</summary>
    [AvaloniaFact]
    public async Task Scrolling_the_suggestions_changes_none_of_them()
    {
        using var host = new DependencyTestHost(h =>
        {
            for (var id = 100; id < 300; id++)
            {
                h.Fleet.Add(At(id, $"ap-{id}"));
                h.Links.Add(Link(id % 2 == 0 ? AccessA : AccessB, id));
            }

            h.Links.AddRange([Link(Edge, CoreA), Link(CoreA, Dist), Link(Dist, AccessA), Link(Dist, AccessB)]);
        }).Load();
        var dialog = host.Suggester();
        await dialog.Work;
        var before = dialog.Suggestions.Select(s => (s.DeviceId, s.Choice.DeviceId, s.IsSelected)).ToList();
        Assert.True(before.Count >= 200);

        var window = new SuggestParentsWindow(dialog);
        ShowWindow(window, "Light", () =>
        {
            var grid = window.FindControl<DataGrid>("SuggestionsGrid")!;
            Assert.NotEmpty(grid.GetVisualDescendants().OfType<ComboBox>());
            foreach (var row in new[] { 60, 150, before.Count - 1, 20, 0 })
            {
                grid.ScrollIntoView(dialog.Suggestions[row], null);
                Settle(window);
                Assert.All(grid.GetVisualDescendants().OfType<ComboBox>().Where(b => b.IsEffectivelyVisible && b.DataContext is ParentSuggestionItemViewModel),
                    b => Assert.Equal(((ParentSuggestionItemViewModel)b.DataContext!).Choice, b.SelectedItem));
            }

            Assert.Equal(before, dialog.Suggestions.Select(s => (s.DeviceId, s.Choice.DeviceId, s.IsSelected)));
            AssertNamed(window);
        });
    }

    [AvaloniaTheory]
    [InlineData(1280, 800, false)]
    [InlineData(1920, 1080, true)]
    [InlineData(800, 500, false)]
    public void Every_device_on_the_map_is_in_view_and_can_be_clicked(double width, double height, bool cards)
    {
        using var host = new DependencyTestHost(h => h.Settings.DependencyMapCards = cards).Load();
        using var map = host.Map();
        var view = new DependencyMapView { DataContext = map };
        Show(view, "Dark", window =>
        {
            // Cards don't all fit in a small window until they're asked to; dots do from the start.
            if (cards)
            {
                map.FitToViewCommand.Execute(null);
                Settle(window);
            }

            var canvas = view.FindControl<DependencyMapCanvas>("MapCanvas")!;
            var buttons = view.FindControl<Border>("MapControls")!.Bounds;
            Assert.All(map.Nodes, n => Assert.True(canvas.ToScreen(n).X < buttons.Left, $"{n.Item.Name} is behind the zoom buttons"));
            foreach (var node in map.Nodes)
            {
                var at = canvas.ToScreen(node);
                Assert.True(new Rect(canvas.Bounds.Size).Contains(at), $"{node.Item.Name} is out of view");
                map.Selected = null;
                Settle(window);
                Click(window, canvas.TranslatePoint(at, window)!.Value);
                Assert.Equal(node.DeviceId, map.Selected?.DeviceId);
            }

            Assert.True(view.FindControl<Border>("SelectionCard")!.IsEffectivelyVisible);
            AssertNamed(view);
        }, width, height);
    }

    [AvaloniaFact]
    public void Choosing_cards_shows_cards_even_when_they_do_not_all_fit()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();
        var view = new DependencyMapView { DataContext = map };
        Show(view, "Dark", window =>
        {
            map.ShowsCards = true;
            Settle(window);
            var canvas = view.FindControl<DependencyMapCanvas>("MapCanvas")!;
            Assert.True(canvas.DrawsCards);
            Assert.True(new Rect(canvas.Bounds.Size).Contains(canvas.ToScreen(map.Nodes.Single(n => n.DeviceId == Edge))));

            map.FitToViewCommand.Execute(null);
            Settle(window);
            Assert.All(map.Nodes, n => Assert.True(new Rect(canvas.Bounds.Size).Contains(canvas.ToScreen(n))));
        }, 700, 480);
    }

    /// <summary>"Show on map" picks a device before the map has ever been laid out, and cards don't all fit.</summary>
    [AvaloniaFact]
    public void A_device_picked_before_the_map_is_first_shown_is_in_sight()
    {
        using var host = new DependencyTestHost(h =>
        {
            h.Settings.DependencyMapCards = true;
            for (var id = 100; id < 160; id++)
            {
                h.Fleet.Add(At(id, $"rtr-{id}"));
                h.Fleet.Add(At(id + 100, $"sw-{id}"));
                h.Parents[id] = [Edge];
                h.Parents[id + 100] = [id];
            }
        }).Load();
        using var map = host.Map();
        var view = new DependencyMapView { DataContext = map, IsVisible = false };
        Show(view, "Dark", window =>
        {
            view.IsVisible = true;
            map.Show(259);
            Settle(window);
            var canvas = view.FindControl<DependencyMapCanvas>("MapCanvas")!;
            Assert.True(canvas.DrawsCards);
            Assert.True(new Rect(canvas.Bounds.Size).Contains(canvas.ToScreen(map.SelectedNode!)));
        });
    }

    [AvaloniaFact]
    public void Fitting_the_map_leaves_the_selected_devices_card_clear()
    {
        using var host = new DependencyTestHost().Load();
        using var map = host.Map();
        var view = new DependencyMapView { DataContext = map };
        Show(view, "Dark", window =>
        {
            map.SelectedNode = map.Nodes[0];
            Settle(window);
            map.FitToViewCommand.Execute(null);
            Settle(window);

            var canvas = view.FindControl<DependencyMapCanvas>("MapCanvas")!;
            var card = view.FindControl<Border>("SelectionCard")!.Bounds;
            Assert.All(map.Nodes, n => Assert.True(canvas.ToScreen(n).X > card.Right, $"{n.Item.Name} is behind the card"));
        }, 1600, 900);
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void The_device_card_moves_up_and_down_and_keeps_the_keyboards_place(string theme)
    {
        using var host = new DependencyTestHost().Load();
        int? opened = null;
        using var card = new DeviceDependenciesViewModel(Dist, host.Dependencies, id => opened = id);
        var view = new DependencyCard { DataContext = card };
        Show(view, theme, window =>
        {
            Assert.False(view.FindControl<Button>("BackButton")!.IsEffectivelyVisible);
            Press(view.FindControl<ItemsControl>("ParentsList")!.GetVisualDescendants().OfType<Button>().First());
            Settle(window);

            Assert.Equal("core-a", card.Current.Name);
            Assert.True(view.FindControl<Border>("CurrentNode")!.IsFocused);
            Press(view.FindControl<Button>("OpenButton")!);
            Assert.Equal(CoreA, opened);

            Press(view.FindControl<Button>("BackButton")!);
            Settle(window);
            Assert.Equal("dist", card.Current.Name);
            Assert.Equal(["access-a", "access-b"], view.FindControl<ItemsControl>("ChildrenList")!.GetVisualDescendants().OfType<Button>().Select(b => ((DependencyItemViewModel)b.DataContext!).Name));
            AssertNamed(view);
        }, 420, 600);
    }

    private static IEnumerable<string?> Texts(Visual visual) => visual.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text);

    private static void Press(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (button.Command?.CanExecute(button.CommandParameter) == true)
        {
            button.Command.Execute(button.CommandParameter);
        }
    }

    private static void Click(Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    private static void AssertNamed(Visual visual) =>
        Assert.All(visual.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox or ComboBox or CheckBox && c.IsEffectivelyVisible && c.TemplatedParent is null),
            c => Assert.False(string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(c).GetName()), $"{c.GetType().Name} '{c.Name}' has no name"));

    private static void Show(Control view, string theme, Action<Window> test, double width = 1072, double height = 720)
    {
        var window = new Window { Width = width, Height = height, Content = view };
        ShowWindow(window, theme, () => test(window));
    }

    private static void ShowWindow(Window window, string theme, Action test)
    {
        window.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
        palette["BodyFont"] = palette["DisplayFont"] = palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));

        // After the styles: a control looks up its theme once, as it joins the window.
        var content = window.Content;
        window.Content = null;
        window.Content = content;
        window.Show();
        try
        {
            Settle(window);
            test();
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
