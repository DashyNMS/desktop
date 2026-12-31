using Avalonia.Controls;
using Avalonia.Input;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>What a device depends on and what depends on it, a level at a time - see <see cref="DeviceDependenciesViewModel"/>.</summary>
public partial class DependencyCard : UserControl
{
    private DeviceDependenciesViewModel? _viewModel;

    public DependencyCard() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.Moved -= OnMoved;
        }

        _viewModel = DataContext as DeviceDependenciesViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Moved += OnMoved;
        }
    }

    /// <summary>The button pressed is gone once the card moves, so the keyboard goes to the device it moved to rather than back to the top of the window.</summary>
    private void OnMoved(object? sender, EventArgs e) => CurrentNode.Focus(NavigationMethod.Directional);
}
