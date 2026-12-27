using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Maps;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// The custom map editor as someone uses it: pointer and keys on the map, and
/// the side panel beside it (#757, #785, #786). Synthetic maps only.
/// </summary>
public sealed class CustomMapsViewTests
{
    [AvaloniaFact]
    public void Ctrl_click_and_ctrl_a_select_several_and_dragging_one_moves_them_all()
    {
        using var shown = new Shown();
        shown.Click(shown.Node("n1"));
        shown.Click(shown.Node("n2"), RawInputModifiers.Control);
        Assert.Equal(["n1", "n2"], shown.Maps.SelectedNodeIds.Order());

        // A press and release on one of them picks just that one; a drag takes them both.
        shown.Drag(shown.Node("n1"), new Vector(0, 100));
        Assert.Equal(200, shown.Map.Nodes[0].Y);
        Assert.Equal(200, shown.Map.Nodes[1].Y);
        Assert.Equal(100, shown.Map.Nodes[2].Y);
        Assert.Equal(2, shown.Maps.SelectedNodeIds.Count);

        shown.Click(shown.Node("n1"));
        Assert.Equal(["n1"], shown.Maps.SelectedNodeIds);

        shown.Press(Key.A, RawInputModifiers.Control);
        Assert.Equal(3, shown.Maps.SelectedNodeIds.Count);
        shown.Press(Key.Delete);
        Assert.Empty(shown.Map.Nodes);
        Assert.Empty(shown.Map.Edges);
    }

    [AvaloniaFact]
    public void A_bend_is_pulled_out_dragged_and_double_clicked_away()
    {
        using var shown = new Shown(map => map.Edges[0].Waypoints.Add(new CustomMapPoint(200, 300)));
        shown.Maps.OnEdgeClicked("a");
        shown.Settle();

        shown.Drag(shown.At(200, 300), new Vector(0, 50));
        Assert.Equal(new CustomMapPoint(200, 350), Assert.Single(shown.Map.Edges[0].Waypoints));

        var spot = CustomMapRoutes.NewBendSpots(shown.Map, shown.Map.Edges[0])[0];
        shown.Click(shown.At(spot.X, spot.Y));
        Assert.Single(shown.Map.Edges[0].Waypoints); // only pulling it adds the bend

        shown.Drag(shown.At(spot.X, spot.Y), new Vector(0, 60));
        Assert.Equal(2, shown.Map.Edges[0].Waypoints.Count);
        Assert.Equal(2, shown.Named<TextBox>().Count(b => AutomationProperties.GetName(b)?.EndsWith("across") == true));

        var bend = shown.Map.Edges[0].Waypoints[1];
        shown.DoubleClick(shown.At(bend.X, bend.Y));
        Assert.Single(shown.Map.Edges[0].Waypoints);
    }

    [AvaloniaFact]
    public void Moving_between_links_never_writes_ones_settings_to_the_other()
    {
        using var shown = new Shown(map =>
        {
            var (a, b) = (map.Edges[0], map.Edges[1]);
            (a.Routing, a.Arrows, a.TextAlign, a.LineStyle, a.PortId) = (CustomMapRouting.RightAngles, CustomMapArrows.None, CustomMapTextAlign.Top, CustomMapLineStyle.Dashed, 100);
            (b.Routing, b.Arrows, b.TextAlign, b.LineStyle, b.PortId) = (CustomMapRouting.Direct, CustomMapArrows.Outwards, CustomMapTextAlign.Bottom, CustomMapLineStyle.Dotted, 200);

            // Midpoints dragged by hand, and one link the other way round: what a stray write to an end would undo.
            (a.MidX, a.MidY, b.MidX, b.MidY) = (150, 250, 250, 330);
            map.Edges.Add(new CustomMapEdge { Id = "c", Node1Id = "n2", Node2Id = "n1", MidX = 120, MidY = 40, PortId = 100 });
        });
        var before = CustomMapSerializer.Serialize(shown.Map);

        foreach (var id in new[] { "a", "b", "c", "a", "c", "b" })
        {
            shown.Maps.OnEdgeClicked(id);
            shown.Settle();
            shown.View.GetVisualDescendants().OfType<Expander>().ToList().ForEach(e => e.IsExpanded = true);
            shown.Settle();
        }

        shown.Maps.EditLinkDefaultsCommand.Execute(null);
        shown.Settle();
        shown.Maps.OnEdgeClicked("a");
        shown.Settle();
        Assert.Equal(before, CustomMapSerializer.Serialize(shown.Map));
        Assert.False(shown.Maps.IsDirty);
    }

