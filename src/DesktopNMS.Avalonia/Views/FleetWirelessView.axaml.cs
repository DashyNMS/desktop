using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Health → Wireless - see <see cref="FleetWirelessViewModel"/>.</summary>
public partial class FleetWirelessView : UserControl
{
    public FleetWirelessView()
    {
        InitializeComponent();
        DevicesGrid.DoubleTapped += OnRowDoubleTapped;
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Picks a chip's view and keeps the chip checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnFilterChipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FleetWirelessViewModel viewModel && sender is ToggleButton { Tag: WirelessFilter filter } chip)
        {
            viewModel.Filter = filter;
            chip.IsChecked = true;
        }
    }

    /// <summary>A double-click on a row opens the device's wireless readings; one on a header, or on a link of the row's own, doesn't.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is WirelessDeviceItemViewModel row
            && DataContext is FleetWirelessViewModel viewModel)
        {
            viewModel.OpenWirelessCommand.Execute(row);
        }
    }
}
