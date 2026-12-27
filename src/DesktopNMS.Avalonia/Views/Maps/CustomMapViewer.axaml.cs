using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// A live custom map outside the Custom maps tab (#787, #788): the canvas
/// with its tooltips, double-clicks and right-click menus wired to a
/// <see cref="CustomMapViewerViewModel"/>. With auto-fit on, the
/// whole map refits whenever the space changes, until someone zooms; a
/// fit (F, double-click or the button) turns it back on.
/// </summary>
public partial class CustomMapViewer : UserControl
{
    private CustomMapViewerViewModel? _viewModel;
    private bool _userZoomed;

    public CustomMapViewer()
    {
        InitializeComponent();

        Canvas.NodeActivated += (_, id) =>
        {
            if (_viewModel is { IsPreview: false } vm)
            {
                vm.Actions.ActivateNode(id);
            }
        };
        Canvas.EdgeActivated += (_, id) =>
        {
            if (_viewModel is { IsPreview: false } vm)
            {
                vm.Actions.ActivateEdge(id);
            }
        };
        Canvas.MenuRequested += OnMenuRequested;
        Canvas.Describe = hit => _viewModel?.Describe(hit.NodeId, hit.EdgeId);
        Canvas.ZoomedByUser += (_, _) => _userZoomed = true;
        Canvas.FittedToView += (_, _) => _userZoomed = false;
        Canvas.SizeChanged += (_, _) =>
        {
            if (_viewModel?.AutoFit == true && !_userZoomed)
            {
                Canvas.FitToView();
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.MapReplaced -= OnMapReplaced;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as CustomMapViewerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.MapReplaced += OnMapReplaced;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        ApplyOptions();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CustomMapViewerViewModel.AutoFit) && _viewModel?.AutoFit == true)
        {
            Canvas.FitToView();
        }

        ApplyOptions();
    }

    private void ApplyOptions()
    {
        Canvas.ShowLegend = _viewModel?.ShowLegend ?? true;

        // A preview takes no keys either, so its zoom and fit can't be driven by accident.
        Canvas.Focusable = _viewModel?.IsPreview != true;
    }

    // Once laid out, so the canvas has the new map (bound) before fitting to it.
    private void OnMapReplaced(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(Canvas.FitToView, DispatcherPriority.Loaded);

    /// <summary>Fits the whole map - a host's own Fit button (#788).</summary>
    public void Fit() => Canvas.FitToView();

    public void ZoomBy(double factor) => Canvas.ZoomBy(factor);

    private void OnMenuRequested(object? sender, CustomMapHit hit)
    {
        if (_viewModel is not { IsPreview: false } vm)
        {
            return;
        }

        var items = hit.NodeId is { } node ? vm.NodeMenu(node)
            : hit.EdgeId is { } edge ? vm.EdgeMenu(edge)
            : [];
        CustomMapMenus.Open(Canvas, hit, items, vm.HasMap ? () => vm.EditMapCommand.Execute(null) : null, vm.SubjectOf(hit.NodeId, hit.EdgeId));
    }
}
