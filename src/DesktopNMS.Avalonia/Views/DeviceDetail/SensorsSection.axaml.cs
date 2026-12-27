using System.Collections;
using System.ComponentModel;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>
/// Device Details' Sensors (#688). Which sensors show, and their own order, is
/// <see cref="DeviceSensorList"/>'s; putting them under headings and sorting by
/// a clicked column are the grid's, so they are here, as for the Ports table.
/// </summary>
public partial class SensorsSection : UserControl
{
    private DeviceSensorList? _list;
    private DataGridColumn? _sortColumn;
    private ListSortDirection _sortDirection;
    private KeyModifiers _lastPointerModifiers;

    public SensorsSection()
    {
        InitializeComponent();
        SensorsGrid.Sorting += OnGridSorting;
        SensorsGrid.Loaded += OnGridLoaded;

        // Click doesn't carry the keys held, and the button handles the press itself.
        StatusChips.AddHandler(PointerPressedEvent, (_, e) => _lastPointerModifiers = e.KeyModifiers, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_list is not null)
        {
            _list.PropertyChanged -= OnListPropertyChanged;
            _list.Refreshed -= OnListRefreshed;
        }

        _list = (DataContext as DeviceDetailViewModel)?.SensorList;
        if (_list is not null)
        {
            _list.PropertyChanged += OnListPropertyChanged;
            _list.Refreshed += OnListRefreshed;
        }

        _sortColumn = null;
        ApplyGrouping();
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceSensorList.Grouping))
        {
            ApplyGrouping();
        }
    }

    private void OnGridLoaded(object? sender, RoutedEventArgs e)
    {
        ApplyGrouping();

        // A saved layout is put back at Loaded priority, with the Measures
        // column as it was for whichever grouping it was saved under.
        Dispatcher.UIThread.Post(ShowMeasuresColumn, DispatcherPriority.Background);
    }

    private void ApplyGrouping()
    {
        ShowMeasuresColumn();
        if (_list is null || SensorsGrid.CollectionView is not DataGridCollectionView view)
        {
            return;
        }

        using (view.DeferRefresh())
        {
            view.GroupDescriptions.Clear();
            if (_list.Grouping != SensorGroupingMode.None)
            {
                view.GroupDescriptions.Add(new DataGridPathGroupDescription(nameof(SensorItemViewModel.ListGroup)));
            }

            ApplySort(view);
        }
    }

    private void ShowMeasuresColumn()
    {
        foreach (var column in SensorsGrid.Columns)
        {
            if (Equals(column.Tag, "Measures"))
            {
                column.IsVisible = _list?.ShowsMeasures != false;
            }
        }

        // The grid decides on its sideways scrollbar before the Sensor column
        // has given up the room, and keeps it until it is measured again.
        Dispatcher.UIThread.Post(SensorsGrid.InvalidateMeasure, DispatcherPriority.Background);
    }

    /// <summary>A column click sorts within the groups, which keep their own order.</summary>
    private void OnGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Column.SortMemberPath) || SensorsGrid.CollectionView is not DataGridCollectionView view)
        {
            return;
        }

        e.Handled = true;
        _sortDirection = ReferenceEquals(_sortColumn, e.Column) && _sortDirection == ListSortDirection.Ascending
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending;
        _sortColumn = e.Column;

        using (view.DeferRefresh())
        {
            ApplySort(view);
        }
    }

    /// <summary>With no column clicked the rows are left as the list has them: worst status first, then by name.</summary>
    private void ApplySort(DataGridCollectionView view)
    {
        view.SortDescriptions.Clear();
        if (_sortColumn is not { SortMemberPath: { Length: > 0 } path })
        {
            return;
        }

        if (_list?.Grouping != SensorGroupingMode.None)
        {
            view.SortDescriptions.Add(DataGridSortDescription.FromComparer(new GroupOrder()));
        }

        // The column's own comparer: the grid draws the sort arrow on the column whose comparer it finds in use.
        view.SortDescriptions.Add(DataGridSortDescription.FromComparer(_sortColumn.CustomSortComparer ?? new PropertyComparer(path), _sortDirection));
    }

    /// <summary>
    /// The grid sorts when a column is clicked, not when a reading changes
    /// under it. Only sorted again when a row is out of place, as most polls
    /// leave them all where they were.
    /// </summary>
    private void OnListRefreshed(object? sender, EventArgs e)
    {
        if (_sortColumn is not { SortMemberPath: { Length: > 0 } path } || SensorsGrid.CollectionView is not DataGridCollectionView view)
        {
            return;
        }

        var groups = new GroupOrder();
        var column = new PropertyComparer(path);
        var rows = view.Cast<object>().ToList();
        for (var i = 1; i < rows.Count; i++)
        {
            var order = groups.Compare(rows[i - 1], rows[i]);
            if (order == 0)
            {
                order = column.Compare(rows[i - 1], rows[i]);
                order = _sortDirection == ListSortDirection.Descending ? -order : order;
            }

            if (order > 0)
            {
                view.Refresh();
                return;
            }
        }
    }

    private void OnStatusChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: SensorStatusFilter filter } chip || _list is null)
        {
            return;
        }

        var additive = (_lastPointerModifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != 0;
        _lastPointerModifiers = KeyModifiers.None;
        _list.SelectStatus(filter.Status, additive);

        // The click has already flipped the chip; the list has the last word.
        chip.IsChecked = filter.IsActive;
    }

    private void OnAllChipClick(object? sender, RoutedEventArgs e)
    {
        _list?.ShowAllStatusesCommand.Execute(null);
        AllChip.IsChecked = true;
    }

    private sealed class GroupOrder : IComparer
    {
        public int Compare(object? x, object? y) =>
            ((x as SensorItemViewModel)?.ListGroup?.Order ?? 0).CompareTo((y as SensorItemViewModel)?.ListGroup?.Order ?? 0);
    }
}