    [AvaloniaFact]
    public void Moving_between_nodes_never_writes_ones_settings_to_the_other()
    {
        using var shown = new Shown(map =>
        {
            (map.Nodes[0].Style, map.Nodes[0].Icon) = (CustomMapNodeStyles.Icon, "firewall");
            (map.Nodes[1].Style, map.Nodes[1].Icon) = (CustomMapNodeStyles.Icon, "E753");
            map.Nodes[2].Style = CustomMapNodeStyles.Ellipse;
        });
        var before = CustomMapSerializer.Serialize(shown.Map);

        foreach (var id in new[] { "n1", "n2", "n3", "n1" })
        {
            shown.Maps.OnNodeClicked(id);
            shown.Settle();
        }

        shown.Maps.SelectAllNodes();
        shown.Settle();
        shown.Maps.EditNodeDefaultsCommand.Execute(null);
        shown.Settle();
        shown.Maps.OnNodeClicked("n2");
        shown.Settle();
        Assert.Equal(before, CustomMapSerializer.Serialize(shown.Map));
        Assert.False(shown.Maps.IsDirty);
    }

    [AvaloniaFact]
    public void Open_sections_stay_open_from_one_selection_to_the_next()
    {
        using var shown = new Shown();
        shown.Section("Legend").IsExpanded = true;
        var settings = Assert.IsType<CustomMapSettingsEditor>(shown.Maps.Editor);
        settings.LegendUsesSteps = true;
        shown.Click(shown.At(500, 300)); // empty map: the same settings, not a fresh panel
        Assert.Same(settings, shown.Maps.Editor);
        Assert.True(shown.Section("Legend").IsExpanded);

        shown.Maps.OnEdgeClicked("a");
        shown.Settle();
        Assert.True(shown.Section("Route and arrows").IsExpanded);
        shown.Section("Label").IsExpanded = true;
        shown.Section("Route and arrows").IsExpanded = false;
        shown.Maps.OnEdgeClicked("b");
        shown.Settle();
        Assert.True(shown.Section("Label").IsExpanded);
        Assert.False(shown.Section("Route and arrows").IsExpanded);

        shown.Press(Key.Escape);
        shown.Press(Key.Escape);
        Assert.True(shown.Section("Legend").IsExpanded);
        Assert.False(shown.Section("Canvas").IsExpanded);
    }

    [AvaloniaFact]
    public void A_colour_can_be_put_back_to_its_default()
    {
        using var shown = new Shown(map => map.Nodes[0].BackgroundColour = "#123456");
        shown.Maps.OnNodeClicked("n1");
        shown.Settle();
        var reset = shown.Named<Button>().Single(b => AutomationProperties.GetName(b) == "Reset Fill colour");
        Assert.True(reset.IsEnabled);
        reset.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        shown.Settle();
        Assert.Equal(shown.Map.NodeDefaults.BackgroundColour, shown.Map.Nodes[0].BackgroundColour, ignoreCase: true);
        Assert.False(reset.IsEnabled);

        // Half-typed text over the default can be cleared too.
        var box = shown.Named<TextBox>().Single(b => AutomationProperties.GetName(b) == "Fill colour");
        var colour = box.Text;
        box.Text = "#12";
        shown.Settle();
        Assert.True(reset.IsEnabled);
        reset.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        shown.Settle();
        Assert.Equal(colour, box.Text, ignoreCase: true);
        Assert.False(reset.IsEnabled);
    }

    [AvaloniaFact]
    public void A_number_out_of_range_is_put_back_on_leaving_the_box()
    {
        using var shown = new Shown();
        shown.Maps.OnNodeClicked("n1");
        shown.Settle();
        var size = shown.Named<TextBox>().Single(b => AutomationProperties.GetName(b) == "Node size");
        var was = size.Text;
        size.Focus();
        size.Text = "9999";
        shown.Canvas.Focus();
        shown.Settle();
        Assert.Equal(was, size.Text);
        Assert.Equal(was, shown.Map.Nodes[0].Size.ToString());
    }

    [AvaloniaFact]
    public void Tabbing_out_of_a_moved_legend_step_goes_on_to_its_colour()
    {
        using var shown = new Shown();
        var settings = Assert.IsType<CustomMapSettingsEditor>(shown.Maps.Editor);
        settings.LegendUsesSteps = true;
        shown.Settle();
        shown.View.GetVisualDescendants().OfType<Expander>().ToList().ForEach(e => e.IsExpanded = true);
        shown.Settle();
        var box = shown.Named<TextBox>().Single(b => AutomationProperties.GetName(b) == "From 50%, percent");
        box.Focus();
        box.Text = "120"; // past the 100% step, so the rows change places too
        shown.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        shown.Settle();
        Assert.Equal(["Unknown", "Down", "From 0%", "From 100%", "From 120%", "From 150%"], settings.LegendSteps.Select(l => l.Title));
        var focused = Assert.IsType<TextBox>(TopLevel.GetTopLevel(shown.Window)!.FocusManager!.GetFocusedElement());
        Assert.Equal("From 120% colour", AutomationProperties.GetName(focused));
        Assert.True(focused.IsAttachedToVisualTree());
    }

