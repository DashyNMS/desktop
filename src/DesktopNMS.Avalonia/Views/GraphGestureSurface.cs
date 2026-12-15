using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>
/// Explores a graph's time window with the pointer and the keyboard (#749),
/// over the graph image it holds as its first child. Drag across the graph
/// to zoom to that stretch; Shift-drag, or drag with the middle button, to
/// pan; Ctrl and the wheel to zoom around the pointer; Shift and the wheel,
/// or a sideways wheel, to pan. With it focused: the arrow keys pan,
/// Shift and an arrow steps a whole interval, + and - zoom, Home resets,
/// Alt and an arrow (or Backspace) goes back and forward, and F toggles full
/// screen. Every gesture has a button beside the graph as well.
/// </summary>
/// <remarks>
/// Only times are read from where the pointer is, using the axis LibreNMS
/// drew (<see cref="GraphPlotArea"/>) - never a value from the drawing. A
/// drag loads once, on release; wheel turns load once they pause
/// (<see cref="GraphTimeRangeViewModel.SettleDelay"/>).
/// </remarks>
public sealed class GraphGestureSurface : Panel
{
    public static readonly StyledProperty<GraphTimeRangeViewModel?> TimeRangeProperty =
        AvaloniaProperty.Register<GraphGestureSurface, GraphTimeRangeViewModel?>(nameof(TimeRange));

    public static readonly StyledProperty<GraphPlotArea?> PlotAreaProperty =
        AvaloniaProperty.Register<GraphGestureSurface, GraphPlotArea?>(nameof(PlotArea));

    public static readonly StyledProperty<ICommand?> FullScreenCommandProperty =
        AvaloniaProperty.Register<GraphGestureSurface, ICommand?>(nameof(FullScreenCommand));

    public static readonly StyledProperty<ICommand?> ClickCommandProperty =
        AvaloniaProperty.Register<GraphGestureSurface, ICommand?>(nameof(ClickCommand));

    // Movement under this many pixels is a click, not a drag.
    private const double DragThreshold = 4;

    private readonly Overlay _overlay;
    private readonly TranslateTransform _panShift = new();
    // In this surface's own coordinates, which don't move while a pan shifts the image.
    private Point? _pressed;
    private double _current;
    private bool _panning;
    private bool _dragging;

