using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Routing → BGP, OSPF or VRFs (#132) - see <see cref="RoutingPageViewModel"/>.</summary>
public partial class RoutingPageView : UserControl
{
    private bool _hasColumns;

    public RoutingPageView()
    {
        InitializeComponent();
        RoutingGrid.DoubleTapped += OnRowDoubleTapped;
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// Each page has its own view, so what the others' columns are for goes
    /// for good. The layout's name follows, as a saved one is matched by the
    /// number of columns.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_hasColumns || DataContext is not RoutingPageViewModel { Page: var page })
        {
            return;
        }

        _hasColumns = true;
        string[] headers = page switch
        {
            MainTab.RoutingBgp => ["State", "Device", "Peer", "Remote AS", "Up for"],
            MainTab.RoutingOspf => ["State", "Device", "Neighbour", "Router ID", "Interface", "Version"],
            _ => ["Name", "Device", "Route distinguisher", "Local AS", "Interfaces"],
        };
        foreach (var column in RoutingGrid.Columns.Where(c => !headers.Contains((string?)c.Header)).ToList())
        {
            RoutingGrid.Columns.Remove(column);
        }

        GridLayoutMemory.SetKey(RoutingGrid, page.ToString());
    }

    /// <summary>Picks a chip and keeps it checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnStateChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: RoutingStateOption option } chip)
        {
            option.IsSelected = true;
            chip.IsChecked = true;
        }
    }

    /// <summary>A double-click on a row opens its device; one on a header, or on a link of the row's own, doesn't.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is RoutingItemViewModel row
            && DataContext is RoutingPageViewModel viewModel)
        {
            viewModel.OpenDeviceCommand.Execute(row);
        }
    }
}
