using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Ports → Port groups - see <see cref="PortGroupsViewModel"/>.</summary>
public partial class PortGroupsView : UserControl
{
    /// <summary>The header and two rows: enough to see the chosen group among others.</summary>
    private const double TableMinHeight = 120;

    /// <summary>The chosen group's columns at their narrowest, with its scroll bar.</summary>
    private const double PortsMinWidth = 632;

    private const double GraphMinWidth = 200;

    public PortGroupsView()
    {
        InitializeComponent();
        PortsGrid.DoubleTapped += OnPortDoubleTapped;
        SizeChanged += OnSizeChanged;
        TableArea.SizeChanged += OnSizeChanged;
        GroupTimeRange.SizeChanged += (_, _) => PlaceTimeRange();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Keeps the table in view: the chosen group gets what is left of the height the two share.</summary>
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        GroupArea.MaxHeight = Math.Max(0, Bounds.Height - TableArea.Bounds.Top - TableMinHeight);
        PlaceTimeRange();

        // The ports keep room for their Remove buttons by taking it from the graph, until that is too narrow to read.
        var width = Bounds.Width - 40 - GroupContent.ColumnSpacing;
        GroupContent.ColumnDefinitions[1].MinWidth = Math.Max(0, Math.Min(PortsMinWidth, width - GraphMinWidth));
    }

    /// <summary>
    /// Puts the time range beside the group's name, or under it in a narrow window, where they would overlap. It allows
    /// for a long name whichever group is chosen, so it doesn't move from one group to the next.
    /// </summary>
    private void PlaceTimeRange()
    {
        const double LongestHeading = 480, EdgesAndGap = 20 + 20 + 16;
        var under = LongestHeading + GroupTimeRange.Children.Sum(c => c.DesiredSize.Width) + EdgesAndGap > Bounds.Width;
        Grid.SetRow(GroupTimeRange, under ? 1 : 0);
        Grid.SetColumn(GroupTimeRange, under ? 0 : 1);
        Grid.SetColumnSpan(GroupTimeRange, under ? 2 : 1);
        GroupTimeRange.HorizontalAlignment = under ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e) =>
        (DataContext as PortGroupsViewModel)?.Traffic.SetCanvas(e.NewSize.Width, e.NewSize.Height);

    /// <summary>A double-click on a port opens it, as in All ports; one on a header, or on a button of the row's own, doesn't.</summary>
    private void OnPortDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is FleetPortItemViewModel port
            && DataContext is PortGroupsViewModel viewModel)
        {
            viewModel.OpenPortCommand.Execute(port);
        }
    }
}
