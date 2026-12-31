using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Ports → All ports - see <see cref="FleetPortsViewModel"/>.</summary>
public partial class FleetPortsView : UserControl
{
    /// <summary>The header and three rows: enough to see the chosen port among others.</summary>
    private const double TableMinHeight = 150;

    public FleetPortsView()
    {
        InitializeComponent();
        PortsGrid.DoubleTapped += OnRowDoubleTapped;
        SizeChanged += OnSizeChanged;
        TableArea.SizeChanged += OnSizeChanged;
        GraphsArea.SizeChanged += OnSizeChanged;
    }

    /// <summary>Keeps the table in view: the graphs get what is left of the height the two share.</summary>
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) =>
        GraphsArea.MaxHeight = Math.Max(0, Bounds.Height - TableArea.Bounds.Top - TableMinHeight);

    private void OnColumnsButtonClick(object? sender, RoutedEventArgs e) => ColumnsMenu.Open(PortsGrid, ColumnsButton);

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Picks a chip's state and keeps the chip checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnStateChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: PortStateOption option } chip)
        {
            option.IsSelected = true;
            chip.IsChecked = true;
        }
    }

    /// <summary>A double-click on a row opens the port; one on a header, or on a link of the row's own, doesn't.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is FleetPortItemViewModel row
            && DataContext is FleetPortsViewModel viewModel)
        {
            viewModel.OpenPortCommand.Execute(row);
        }
    }
}
