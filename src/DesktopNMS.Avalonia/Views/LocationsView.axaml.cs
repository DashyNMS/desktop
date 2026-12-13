using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>The Locations tab - see <see cref="LocationsViewModel"/>.</summary>
public partial class LocationsView : UserControl
{
    public LocationsView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// The All / Missing or shared chips (#686): picks that view and keeps the
    /// clicked chip checked, as a click on the chip in use would otherwise
    /// uncheck it while the list stays the same.
    /// </summary>
    private void OnFilterChipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LocationsViewModel viewModel && sender is ToggleButton { Tag: string filter } chip)
        {
            viewModel.ShowOnlyNeedingAttention = filter == "attention";
            chip.IsChecked = true;
        }
    }
}