    [AvaloniaFact]
    public void A_map_name_left_blank_is_put_back()
    {
        using var shown = new Shown();
        var name = shown.Named<TextBox>().Single(b => AutomationProperties.GetName(b) == "Map name");
        name.Focus();
        name.Text = string.Empty;
        shown.Canvas.Focus();
        shown.Settle();
        Assert.Equal("Synthetic", name.Text);

        name.Focus();
        name.Text = "Renamed";
        shown.Canvas.Focus();
        Assert.Equal("Renamed", name.Text);
    }

    [AvaloniaTheory]
    [InlineData("n1")]
    [InlineData("a")]
    [InlineData("all")]
    [InlineData("node defaults")]
    [InlineData("link defaults")]
    [InlineData("settings")]
    public void Every_control_in_the_panel_has_a_name(string what)
    {
        using var shown = new Shown(map => map.Edges[0].Waypoints.Add(new CustomMapPoint(200, 300)));
        switch (what)
        {
            case "n1": shown.Maps.OnNodeClicked(what); break;
            case "a": shown.Maps.OnEdgeClicked(what); break;
            case "all": shown.Maps.SelectAllNodes(); break;
            case "node defaults": shown.Maps.EditNodeDefaultsCommand.Execute(null); break;
            case "link defaults": shown.Maps.EditLinkDefaultsCommand.Execute(null); break;
            default: Assert.IsType<CustomMapSettingsEditor>(shown.Maps.Editor).LegendUsesSteps = true; break;
        }

        shown.Settle();
        shown.View.GetVisualDescendants().OfType<Expander>().ToList().ForEach(e => e.IsExpanded = true);
        shown.Settle();

        var controls = shown.View.GetVisualDescendants().OfType<Control>()
            .Where(c => c is TextBox or ComboBox or AutoCompleteBox or Button or CheckBox or RadioButton && c.IsEffectivelyVisible && c.TemplatedParent is null)
            .ToList();
        Assert.NotEmpty(controls);
        Assert.All(controls, c => Assert.False(string.IsNullOrWhiteSpace(NameOf(c)), $"{c.GetType().Name} {c.Name} has no name"));
    }

