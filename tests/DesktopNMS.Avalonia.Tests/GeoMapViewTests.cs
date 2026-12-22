using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Presentation.Tests;
using DesktopNMS.Views.Maps;
using Xunit;
using Location = DesktopNMS.Core.Models.Location;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>The Geographical map fits, names and lists every location (#689).</summary>
public sealed class GeoMapViewTests
{
    [AvaloniaTheory]
    [InlineData(1280, 800)]
    [InlineData(1920, 1080)]
    [InlineData(800, 500)]
    public void Every_pin_is_in_view_on_open_and_after_a_resize(double width, double height)
    {
        using var shown = new Shown(width, height);
        shown.AssertEveryPinInView();

        shown.Window.Width = width * 0.8;
        shown.Window.Height = height * 0.8;
        shown.Settle();
        shown.AssertEveryPinInView();
    }

    [AvaloniaFact]
    public void Sites_across_the_world_all_fit()
    {
        using var shown = new Shown(1100, 520, host =>
        {
            host.Locations[0] = new Location { Id = 1, Name = "Tromso", Latitude = 69.6, Longitude = 18.9 };
            host.Locations[1] = new Location { Id = 2, Name = "Auckland", Latitude = -36.8, Longitude = 174.7 };
            host.Locations[2] = new Location { Id = 3, Name = "Punta-Arenas", Latitude = -53.1, Longitude = -70.9 };
        });

        Assert.Equal(3, shown.Pins.Count);
        shown.AssertEveryPinInView();
    }

    [AvaloniaTheory]
    [InlineData(1072, 720, -18.1, 178.4)]
    [InlineData(1072, 720, -36.8, 174.7)]
    [InlineData(1864, 1000, -18.1, 178.4)]
    [InlineData(1072, 720, 21.3, -179.5)]
    public void A_site_at_the_edge_of_the_world_is_in_view_with_its_name(double width, double height, double latitude, double longitude)
    {
        using var shown = new Shown(width, height, host =>
        {
            host.Fleet.RemoveAll(d => d.LocationId == 3);
            host.Locations[1] = new Location { Id = 2, Name = "Far-Away-Island-Site", Latitude = latitude, Longitude = longitude };
        });

        shown.AssertEveryPinInView();
        var pin = shown.Pin("Far-Away-Island-Site");
        Assert.True(new Rect(shown.Canvas.Bounds.Size).Contains(pin.LabelBounds(pin.Label).Translate((Vector)shown.Centre(pin))));
    }

    [AvaloniaFact]
    public void Dragging_a_map_fitted_past_the_edge_of_the_world_does_not_make_it_jump()
    {
        using var shown = new Shown(1072, 720, host =>
        {
            host.Fleet.RemoveAll(d => d.LocationId == 3);
            host.Locations[1] = new Location { Id = 2, Name = "Far-Away-Island-Site", Latitude = -18.1, Longitude = 178.4 };
        });
        var before = shown.Centre(shown.Pin("Far-Away-Island-Site"));

        var window = TopLevel.GetTopLevel(shown.Canvas)!;
        var start = shown.Canvas.TranslatePoint(new Point(shown.Canvas.Bounds.Width / 2, 30), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(10, 0));
        window.MouseUp(start + new Point(10, 0), MouseButton.Left);
        shown.Settle();

        var after = shown.Centre(shown.Pin("Far-Away-Island-Site"));
        Assert.Equal(before.X + 10, after.X, 1.0);
        Assert.Equal(before.Y, after.Y, 1.0);
    }

    [AvaloniaTheory]
    [InlineData(-74.0, 0)]
    [InlineData(74.0, 0)]
    [InlineData(-179.9999, 80)]
    [InlineData(179.9999, 140)]
    public void Zooming_out_from_a_single_site_leaves_no_blank_map_beyond_what_its_name_needs(double longitude, double allowed)
    {
        using var shown = new Shown(1072, 720, host =>
        {
            host.Fleet.RemoveAll(d => d.LocationId != 2);
            host.Locations[1] = new Location { Id = 2, Name = "Only-Site", Latitude = 40.7, Longitude = longitude };
        });
        for (var i = 0; i < 20; i++)
        {
            shown.Canvas.ZoomOut();
        }

        shown.Settle();

        // Fully zoomed out, the world only just covers the map, less the allowance.
        var size = shown.Canvas.Bounds.Size;
        var world = Math.Max(size.Width - allowed, size.Height);
        var left = shown.Centre(Assert.Single(shown.Pins)).X - ((longitude + 180) / 360 * world);
        Assert.True(left <= allowed + 3, $"{left} px blank on the left");
        Assert.True(size.Width - (left + world) <= allowed + 3, $"{size.Width - left - world} px blank on the right");
    }

    [AvaloniaFact]
    public void Widening_a_moved_map_leaves_no_more_blank_than_the_fit_did()
    {
        using var shown = new Shown(1072, 500, host =>
        {
            host.Fleet.RemoveAll(d => d.LocationId == 3);
            host.Locations[0] = new Location { Id = 1, Name = "West-End", Latitude = 0, Longitude = -179 };
            host.Locations[1] = new Location { Id = 2, Name = "East-End", Latitude = 0, Longitude = 179 };
        });
        var fitted = Blank();
        shown.Canvas.ZoomIn();
        shown.Window.Width = 1824;
        shown.Settle();
        Assert.True(shown.Canvas.Bounds.Width > 1400);
        shown.Canvas.ZoomOut();
        shown.Settle();
        Assert.InRange(Blank(), 0, fitted + 1);

        double Blank()
        {
            var west = shown.Centre(shown.Pin("West-End")).X;
            var world = (shown.Centre(shown.Pin("East-End")).X - west) * 360 / 358;
            return shown.Canvas.Bounds.Width - world;
        }
    }

    [AvaloniaFact]
    public void Choosing_a_new_site_at_the_edge_of_the_world_shows_its_whole_pin()
    {
        using var shown = new Shown(setUp: host =>
        {
            host.Fleet.RemoveAll(d => d.LocationId == 3);
            host.Locations[2] = new Location { Id = 3, Name = "New-Island-Site", Latitude = -18.1, Longitude = 179.9999 };
        });
        shown.Canvas.ZoomOut();
        shown.Host.Fleet.Add(GeoMapTestHost.At(9, "island-sw-01", 3));
        shown.Host.Poll();
        shown.Settle();

        shown.Host.Map.SelectLocationCommand.Execute(shown.Host.Map.Pins.Single(p => p.Name == "New-Island-Site"));
        shown.Settle();

        var pin = shown.Centre(shown.Pin("New-Island-Site"));
        Assert.InRange(pin.X, 39, shown.Canvas.Bounds.Width - 39);
        Assert.InRange(pin.Y, 39, shown.Canvas.Bounds.Height - 39);
    }

    [AvaloniaFact]
    public void A_poll_leaves_a_moved_map_alone_and_reopening_fits_it_again()
    {
        using var shown = new Shown();
        shown.Canvas.ZoomIn();
        shown.Canvas.ZoomIn();
        shown.Canvas.ZoomIn();
        shown.Settle();
        var moved = shown.Pins.Select(shown.Centre).ToList();
        Assert.Contains(moved, p => !new Rect(shown.Canvas.Bounds.Size).Contains(p));

        shown.Host.Fleet[4] = GeoMapTestHost.At(5, "warehouse-sw-01", 3, up: false);
        shown.Host.Poll();
        shown.Settle();
        Assert.Equal(moved, shown.Pins.Select(shown.Centre));

        shown.Host.Map.OnShown();
        shown.Settle();
        shown.AssertEveryPinInView();
    }

    [AvaloniaFact]
    public void Pins_are_announced_and_can_be_pressed_by_assistive_technology()
    {
        using var shown = new Shown();
        var peers = ControlAutomationPeer.CreatePeerForElement(shown.Canvas).GetChildren();

        Assert.Equal(["Branch-North, 2 devices, 1 down", "HQ-DC1, 2 devices", "Warehouse-1, 1 device"], peers.Select(p => p.GetName()).Order());
        Assert.All(peers, p => Assert.Equal(AutomationControlType.Button, p.GetAutomationControlType()));

        ((IInvokeProvider)peers.Single(p => p.GetName().StartsWith("Branch", StringComparison.Ordinal))).Invoke();
        shown.Settle();
        Assert.Equal("Branch-North", shown.Host.Map.SelectionTitle);
    }

    [AvaloniaFact]
    public void Every_button_and_box_has_a_name_in_both_panels()
    {
        using var shown = new Shown(setUp: host => host.Fleet.Add(GeoMapTestHost.At(6, "store-sw-01", 4)));
        shown.AssertNamed();

        shown.Host.Map.SelectLocationCommand.Execute(shown.Host.Map.ListedPins[0]);
        shown.Settle();
        shown.AssertNamed();
        Assert.True(shown.View.FindControl<Border>("UnplacedNotice")!.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Clicking_a_pin_opens_its_devices_and_clicking_the_map_goes_back()
    {
        using var shown = new Shown();
        var pin = shown.Pin("Warehouse-1");

        shown.Click(shown.Centre(pin));
        Assert.Equal("Warehouse-1", shown.Host.Map.SelectionTitle);

        shown.Click(new Point(30, 30));
        Assert.False(shown.Host.Map.HasSelection);
    }

    [AvaloniaFact]
    public void The_keyboard_moves_between_pins_and_opens_one()
    {
        using var shown = new Shown();
        shown.Pin("HQ-DC1").Focus(NavigationMethod.Tab);

        shown.Press(Key.Up);
        Assert.True(shown.Pin("Branch-North").IsFocused || shown.Pin("Warehouse-1").IsFocused);

        // Page Down goes round all of them, wherever they are.
        var visited = new HashSet<string>();
        for (var i = 0; i < 3; i++)
        {
            shown.Press(Key.PageDown);
            visited.Add(shown.Pins.Single(p => p.IsFocused).LabelText);
        }

        Assert.Equal(3, visited.Count);

        shown.Press(Key.Enter);
        Assert.Equal(shown.Pins.Single(p => p.IsFocused).LabelText, shown.Host.Map.SelectionTitle);
        shown.Press(Key.Escape);
        Assert.False(shown.Host.Map.HasSelection);
    }

    [AvaloniaFact]
    public void Opening_a_location_from_the_list_and_going_back_keeps_the_keyboard_focus()
    {
        using var shown = new Shown();
        Button Row() => shown.View.FindControl<ItemsControl>("LocationList")!.GetVisualDescendants().OfType<Button>().First();

        Row().Focus(NavigationMethod.Tab);
        shown.Press(Key.Enter);
        Assert.True(shown.View.FindControl<Button>("BackButton")!.IsFocused);

        shown.Press(Key.Enter);
        Assert.False(shown.Host.Map.HasSelection);
        Assert.True(Row().IsFocused);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_poll_with_news_keeps_the_keyboard_focus_on_the_same_row(bool drilledIn)
    {
        using var shown = new Shown();
        if (drilledIn)
        {
            shown.Host.Map.SelectLocationCommand.Execute(shown.Host.Map.ListedPins[0]);
            shown.Settle();
        }

        Button? Row(string name) => shown.View.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b)?.StartsWith(name, StringComparison.Ordinal) == true && b is not GeoMapPin);
        var name = drilledIn ? "north-core-01" : "HQ-DC1";
        var before = Row(name)!;
        before.Focus(NavigationMethod.Tab);

        shown.Host.Fleet[2] = GeoMapTestHost.At(3, "north-core-01", 2, up: false);
        shown.Host.Fleet[0] = GeoMapTestHost.At(1, "hq-core-01", 1, up: false);
        shown.Host.Poll();
        shown.Settle();

        Assert.NotSame(before, Row(name));
        Assert.True(Row(name)!.IsFocused);
    }

    [AvaloniaFact]
    public void Long_names_are_shortened_to_stay_on_the_map_and_off_the_cards()
    {
        using var shown = new Shown(setUp: host =>
        {
            for (var i = 0; i < 3; i++)
            {
                var location = host.Locations[i];
                host.Locations[i] = new Location { Id = location.Id, Name = $"{location.Name}, 100 Example Business Park, Exampletown", Latitude = location.Latitude, Longitude = location.Longitude };
            }
        });

        var cards = shown.View.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("floatingCard") && b.IsEffectivelyVisible)
            .Select(b => new Rect(b.TranslatePoint(default, shown.Canvas)!.Value, b.Bounds.Size)).ToList();
        Assert.Equal(2, cards.Count);
        Assert.All(shown.Pins.Where(p => p.Label != GeoPinLabel.Hidden), p =>
        {
            var label = p.LabelBounds(p.Label).Translate((Vector)shown.Centre(p));
            Assert.True(new Rect(shown.Canvas.Bounds.Size).Contains(label), $"{label} is cut off");
            Assert.DoesNotContain(cards, c => c.Intersects(label));
            Assert.Equal(p.LabelText, ToolTip.GetTip(p));
        });
    }

    [AvaloniaFact]
    public void Locations_too_close_to_separate_share_a_pin_naming_them_both()
    {
        using var shown = new Shown(setUp: host =>
            host.Locations[2] = new Location { Id = 3, Name = "Warehouse-1", Latitude = 53.801, Longitude = -1.551 });

        var merged = Assert.Single(shown.Pins, p => p.Pins.Count == 2);
        Assert.Equal("2 locations: Branch-North, Warehouse-1, 3 devices, 1 down", AutomationProperties.GetName(merged));
        Assert.Equal("2 locations", merged.LabelText);

        shown.Click(shown.Centre(merged));
        Assert.Equal("2 locations", shown.Host.Map.SelectionTitle);
        Assert.True(shown.Host.Map.IsMergedSelection);
    }

    [AvaloniaFact]
    public void Pin_names_never_overlap()
    {
        using var shown = new Shown(setUp: host =>
        {
            for (var i = 0; i < 12; i++)
            {
                host.Locations.Add(new Location { Id = 10 + i, Name = $"Neighbouring-Site-{i}", Latitude = 52 + (i % 4 * 0.25), Longitude = -1 - (i / 4 * 0.4) });
                host.Fleet.Add(GeoMapTestHost.At(100 + i, $"site-sw-{i}", 10 + i));
            }
        });

        var labels = shown.Pins.Where(p => p.Label != GeoPinLabel.Hidden)
            .Select(p => p.LabelBounds(p.Label).Translate((Vector)shown.Centre(p))).ToList();
        Assert.NotEmpty(labels);
        Assert.All(shown.Pins, p => Assert.False(p.ClipToBounds, "a pin's name is drawn outside its bounds"));
        Assert.All(labels, a => Assert.DoesNotContain(labels, b => a != b && a.Intersects(b)));
    }

    [AvaloniaTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void No_text_is_below_12_px(string theme)
    {
        using var shown = new Shown(theme: theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        Assert.All(shown.View.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)),
            t => Assert.True(t.FontSize >= 12, $"'{t.Text}' is {t.FontSize} px"));
    }

    /// <summary>The view in a themed window, laid out as beside the expanded navigation rail.</summary>
    private sealed class Shown : IDisposable
    {
        public Shown(double width = 1072, double height = 720, Action<GeoMapTestHost>? setUp = null, ThemeVariant? theme = null)
        {
            setUp?.Invoke(Host);
            View = new GeoMapView { DataContext = Host.Map };
            Window = new Window { Width = width, Height = height, RequestedThemeVariant = theme ?? ThemeVariant.Dark, Content = View };
            var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
            palette["BodyFont"] = palette["DisplayFont"] = palette["MonoFont"] = FontFamily.Default;
            Window.Resources.MergedDictionaries.Add(palette);
            Window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
            Window.Show();
            Host.Load();
            Settle();
        }

        public GeoMapTestHost Host { get; } = new();

        public GeoMapView View { get; }

        public Window Window { get; }

        public GeoMapCanvas Canvas => View.FindControl<GeoMapCanvas>("MapCanvas")!;

        public IReadOnlyList<GeoMapPin> Pins => Canvas.Markers;

        public GeoMapPin Pin(string name) => Pins.Single(p => p.LabelText == name);

        /// <summary>A pin's centre on the canvas, as actually laid out.</summary>
        public Point Centre(GeoMapPin pin) => pin.Bounds.Center;

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        public void Click(Point onCanvas)
        {
            var point = Canvas.TranslatePoint(onCanvas, Window)!.Value;
            Window.MouseMove(point);
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            Settle();
        }

        public void Press(Key key)
        {
            Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Settle();
        }

        public void AssertEveryPinInView()
        {
            var view = new Rect(Canvas.Bounds.Size);
            Assert.NotEmpty(Pins);
            Assert.All(Pins, p => Assert.True(view.Contains(p.Bounds), $"{p.LabelText} at {p.Bounds} is outside {view}"));
        }

        public void AssertNamed()
        {
            Assert.All(View.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox or ComboBox && c.IsEffectivelyVisible && c.TemplatedParent is null),
                c => Assert.False(string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(c).GetName()), $"{c.GetType().Name} '{c.Name}' has no name"));
        }

        public void Dispose()
        {
            Window.Close();
            Host.Dispose();
        }
    }
}
