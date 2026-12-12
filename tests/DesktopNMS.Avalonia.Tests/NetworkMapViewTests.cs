using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Maps;
using Xunit;

namespace DesktopNMS.Avalonia.Tests;

/// <summary>
/// Headless UI and layout tests for #675: alerting-first collision-hidden map
/// labels, fixed status and link legend, named top-right map controls, hover
/// card, keyboard navigation, accessible Map | List view toggle, and the 12 px
/// typography floor.
/// </summary>
public sealed class NetworkMapViewTests
{
    private static ResourceDictionary LoadPalette()
        => (ResourceDictionary)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Palette.axaml"));

    private static Styles LoadStyles()
        => (Styles)AvaloniaXamlLoader.Load(
            new Uri("avares://DesktopNMS.Avalonia.Tests/Themes/Styles.axaml"));

    private static Window HostWithTheme(Control content, double width = 1280, double height = 800, ThemeVariant? variant = null)
    {
        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = variant ?? ThemeVariant.Dark,
            Content = content,
        };
        var palette = LoadPalette();
        palette["BodyFont"] = FontFamily.Default;
        palette["DisplayFont"] = FontFamily.Default;
        palette["MonoFont"] = FontFamily.Default;
        window.Resources.MergedDictionaries.Add(palette);
        window.Styles.Add(LoadStyles());
        return window;
    }

    [Fact]
    public void SelectNonOverlappingLabels_hides_lower_priority_collisions_and_keeps_all_disjoint()
    {
        var alerting = new MapNode(1) { Name = "access-sw-14", State = DeviceState.Down };
        var healthyNear = new MapNode(2) { Name = "access-sw-15", State = DeviceState.Up };
        var healthyFar = new MapNode(3) { Name = "core-sw-01", State = DeviceState.Up };

        var candidates = new List<NetworkMapCanvas.LabelCandidate>
        {
            new(alerting, new Rect(100, 100, 90, 16), new Rect(96, 98, 98, 20), Emphasise: true),
            new(healthyNear, new Rect(110, 104, 90, 16), new Rect(106, 102, 98, 20), Emphasise: false),
            new(healthyFar, new Rect(320, 100, 80, 16), new Rect(316, 98, 88, 20), Emphasise: false),
        };

        var visible = NetworkMapCanvas.SelectNonOverlappingLabels(candidates);

        Assert.Equal(2, visible.Count);
        Assert.Same(alerting, visible[0].Node);
        Assert.Same(healthyFar, visible[1].Node);
        Assert.False(visible[0].Bounds.Intersects(visible[1].Bounds));
    }

    [AvaloniaFact]
    public void Canvas_labels_only_alerting_nodes_below_100_percent_and_never_overlaps_labels()
    {
        var down = new MapNode(1) { Name = "rtr-wan-02", State = DeviceState.Down, X = 0, Y = 0, ConnectionCount = 2 };
        var upClose = new MapNode(2) { Name = "dist-sw-01", State = DeviceState.Up, X = 12, Y = 4, ConnectionCount = 3 };
        var upFar = new MapNode(3) { Name = "core-sw-01", State = DeviceState.Up, X = 320, Y = 0, ConnectionCount = 5 };

        var canvas = new NetworkMapCanvas
        {
            Width = 900,
            Height = 600,
            Nodes = new[] { down, upClose, upFar },
            Edges = Array.Empty<MapEdge>(),
        };

        var window = HostWithTheme(canvas, 900, 600);
        window.Show();
        try
        {
            canvas.SetZoom(0.6);
            canvas.InvalidateVisual();
            using var bitmapZoomedOut = new RenderTargetBitmap(new PixelSize(900, 600));
            bitmapZoomedOut.Render(canvas);

            // Below 100%, only alerting (Down) nodes are labelled.
            var zoomedOutNodes = canvas.LastRenderedLabels.Select(l => l.Node).ToList();
            Assert.Contains(down, zoomedOutNodes);
            Assert.DoesNotContain(upClose, zoomedOutNodes);
            Assert.DoesNotContain(upFar, zoomedOutNodes);

            // At 100%, healthy far node is labelled too, while colliding close node is hidden.
            canvas.SetZoom(1.0);
            using var bitmapFull = new RenderTargetBitmap(new PixelSize(900, 600));
            bitmapFull.Render(canvas);

            var fullLabels = canvas.LastRenderedLabels;
            Assert.Contains(fullLabels, l => ReferenceEquals(l.Node, down));
            Assert.Contains(fullLabels, l => ReferenceEquals(l.Node, upFar));
            Assert.DoesNotContain(fullLabels, l => ReferenceEquals(l.Node, upClose));

            for (var i = 0; i < fullLabels.Count; i++)
            {
                for (var j = i + 1; j < fullLabels.Count; j++)
                {
                    Assert.False(fullLabels[i].Bounds.Intersects(fullLabels[j].Bounds),
                        $"Labels '{fullLabels[i].Node.Name}' and '{fullLabels[j].Node.Name}' overlapped.");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Keyboard_navigation_starts_on_alerting_node_and_reaches_every_node()
    {
        var upLeft = new MapNode(1) { Name = "ap-lobby-03", State = DeviceState.Up, X = 0, Y = 0, ConnectionCount = 1 };
        var downMid = new MapNode(2) { Name = "access-sw-14", State = DeviceState.Down, X = 120, Y = 0, ConnectionCount = 2 };
        var upRight = new MapNode(3) { Name = "fw-edge-01", State = DeviceState.Up, X = 260, Y = 0, ConnectionCount = 3 };
        var nodes = new[] { upLeft, downMid, upRight };

        // With no selection, arrow navigation starts on the alerting node.
        var first = NetworkMapCanvas.FindNextNodeByKey(nodes, null, Key.Right);
        Assert.Same(downMid, first);

        // Right moves to the node to the right; Left moves back, then to the left node.
        Assert.Same(upRight, NetworkMapCanvas.FindNextNodeByKey(nodes, downMid, Key.Right));
        Assert.Same(upLeft, NetworkMapCanvas.FindNextNodeByKey(nodes, downMid, Key.Left));

        // At the right edge, Right wraps deterministically rather than getting stuck.
        var wrapped = NetworkMapCanvas.FindNextNodeByKey(nodes, upRight, Key.Right);
        Assert.NotNull(wrapped);
        Assert.NotSame(upRight, wrapped);
    }

    [Fact]
    public void Sequential_keyboard_traversal_reaches_every_node_in_any_layout()
    {
        var nodes = new[]
        {
            new MapNode(1) { Name = "A", State = DeviceState.Up, X = 80, Y = 240, ConnectionCount = 2 },
            new MapNode(2) { Name = "B", State = DeviceState.Up, X = 160, Y = 80, ConnectionCount = 2 },
            new MapNode(3) { Name = "C", State = DeviceState.Up, X = 320, Y = 320, ConnectionCount = 2 },
            new MapNode(4) { Name = "D", State = DeviceState.Up, X = 80, Y = 0, ConnectionCount = 2 },
            new MapNode(5) { Name = "E", State = DeviceState.Up, X = 320, Y = 0, ConnectionCount = 2 },
        };

        var visited = new HashSet<MapNode>();
        MapNode? current = null;
        for (var i = 0; i < nodes.Length; i++)
        {
            current = NetworkMapCanvas.FindSequentialNode(nodes, current, step: 1);
            Assert.NotNull(current);
            visited.Add(current);
        }

        Assert.Equal(nodes.Length, visited.Count);
    }

    [Fact]
    public void MapNode_notifies_status_properties_when_state_updates_in_place()
    {
        var node = new MapNode(1) { Name = "core-sw-01", State = DeviceState.Up };
        var changed = new List<string?>();
        node.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        node.State = DeviceState.Down;

        Assert.Contains(nameof(MapNode.State), changed);
        Assert.Contains(nameof(MapNode.StateText), changed);
        Assert.Contains(nameof(MapNode.IsUp), changed);
        Assert.Contains(nameof(MapNode.IsDown), changed);
        Assert.Equal("Down", node.StateText);
    }

    [AvaloniaFact]
    public void Canvas_does_not_raise_ZoomChanged_synchronously_during_colliding_or_empty_render()
    {
        var n1 = new MapNode(1) { Name = "core-sw-01", State = DeviceState.Up, X = 0, Y = 0, ConnectionCount = 3 };
        var n2 = new MapNode(2) { Name = "core-sw-02", State = DeviceState.Up, X = 5, Y = 2, ConnectionCount = 2 };

        var canvas = new NetworkMapCanvas
        {
            Width = 800,
            Height = 600,
            Nodes = new[] { n1, n2 },
            Edges = Array.Empty<MapEdge>(),
        };

        var inRender = false;
        var raisedDuringRender = false;
        var raisedCount = 0;
        canvas.ZoomChanged += (_, _) =>
        {
            raisedCount++;
            if (inRender)
            {
                raisedDuringRender = true;
            }
        };

        var window = HostWithTheme(canvas, 800, 600);
        window.Show();
        try
        {
            canvas.SetZoom(1.0);
            raisedCount = 0;

            using (var bitmap = new RenderTargetBitmap(new PixelSize(800, 600)))
            {
                inRender = true;
                bitmap.Render(canvas);
                inRender = false;
            }

            Assert.False(raisedDuringRender, "ZoomChanged must never fire synchronously inside Render.");
            Assert.Equal(0, raisedCount);
            Assert.Equal(1, canvas.HiddenLabelCount);

            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, raisedCount);

            // Clearing nodes resets HiddenLabelCount without firing synchronously inside Render.
            raisedCount = 0;
            canvas.Nodes = Array.Empty<MapNode>();
            using (var emptyBitmap = new RenderTargetBitmap(new PixelSize(800, 600)))
            {
                inRender = true;
                emptyBitmap.Render(canvas);
                inRender = false;
            }

            Assert.False(raisedDuringRender, "Empty render reset must never fire ZoomChanged synchronously inside Render.");
            Assert.Equal(0, raisedCount);
            Assert.Equal(0, canvas.HiddenLabelCount);

            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, raisedCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Canvas_focus_border_shows_only_for_keyboard_focus_not_pointer_clicks()
    {
        var other = new Button { Content = "Other" };
        var canvas = new NetworkMapCanvas { Width = 600, Height = 400 };
        var panel = new StackPanel { Children = { other, canvas } };
        var window = HostWithTheme(panel, 600, 500);
        window.Show();
        try
        {
            canvas.Focus(NavigationMethod.Pointer);
            Assert.True(canvas.IsFocused);
            Assert.False(canvas.IsKeyboardFocused);

            other.Focus(NavigationMethod.Pointer);
            canvas.Focus(NavigationMethod.Tab);
            Assert.True(canvas.IsFocused);
            Assert.True(canvas.IsKeyboardFocused);

            other.Focus(NavigationMethod.Pointer);
            Assert.False(canvas.IsKeyboardFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NetworkMapView_interactive_controls_have_accessible_names_and_legend()
    {
        var view = new NetworkMapView();
        var window = HostWithTheme(view);
        window.Show();
        try
        {
            // Verify every interactive control has an accessible name or text label.
            foreach (var box in view.GetVisualDescendants().OfType<TextBox>())
            {
                if (box.Name is "PART_EditableTextBox")
                {
                    continue;
                }

                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(box)),
                    $"Unnamed TextBox (Name='{box.Name}', Parent='{box.GetVisualParent()?.GetType().Name}', PlaceholderText='{box.PlaceholderText}') in NetworkMapView.");
            }

            foreach (var combo in view.GetVisualDescendants().OfType<ComboBox>())
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(combo)),
                    $"Unnamed ComboBox (Name='{combo.Name}') in NetworkMapView.");
            }

            foreach (var button in view.GetVisualDescendants().OfType<Button>())
            {
                if (button is RepeatButton || button.Name is "PART_ClearButton")
                {
                    continue;
                }

                var autoName = AutomationProperties.GetName(button);
                var hasText = button.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || button.GetVisualDescendants().OfType<TextBlock>().Any(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed {button.GetType().Name} (Name='{button.Name}') in NetworkMapView.");
            }

            foreach (var toggle in view.GetVisualDescendants().OfType<ToggleButton>())
            {
                var autoName = AutomationProperties.GetName(toggle);
                var hasText = toggle.Content is string s && !string.IsNullOrWhiteSpace(s)
                    || toggle.GetVisualDescendants().OfType<TextBlock>().Any(tb => !string.IsNullOrWhiteSpace(tb.Text));
                Assert.True(!string.IsNullOrWhiteSpace(autoName) || hasText,
                    $"Unnamed ToggleButton (Name='{toggle.Name}') in NetworkMapView.");
            }

            // Top-right controls are explicitly named.
            var controls = view.GetVisualDescendants()
                .OfType<Button>()
                .Where(b => !string.IsNullOrEmpty(b.Name))
                .ToDictionary(b => b.Name!);
            Assert.Equal("Zoom in", AutomationProperties.GetName(controls["ZoomInButton"]));
            Assert.Equal("Zoom out", AutomationProperties.GetName(controls["ZoomOutButton"]));
            Assert.Equal("Fit map in view", AutomationProperties.GetName(controls["FitToViewButton"]));
            Assert.Equal("Reset map layout", AutomationProperties.GetName(controls["ResetLayoutButton"]));

            // Map | List segmented control and Canvas + ListGrid are named.
            var canvas = view.GetVisualDescendants().OfType<NetworkMapCanvas>().Single();
            Assert.Equal("Network topology map", AutomationProperties.GetName(canvas));

            var grid = view.GetVisualDescendants().OfType<DataGrid>().Single(d => d.Name == "NodeListGrid");
            Assert.Equal("Network map devices list", AutomationProperties.GetName(grid));

            // Legend card explains statuses and active vs down links.
            var legend = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "LegendCard");
            var legendTexts = legend.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("Up", legendTexts);
            Assert.Contains("Down", legendTexts);
            Assert.Contains("Maintenance", legendTexts);
            Assert.Contains("Disabled", legendTexts);
            Assert.Contains("Active link", legendTexts);
            Assert.Contains("Link to down device", legendTexts);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void NetworkMapView_xaml_contains_no_font_size_below_12px()
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "src", "DesktopNMS.Avalonia", "Views", "Maps", "NetworkMapView.axaml");
        var doc = XDocument.Load(path);

        var belowFloor = doc.Descendants()
            .Attributes("FontSize")
            .Where(a => double.TryParse(a.Value, out var size) && size < 12.0)
            .Select(a => $"{a.Parent?.Name.LocalName} FontSize={a.Value}")
            .ToList();

        Assert.Empty(belowFloor);
    }

    [AvaloniaTheory]
    [InlineData(1072, 800, "Dark")]
    [InlineData(1280, 800, "Dark")]
    [InlineData(1920, 1080, "Dark")]
    [InlineData(1072, 800, "Light")]
    [InlineData(1920, 1080, "Light")]
    public void NetworkMapView_lays_out_cleanly_at_target_sizes_in_both_themes(double width, double height, string theme)
    {
        var view = new NetworkMapView();
        var variant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        var window = HostWithTheme(view, width, height, variant);
        window.Show();
        try
        {
            var controlsCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MapControlsCard");
            var legendCard = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "LegendCard");

            Assert.True(controlsCard.Bounds.Width > 0 && controlsCard.Bounds.Height > 0);
            Assert.True(legendCard.Bounds.Width > 0 && legendCard.Bounds.Height > 0);
            Assert.True(legendCard.Bounds.Width < width, "Legend card should fit within viewport width.");
        }
        finally
        {
            window.Close();
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DashyNMS.Desktop.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate DashyNMS.Desktop.slnx");
    }
}