    public GraphGestureSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _overlay = new Overlay(this) { IsHitTestVisible = false };
        GotFocus += (_, e) =>
        {
            LastFocusFromKeyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            _overlay.InvalidateVisual();
        };
        LostFocus += (_, _) => _overlay.InvalidateVisual();
    }

    /// <summary>The window to explore; nothing happens without one, or when it isn't navigable.</summary>
    public GraphTimeRangeViewModel? TimeRange
    {
        get => GetValue(TimeRangeProperty);
        set => SetValue(TimeRangeProperty, value);
    }

    /// <summary>Where the time axis runs across the image.</summary>
    public GraphPlotArea? PlotArea
    {
        get => GetValue(PlotAreaProperty);
        set => SetValue(PlotAreaProperty, value);
    }

    /// <summary>F's command - full screen and back.</summary>
    public ICommand? FullScreenCommand
    {
        get => GetValue(FullScreenCommandProperty);
        set => SetValue(FullScreenCommandProperty, value);
    }

    /// <summary>A click without a drag, or Enter - a port graph's "open full size".</summary>
    public ICommand? ClickCommand
    {
        get => GetValue(ClickCommandProperty);
        set => SetValue(ClickCommandProperty, value);
    }

    private bool CanExplore => TimeRange is { IsNavigable: true };

    private Control? Graph => Children.FirstOrDefault(c => c != _overlay);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!Children.Contains(_overlay))
        {
            Children.Add(_overlay);
        }

        Cursor = new Cursor(StandardCursorType.Cross);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (Graph is not { } graph || !(point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed))
        {
            return;
        }

        Focus(NavigationMethod.Pointer);
        _pressed = e.GetPosition(this);
        _current = _pressed.Value.X;
        _panning = point.Properties.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _dragging = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } start || Graph is not { } graph)
        {
            return;
        }

        _current = e.GetPosition(this).X;
        if (!_dragging && Math.Abs(_current - start.X) < DragThreshold)
        {
            return;
        }

        if (!CanExplore)
        {
            return;
        }

        _dragging = true;
        if (_panning)
        {
            // The image follows the pointer until release, then the new window loads once.
            Cursor = new Cursor(StandardCursorType.SizeWestEast);
            _panShift.X = _current - start.X;
            graph.RenderTransform = _panShift;
        }

        _overlay.InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is not { } start || Graph is not { } graph)
        {
            return;
        }

        // Read before releasing capture: losing it cancels the gesture, at once.
        var dragged = _dragging;
        var panning = _panning;
        var current = _current;
        _pressed = null;
        _dragging = false;
        _panShift.X = 0;
        graph.RenderTransform = null;
        Cursor = new Cursor(StandardCursorType.Cross);
        _overlay.InvalidateVisual();
        e.Pointer.Capture(null);
        e.Handled = true;

        if (!dragged)
        {
            if (ClickCommand is { } click && click.CanExecute(null))
            {
                click.Execute(null);
            }

            return;
        }

        if (TimeRange is not { } range || PlotWidth(graph) is not { } plotWidth)
        {
            return;
        }

        if (panning)
        {
            // Dragged right shows earlier times.
            range.Pan(-(current - start.X) / plotWidth, settle: false);
            return;
        }

        var from = WindowShare(graph, Math.Min(start.X, current) - graph.Bounds.X);
        var to = WindowShare(graph, Math.Max(start.X, current) - graph.Bounds.X);
        if (to > from)
        {
            range.ZoomTo(from, to);
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelDrag();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!CanExplore || Graph is not { } graph || TimeRange is not { } range)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Delta.Y != 0)
        {
            range.ZoomAt(e.Delta.Y > 0 ? 0.8 : 1.25, WindowShare(graph, e.GetPosition(graph).X), settle: true);
            e.Handled = true;
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
        {
            // A plain wheel is left to scroll the page; Shift (or a sideways wheel) pans.
            var delta = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
            range.Pan(delta > 0 ? -0.1 : 0.1, settle: true);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && _pressed is not null)
        {
            CancelDrag();
            e.Handled = true;
            return;
        }

        if ((e.Key is Key.Enter or Key.Space) && ClickCommand is { } click && click.CanExecute(null))
        {
            click.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.None && FullScreenCommand is { } fullScreen && fullScreen.CanExecute(null))
        {
            fullScreen.Execute(null);
            e.Handled = true;
            return;
        }

        if (!CanExplore || TimeRange is not { } range)
        {
            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left when alt:
            case Key.Back:
                range.Back();
                break;
            case Key.Right when alt:
                range.Forward();
                break;
            case Key.Left when shift:
                range.Step(-1);
                break;
            case Key.Right when shift:
                Execute(range.NextCommand);
                break;
            case Key.Left:
                range.Pan(-GraphTimeRangeViewModel.PanStep);
                break;
            case Key.Right:
                range.Pan(GraphTimeRangeViewModel.PanStep);
                break;
            case Key.OemPlus or Key.Add:
                Execute(range.ZoomInCommand);
                break;
            case Key.OemMinus or Key.Subtract:
                Execute(range.ZoomOutCommand);
                break;
            case Key.Home:
                Execute(range.ResetCommand);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private void CancelDrag()
    {
        if (Graph is { } graph)
        {
            graph.RenderTransform = null;
        }

        _panShift.X = 0;
        _pressed = null;
        _dragging = false;
        Cursor = new Cursor(StandardCursorType.Cross);
        _overlay.InvalidateVisual();
    }

    private GraphPlotArea Area => PlotArea ?? GraphPlotArea.Whole;

    private double? PlotWidth(Control graph)
    {
        var width = graph.Bounds.Width * (Area.Right - Area.Left);
        return width > 0 ? width : null;
    }

    private double WindowShare(Control graph, double x)
        => graph.Bounds.Width > 0 ? Area.ToWindow(x / graph.Bounds.Width) : 0.5;

    /// <summary>The selection band and the focus ring, drawn over the graph.</summary>
    private sealed class Overlay(GraphGestureSurface owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            var accent = this.TryFindResource("AccentBrush", ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.DodgerBlue;

            if (owner._dragging && !owner._panning && owner._pressed is { } start && owner.Graph is { } graph)
            {
                // Kept to the plot, so the band shows exactly the stretch that will be zoomed to.
                var left = graph.Bounds.X + (graph.Bounds.Width * owner.Area.Left);
                var right = graph.Bounds.X + (graph.Bounds.Width * owner.Area.Right);
                var x1 = Math.Clamp(Math.Min(start.X, owner._current), left, right);
                var x2 = Math.Clamp(Math.Max(start.X, owner._current), left, right);
                var band = new Rect(x1, graph.Bounds.Y, Math.Max(0, x2 - x1), graph.Bounds.Height);
                var colour = accent is ISolidColorBrush solid ? solid.Color : Colors.DodgerBlue;
                context.FillRectangle(new SolidColorBrush(colour, 0.18), band);
                context.DrawLine(new Pen(accent, 1.5), band.TopLeft, band.BottomLeft);
                context.DrawLine(new Pen(accent, 1.5), band.TopRight, band.BottomRight);
            }

            if (owner.IsFocused && owner.LastFocusFromKeyboard)
            {
                context.DrawRectangle(new Pen(accent, 2), new Rect(Bounds.Size).Deflate(1), 6);
            }
        }
    }

    // Only a keyboard user gets the ring; a click focuses quietly.
    private bool LastFocusFromKeyboard { get; set; }
}
