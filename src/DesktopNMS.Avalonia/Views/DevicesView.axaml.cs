using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class DevicesView : UserControl
{
    private DeviceListViewModel? _viewModel;
    private DataGridColumn? _sortColumn;
    private ListSortDirection _sortDirection;
    private DataGridColumnHeader? _rightClickedHeader;
    private KeyModifiers _lastPointerModifiers;

    public DevicesView()
    {
        InitializeComponent();

        DeviceGrid.SelectionChanged += (_, _) =>
            _viewModel?.UpdateSelectedDevices(DeviceGrid.SelectedItems.OfType<DeviceItemViewModel>());
        DeviceGrid.DoubleTapped += OnGridDoubleTapped;
        DeviceGrid.Sorting += OnGridSorting;

        // The rows' menu belongs to the whole grid and takes every right-click,
        // so a right-press on a header is noted here, and its opening is turned
        // into the column picker instead.
        DeviceGrid.AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel);
        if (DeviceGrid.ContextMenu is { } rowMenu)
        {
            rowMenu.Opening += OnRowMenuOpening;
        }

        // Capture modifier keys only for state-chip pointer presses; clear on keyboard input so keyboard activation never inherits stale pointer modifiers.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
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
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.FilterPopover.Applied -= OnFiltersApplied;
        }

        _viewModel = DataContext as DeviceListViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.FilterPopover.Applied += OnFiltersApplied;
        }

        ApplyPinColumnVisibility();
    }

    /// <summary>The pin column follows Settings' pinned devices option (#98); a column can't be bound, so it's set here.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceListViewModel.PinningEnabled))
        {
            ApplyPinColumnVisibility();
        }
    }

    private void ApplyPinColumnVisibility() => DeviceGrid.Columns[0].IsVisible = _viewModel?.PinningEnabled != false;

    private void OnFiltersFlyoutOpening(object? sender, EventArgs e) => _viewModel?.FilterPopover.Open();

    private void OnFiltersApplied(object? sender, EventArgs e) => FiltersButton.Flyout?.Hide();

    private void OnRecentItemClick(object? sender, RoutedEventArgs e) => RecentButton.Flyout?.Hide();

    private void OnColumnsButtonClick(object? sender, RoutedEventArgs e) => ShowColumnsMenu(ColumnsButton);

    private void OnAllStatesClick(object? sender, RoutedEventArgs e)
    {
        _viewModel?.SelectAllStates();
        if (sender is ToggleButton button && _viewModel is not null)
        {
            button.IsChecked = _viewModel.IsAllStatesSelected;
        }
    }

    private void OnStateFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: DeviceState state } button || _viewModel is null)
        {
            return;
        }

        var additive = _lastPointerModifiers.HasFlag(KeyModifiers.Control)
            || _lastPointerModifiers.HasFlag(KeyModifiers.Shift);
        _lastPointerModifiers = KeyModifiers.None;

        _viewModel.SelectStateFilter(state, additive);

        button.IsChecked = state switch
        {
            DeviceState.Up => _viewModel.IsUpFilterActive,
            DeviceState.Down => _viewModel.IsDownFilterActive,
            DeviceState.Maintenance => _viewModel.IsMaintenanceFilterActive,
            _ => _viewModel.IsDisabledFilterActive,
        };
    }

    /// <summary>A double-click on a row opens the device.</summary>
    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is not null
            && _viewModel?.ShowDeviceDetailCommand.CanExecute(null) == true)
        {
            _viewModel.ShowDeviceDetailCommand.Execute(null);
        }
    }

    /// <summary>
    /// Sorting by a column keeps pinned devices on top: the grid's own sort
    /// would replace the list's pinned-first order with just the column's.
    /// A first click sorts ascending, the next descending, and so on.
    /// </summary>
    private void OnGridSorting(object? sender, DataGridColumnEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Column.SortMemberPath) || DeviceGrid.CollectionView is not DataGridCollectionView view)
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
            view.SortDescriptions.Clear();
            // Comparers, not paths: see DataGridSorting for why a path sort reads nothing here.
            view.SortDescriptions.Add(DataGridSortDescription.FromComparer(new PropertyComparer(nameof(DeviceItemViewModel.IsPinned)), ListSortDirection.Descending));
            view.SortDescriptions.Add(DataGridSortDescription.FromComparer(new PropertyComparer(e.Column.SortMemberPath), _sortDirection));
        }
    }

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _rightClickedHeader = e.GetCurrentPoint(DeviceGrid).Properties.IsRightButtonPressed
            ? (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true)
            : null;
    }

    /// <summary>
    /// Right-clicking a column header picks the columns shown (#40); anywhere
    /// else in the grid gets the rows' own menu as usual.
    /// </summary>
    private void OnRowMenuOpening(object? sender, CancelEventArgs e)
    {
        if (_rightClickedHeader is not { } header)
        {
            return;
        }

        _rightClickedHeader = null;
        e.Cancel = true;
        ShowColumnsMenu(header);
    }

    private void ShowColumnsMenu(Control anchor)
    {
        var menu = new ContextMenu();
        var items = new List<MenuItem>();

        // Built fresh each time from the grid's own columns; the pin column has no name to show.
        foreach (var column in DeviceGrid.Columns.Where(c => c.Header is string { Length: > 0 }))
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = (string)column.Header! },
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = column.IsVisible,
            };

            item.Click += (_, _) =>
            {
                // Never hide the last column showing.
                if (column.IsVisible && DeviceGrid.Columns.Count(c => c.IsVisible && c.Header is string { Length: > 0 }) <= 1)
                {
                    item.IsChecked = true;
                    return;
                }

                column.IsVisible = !column.IsVisible;
                item.IsChecked = column.IsVisible;
            };

            items.Add(item);
        }

        menu.ItemsSource = items;
        menu.Open(anchor);
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var hitStateChip = (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is { } chip
            && chip.Classes.Contains("state");
        _lastPointerModifiers = hitStateChip ? e.KeyModifiers : KeyModifiers.None;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e) =>
        _lastPointerModifiers = KeyModifiers.None;
}