    private static string? NameOf(Control control) =>
        ControlAutomationPeer.CreatePeerForElement(control).GetName() is { Length: > 0 } name
            ? name
            : control.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text))?.Text;

    [AvaloniaFact]
    public void Every_icon_on_offer_can_be_drawn()
    {
        Assert.Equal(CustomMapIcons.All.Select(i => i.Value).Order(), CustomMapSymbols.Names.Order());
        Assert.All(CustomMapIcons.All, icon => Assert.NotNull(CustomMapSymbols.Create(icon.Value, Brushes.Black)));
        Assert.NotNull(CustomMapSymbols.Create("E839", Brushes.Black));
        Assert.NotNull(CustomMapSymbols.Create(null, Brushes.Black));
    }

    [AvaloniaTheory]
    [InlineData("firewall")]
    [InlineData("dish")]
    public void A_symbol_lands_where_its_node_is(string icon)
    {
        var box = new Rect(700, 400, 60, 60);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            CustomMapSymbols.Draw(context, CustomMapSymbols.Create(icon, Brushes.Black), box);
        }

        var landed = drawing.GetBounds();
        Assert.True(landed.Width > 40 && box.Inflate(5).Contains(landed), $"Landed at {landed}");
    }

    private sealed class Shown : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "dashynms-map-view-" + Guid.NewGuid().ToString("N"));
        private readonly AlertMonitor _alerts;
        private readonly DeviceMonitor _devices;

        public Shown(Action<CustomMapDocument>? change = null)
        {
            var settings = new AppSettings();
            var settingsStore = Proxy<ISettingsStore>((method, _) => method.Name == "get_Current" ? settings : null);
            var session = Proxy<ISessionService>((method, _) => method.Name == "get_IsConnected" ? true : null);
            var activity = Proxy<IAppActivity>((_, _) => null);
            var cache = Proxy<IDeviceCache>((method, _) => method.Name == "get_All" ? Array.Empty<Device>() : null);
            var ports = Proxy<IPortsApi>((method, args) => method.Name switch
            {
                nameof(IPortsApi.ListForDeviceAsync) => Task.FromResult<IReadOnlyList<Port>>([PortOn((int)args![0]!)]),
                nameof(IPortsApi.GetAsync) => Task.FromResult<Port?>(PortOn((int)args![0]! / 100)),
                _ => null,
            });
            var client = Proxy<ILibreNmsClient>((method, _) => method.Name == "get_Ports" ? ports : null);
            var store = new CustomMapStore(_folder, NullLogger<CustomMapStore>.Instance);
            _alerts = new AlertMonitor(client, session, settingsStore, Proxy<INotificationStateStore>((_, _) => null), cache, NullLogger<AlertMonitor>.Instance);
            _devices = new DeviceMonitor(client, session, settingsStore, cache, _alerts, activity, NullLogger<DeviceMonitor>.Instance);
            Maps = new CustomMapsViewModel(store, new CustomMapLiveSource(_devices, session), client, Proxy<IMapTiles>((_, _) => null), session, settingsStore,
                Proxy<IWindowService>((method, _) => method.Name == nameof(IWindowService.Confirm) ? true : null), new DashboardLayoutService(settingsStore), NullLogger<CustomMapsViewModel>.Instance);

            var map = new CustomMapDocument { Id = "synthetic", Name = "Synthetic", Width = 600, Height = 400, NodeAlign = 10 };
            for (var i = 1; i <= 3; i++)
            {
                map.Nodes.Add(new CustomMapNode { Id = $"n{i}", Label = $"sw{i}", DeviceId = i, X = i * 100, Y = 100 });
            }

            map.Edges.Add(new CustomMapEdge { Id = "a", Node1Id = "n1", Node2Id = "n2", MidX = 150, MidY = 100 });
            map.Edges.Add(new CustomMapEdge { Id = "b", Node1Id = "n2", Node2Id = "n3", MidX = 250, MidY = 100 });
            change?.Invoke(map);
            store.Save(map);

            View = new CustomMapsView { DataContext = Maps };
            Window = new Window { Width = 1280, Height = 800, RequestedThemeVariant = ThemeVariant.Dark, Content = View };
            var palette = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));
            palette["BodyFont"] = palette["DisplayFont"] = palette["MonoFont"] = FontFamily.Default;
            Window.Resources.MergedDictionaries.Add(palette);
            Window.Styles.Add((Styles)AvaloniaXamlLoader.Load(new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml")));
            Window.Show();
            Maps.RefreshAsync();
            Maps.EditMap(map.Id);
            Settle();
            Canvas.ActualSize();
            Settle();
            Assert.True(Maps.IsEditing);
        }

        public CustomMapsViewModel Maps { get; }

        public CustomMapDocument Map => Maps.Map!;

        public CustomMapsView View { get; }

        public Window Window { get; }

        public CustomMapCanvas Canvas => View.FindControl<CustomMapCanvas>("MapCanvas")!;

        public IEnumerable<T> Named<T>() where T : Control => View.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);

        public Expander Section(string header) => Named<Expander>().Single(e => Equals(e.Header, header));

        public Point Node(string id) => Canvas.TranslatePoint(Canvas.ScreenPointOf(id)!.Value, Window)!.Value;

        /// <summary>A place on the map, in the window: the map is at actual size, so one node gives the offset.</summary>
        public Point At(double x, double y)
        {
            var node = Map.Nodes[0];
            return Node(node.Id) + new Vector(x - node.X, y - node.Y);
        }

        public void Settle()
        {
            for (var i = 0; i < 2; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        /// <summary>One click, never the second half of a double-click with the last one.</summary>
        public void Click(Point at, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            BreakDoubleClick();
            Window.MouseMove(at);
            Window.MouseDown(at, MouseButton.Left, modifiers);
            Window.MouseUp(at, MouseButton.Left, modifiers);
            Settle();
        }

        public void DoubleClick(Point at)
        {
            Click(at);
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Settle();
        }

        public void Drag(Point from, Vector by)
        {
            BreakDoubleClick();
            Window.MouseDown(from, MouseButton.Left);
            Window.MouseMove(from + (by / 2), RawInputModifiers.LeftMouseButton);
            Window.MouseMove(from + by, RawInputModifiers.LeftMouseButton);
            Window.MouseUp(from + by, MouseButton.Left);
            Settle();
        }

        /// <summary>A press of another button resets the click count, whatever the time between clicks.</summary>
        private void BreakDoubleClick()
        {
            Window.MouseDown(new Point(2, 2), MouseButton.Middle);
            Window.MouseUp(new Point(2, 2), MouseButton.Middle);
        }

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Canvas.Focus();
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Settle();
        }

        public void Dispose()
        {
            Window.Close();
            Maps.Dispose();
            _devices.Dispose();
            _alerts.Dispose();
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        private static Port PortOn(int deviceId) => new() { PortId = deviceId * 100, DeviceId = deviceId, IfName = $"ge-0/0/{deviceId}", IfSpeed = 1_000_000_000, IfOperStatus = "up", IfAdminStatus = "up" };
    }

    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)proxy).Handler = handler;
        return proxy;
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Handler(targetMethod!, args);
            return result is null && targetMethod!.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : result ?? (targetMethod!.ReturnType == typeof(Task) ? Task.CompletedTask : null);
        }
    }
}
