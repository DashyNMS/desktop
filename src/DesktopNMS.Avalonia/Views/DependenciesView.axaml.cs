using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Devices → Dependencies - see <see cref="DependenciesViewModel"/>.</summary>
public partial class DependenciesView : UserControl
{
    private DependenciesViewModel? _viewModel;

    public DependenciesView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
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
            _viewModel.ScrollRequested -= OnScrollRequested;
        }

        _viewModel = DataContext as DependenciesViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ScrollRequested += OnScrollRequested;
        }
    }

    /// <summary>Once the grid has laid out the rows a cleared filter brought back.</summary>
    private void OnScrollRequested(object? sender, DependencyItemViewModel item) =>
        Dispatcher.UIThread.Post(() => DevicesGrid.ScrollIntoView(item, null), DispatcherPriority.Loaded);

    /// <summary>Picks a chip's view and keeps the chip checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnFilterChipClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is ToggleButton { Tag: DependencyFilter filter } chip)
        {
            _viewModel.Filter = filter;
            chip.IsChecked = true;
        }
    }

    /// <summary>Ticks the row for a bulk change; the binding only shows what the view model says.</summary>
    private void OnRowCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is CheckBox { DataContext: DependencyItemViewModel item } box)
        {
            _viewModel.ToggleSelection(item);
            box.IsChecked = item.IsSelected;
        }
    }
}
