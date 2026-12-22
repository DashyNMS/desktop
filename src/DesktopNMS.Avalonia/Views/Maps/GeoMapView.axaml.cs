using Avalonia.Controls;
using Avalonia.Input;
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
            _viewModel.ListsRebuilding -= OnListsRebuilding;
        }

        _viewModel = DataContext as GeoMapViewModel;

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested += OnFitToViewRequested;
            _viewModel.RevealRequested += OnRevealRequested;
            _viewModel.ListsRebuilding += OnListsRebuilding;
        }
    }

    private void OnFitToViewRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(MapCanvas.FitToView, DispatcherPriority.Loaded);

    private void OnRevealRequested(object? sender, GeoPin pin) => MapCanvas.Reveal(pin);

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomIn();

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomOut();

    // Going into a location and back swaps the panel's content, which would
    // drop the keyboard focus: hand it to the back link, then to the same row.
    private void OnLocationClick(object? sender, RoutedEventArgs e) => FocusLater(() => BackButton, (Control)sender!);

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        var row = RowKey(_viewModel?.SelectedPins.FirstOrDefault());
        FocusLater(() => FindRow(LocationList, row) ?? (Control)SearchBox, BackButton);
    }

    /// <summary>A poll with news replaces the rows, so the focus goes back to the same location or device.</summary>
    private void OnListsRebuilding(object? sender, EventArgs e)
    {
        foreach (var list in new[] { LocationList, PinList })
        {
            if (list.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsFocused) is { } focused)
            {
                var row = RowKey(focused.DataContext);
                FocusLater(() => FindRow(list, row), focused);
            }
        }
    }

    private static object? RowKey(object? item) => item switch
    {
        GeoPin pin => pin.Location.LocationId,
        GeoDeviceRow device => device.DeviceId,
        _ => null,
    };

    private static Button? FindRow(ItemsControl list, object? key) =>
        list.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => key is not null && key.Equals(RowKey(b.DataContext)));

    /// <summary>Once the new content is laid out, showing the focus ring only if <paramref name="from"/> did.</summary>
    private static void FocusLater(Func<Control?> target, Control from)
    {
        var method = from.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        Dispatcher.UIThread.Post(() => target()?.Focus(method), DispatcherPriority.Loaded);
    }
}
