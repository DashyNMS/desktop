using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>Maps › Dependencies (#308): passes the view model's zoom, fit and centre requests to the canvas, which owns both.</summary>
public partial class DependencyMapView : UserControl
{
    private DependencyMapViewModel? _viewModel;

    public DependencyMapView()
    {
        InitializeComponent();
        MapCanvas.NodeActivated += (_, node) => _viewModel?.OpenDevice(node.Item);
        MapCanvas.FoldRequested += (_, node) => _viewModel?.ToggleCollapsed(node.DeviceId);
        MapCanvas.FirstSized += (_, _) => OnFitToViewRequested(null, everything: false);
        MapCanvas.ZoomChanged += (_, _) => _viewModel?.UpdateZoomState(MapCanvas.Scale, MapCanvas.HiddenLabelCount);
        DeviceListGrid.DoubleTapped += (_, _) => OpenSelected();
        DeviceListGrid.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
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

        _viewModel = DataContext as DependencyMapViewModel;
        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested += OnFitToViewRequested;
            _viewModel.ZoomInRequested += OnZoomInRequested;
            _viewModel.ZoomOutRequested += OnZoomOutRequested;
            _viewModel.CenterOnRequested += OnCenterOnRequested;
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.Selected is not null)
        {
            OpenSelected();
            e.Handled = true;
        }
    }

    private void OpenSelected()
    {
        if (_viewModel?.Selected is { } item)
        {
            _viewModel.OpenDevice(item);
        }
    }

    // Once laid out, so the canvas has the new devices and a real size to fit them in.
    private void OnFitToViewRequested(object? sender, bool everything) => Dispatcher.UIThread.Post(() =>
    {
        // On a window too narrow to spare the room, the card covers some of the map instead.
        var card = SelectionCard.IsVisible ? SelectionCard.Bounds.Right : 0;
        MapCanvas.CoveredLeft = card < MapCanvas.Bounds.Width / 3 ? card : 0;
        MapCanvas.CoveredRight = MapCanvas.Bounds.Width - MapControls.Bounds.Left;
        MapCanvas.FitToView(everything);

        // Cards may not all fit, and a device picked out before the map had a size would be left out of sight.
        if (!everything && MapCanvas.SelectedNode is { } picked && !new Rect(MapCanvas.Bounds.Size).Contains(MapCanvas.ToScreen(picked)))
        {
            MapCanvas.CenterOn(picked);
        }
    }, DispatcherPriority.Loaded);

    private void OnZoomInRequested(object? sender, EventArgs e) => MapCanvas.ZoomIn();

    private void OnZoomOutRequested(object? sender, EventArgs e) => MapCanvas.ZoomOut();

    private void OnCenterOnRequested(object? sender, DependencyMapNode node) => Dispatcher.UIThread.Post(() => MapCanvas.CenterOn(node), DispatcherPriority.Loaded);
}
