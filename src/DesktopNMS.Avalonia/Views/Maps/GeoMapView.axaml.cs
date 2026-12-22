using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>Maps › Geographical - bridges the view model's fit and reveal requests to the canvas, which owns zoom and pan.</summary>
public partial class GeoMapView : UserControl
{
    private GeoMapViewModel? _viewModel;

    public GeoMapView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the caret in the find box (Ctrl+F), which is above the full list.</summary>
    public void FocusSearch()
    {
        _viewModel?.ClearSelectionCommand.Execute(null);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested -= OnFitToViewRequested;
            _viewModel.RevealRequested -= OnRevealRequested;
        }

        _viewModel = DataContext as GeoMapViewModel;

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested += OnFitToViewRequested;
            _viewModel.RevealRequested += OnRevealRequested;
        }
    }

    private void OnFitToViewRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(MapCanvas.FitToView, DispatcherPriority.Loaded);

    private void OnRevealRequested(object? sender, GeoPin pin) => MapCanvas.Reveal(pin);

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomIn();

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomOut();

    // Going into a location and back swaps the panel's content, which would
    // drop the keyboard focus: hand it to the back link, then to the same row.
    private void OnLocationClick(object? sender, RoutedEventArgs e) => FocusLater(() => BackButton);

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        var id = _viewModel?.SelectedPins.FirstOrDefault()?.Location.LocationId;
        FocusLater(() => LocationList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.DataContext as GeoPin)?.Location.LocationId == id) ?? (Control)SearchBox);
    }

    private static void FocusLater(Func<Control> target) =>
        Dispatcher.UIThread.Post(() => target().Focus(), DispatcherPriority.Loaded);
}
