using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// Maps › Network (#56, #675). Bridges the view model's zoom, fit and centre
/// requests to the canvas (which owns zoom and pan), positions the floating
/// hover card within viewport bounds, and wires List view keyboard/double-click
/// activation back to the view model.
/// </summary>
public partial class NetworkMapView : UserControl
{
    private NetworkMapViewModel? _viewModel;
    private Point _hoverAnchor;

    public NetworkMapView()
    {
        InitializeComponent();
        MapCanvas.NodeMoved += (_, node) => _viewModel?.OnNodeMoved(node);
        MapCanvas.NodeActivated += (_, node) => _viewModel?.OpenDevice(node);
        MapCanvas.ZoomChanged += (_, scale) => _viewModel?.UpdateZoomState(scale, MapCanvas.IsShowingAllLabels, MapCanvas.HiddenLabelCount);
        MapCanvas.HoveredNodeChanged += OnHoveredNodeChanged;
        HoverCard.SizeChanged += (_, _) => PositionHoverCard();
        NodeListGrid.DoubleTapped += OnListDoubleTapped;
        NodeListGrid.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Puts the caret in the find box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested -= OnFitToViewRequested;
            _viewModel.ZoomInRequested -= OnZoomInRequested;
            _viewModel.ZoomOutRequested -= OnZoomOutRequested;
            _viewModel.CenterOnRequested -= OnCenterOnRequested;
        }

        _viewModel = DataContext as NetworkMapViewModel;

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested += OnFitToViewRequested;
            _viewModel.ZoomInRequested += OnZoomInRequested;
            _viewModel.ZoomOutRequested += OnZoomOutRequested;
            _viewModel.CenterOnRequested += OnCenterOnRequested;
            _viewModel.UpdateZoomState(MapCanvas.Scale, MapCanvas.IsShowingAllLabels, MapCanvas.HiddenLabelCount);
        }
    }

    private void OnHoveredNodeChanged(object? sender, (MapNode? Node, Point ScreenPosition) args)
    {
        if (_viewModel is null)
        {
            return;
        }

        _hoverAnchor = args.ScreenPosition;
        _viewModel.HoveredNode = args.Node;
        if (args.Node is not null)
        {
            PositionHoverCard();
        }
    }

    private void PositionHoverCard()
    {
        if (_viewModel?.HoveredNode is null)
        {
            return;
        }

        var stageWidth = MapStage.Bounds.Width;
        var stageHeight = MapStage.Bounds.Height;
        if (stageWidth <= 0 || stageHeight <= 0)
        {
            return;
        }

        var cardWidth = HoverCard.Bounds.Width > 0 ? HoverCard.Bounds.Width : 240;
        var cardHeight = HoverCard.Bounds.Height > 0 ? HoverCard.Bounds.Height : 112;
        const double offset = 16;
        const double edgePad = 12;

        // Prefer below-right of the hovered node; flip left/above when near edges
        // or the top-right controls card.
        var rightLimit = stageWidth - 68;
        var x = _hoverAnchor.X + offset;
        if (x + cardWidth > rightLimit)
        {
            x = _hoverAnchor.X - cardWidth - offset;
        }

        var y = _hoverAnchor.Y + offset;
        if (y + cardHeight > stageHeight - 56)
        {
            y = _hoverAnchor.Y - cardHeight - offset;
        }

        x = Math.Clamp(x, edgePad, Math.Max(edgePad, stageWidth - cardWidth - edgePad));
        y = Math.Clamp(y, edgePad, Math.Max(edgePad, stageHeight - cardHeight - edgePad));
        HoverCard.Margin = new Thickness(x, y, 0, 0);
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel?.SelectedNode is { } node)
        {
            _viewModel.OpenDevice(node);
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.SelectedNode is { } node)
        {
            _viewModel.OpenDevice(node);
            e.Handled = true;
        }
    }

    // Once laid out, so the canvas has the new nodes (bound) and a real size to fit them in.
    private void OnFitToViewRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(MapCanvas.FitToView, DispatcherPriority.Loaded);

    private void OnZoomInRequested(object? sender, EventArgs e) => MapCanvas.ZoomIn();

    private void OnZoomOutRequested(object? sender, EventArgs e) => MapCanvas.ZoomOut();

    private void OnCenterOnRequested(object? sender, MapNode node) =>
        Dispatcher.UIThread.Post(() => MapCanvas.CenterOn(node), DispatcherPriority.Loaded);
}
