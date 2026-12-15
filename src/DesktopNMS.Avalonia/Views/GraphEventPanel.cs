using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>
/// Lays a graph's event markers out along its plot (#753): each at its time's
/// place on the axis LibreNMS drew, centred on it and kept inside the strip.
/// The arrow keys move between markers, Home and End to the first and last,
/// so every one can be reached without a pointer.
/// </summary>
/// <remarks>
/// Where the plot starts and how wide it is are set from the graph image as
/// it's laid out (see GraphExplorer), and inherited from whatever holds the
/// markers - so a resize, a full screen or a new graph moves them with it.
/// </remarks>
public sealed class GraphEventPanel : Panel
{
    /// <summary>The plot's left edge, in this panel's coordinates.</summary>
    public static readonly AttachedProperty<double> PlotLeftProperty =
        AvaloniaProperty.RegisterAttached<GraphEventPanel, Control, double>("PlotLeft", inherits: true);

    /// <summary>The plot's width, in pixels.</summary>
    public static readonly AttachedProperty<double> PlotWidthProperty =
        AvaloniaProperty.RegisterAttached<GraphEventPanel, Control, double>("PlotWidth", inherits: true);

    /// <summary>Children take the panel's whole height - the guide line through the graph - rather than their own.</summary>
    public static readonly StyledProperty<bool> FillHeightProperty =
        AvaloniaProperty.Register<GraphEventPanel, bool>(nameof(FillHeight));

    public bool FillHeight
    {
        get => GetValue(FillHeightProperty);
        set => SetValue(FillHeightProperty, value);
    }

    static GraphEventPanel()
    {
        AffectsArrange<GraphEventPanel>(PlotLeftProperty, PlotWidthProperty);
    }

    public static double GetPlotLeft(Control control) => control.GetValue(PlotLeftProperty);

    public static void SetPlotLeft(Control control, double value) => control.SetValue(PlotLeftProperty, value);

    public static double GetPlotWidth(Control control) => control.GetValue(PlotWidthProperty);

    public static void SetPlotWidth(Control control, double value) => control.SetValue(PlotWidthProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, FillHeight ? 0 : height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = GetValue(PlotLeftProperty);
        var width = GetValue(PlotWidthProperty);
        foreach (var child in Children)
        {
            var share = (child.DataContext as GraphEventMarkerViewModel)?.Share ?? 0;
            var size = child.DesiredSize;

            // Centred on its time, but never cut off at either end of the strip.
            var x = Math.Clamp(left + (share * width) - (size.Width / 2), 0, Math.Max(0, finalSize.Width - size.Width));
            child.Arrange(FillHeight
                ? new Rect(x, 0, size.Width, finalSize.Height)
                : new Rect(x, (finalSize.Height - size.Height) / 2, size.Width, size.Height));
        }

        return finalSize;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var markers = Children.Where(c => c.IsVisible).OrderBy(c => c.Bounds.X).ToList();
        var current = markers.FindIndex(c => c.IsKeyboardFocusWithin);
        if (current < 0 || markers.Count == 0)
        {
            return;
        }

        var next = e.Key switch
        {
            Key.Left or Key.Up => Math.Max(0, current - 1),
            Key.Right or Key.Down => Math.Min(markers.Count - 1, current + 1),
            Key.Home => 0,
            Key.End => markers.Count - 1,
            _ => -1,
        };

        if (next < 0)
        {
            return;
        }

        // The marker is in the panel through its item container; focus the button inside.
        var target = markers[next];
        (target as InputElement is { Focusable: true } focusable ? focusable : target.GetLogicalDescendants().OfType<Button>().FirstOrDefault())?.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }
}
