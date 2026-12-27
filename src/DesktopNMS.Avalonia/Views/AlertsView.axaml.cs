using System;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public sealed partial class AlertsView : UserControl
{
    private MainViewModel? _viewModel;
    private bool _syncingSelection;

    public AlertsView()
    {
        InitializeComponent();

        AlertGrid.SelectionChanged += OnGridSelectionChanged;
        AlertGrid.DoubleTapped += OnGridDoubleTapped;
        AlertGrid.LoadingRow += OnLoadingRow;
        AlertGrid.UnloadingRow += OnUnloadingRow;
        AlertGrid.KeyDown += OnGridKeyDown;

        // Tunnelling, so a shift-click on a severity count is seen before it toggles,
        // and clicking a row's selection checkbox toggles it without clearing other rows.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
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
            _viewModel.SelectionSyncRequested -= OnSelectionSyncRequested;
            _viewModel.AlertFilterPopover.Applied -= OnFiltersApplied;
        }

        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.SelectionSyncRequested += OnSelectionSyncRequested;
            _viewModel.AlertFilterPopover.Applied += OnFiltersApplied;
        }
    }

    /// <summary>Starts each visit from the applied filter: closing without Apply leaves no trace (#722).</summary>
    private void OnFiltersFlyoutOpening(object? sender, EventArgs e) => _viewModel?.AlertFilterPopover.Open();

    /// <summary>
    /// Enter in the group search applies, as it did in the dialog this replaced.
    /// A default button can't do it: inside a popup's own window it never sees the key.
    /// A focused button or checkbox handles Enter itself, so it doesn't reach here.
    /// </summary>
    private void OnFiltersKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel is not null)
        {
            _viewModel.AlertFilterPopover.ApplyCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnFiltersApplied(object? sender, EventArgs e) => FiltersButton.Flyout?.Hide();

    /// <summary>Keeps an alert selected from elsewhere - a toast, the Devices tab - in view.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedAlert)
            && _viewModel is { IsFlatView: true, SelectedAlert: { } selected })
        {
            AlertGrid.ScrollIntoView(selected, null);
        }
        else if (e.PropertyName == nameof(MainViewModel.ShowBulkBar) && _viewModel is { ShowBulkBar: false })
        {
            BulkNoteBox.IsVisible = false;
        }
    }

    /// <summary>Syncs DataGrid.SelectedItems when selection changes via checkboxes, Clear selection or Group by rule (#671).</summary>
    private void OnSelectionSyncRequested(object? sender, EventArgs e)
    {
        if (_viewModel is null || _syncingSelection)
        {
            return;
        }

        _syncingSelection = true;
        try
        {
            AlertGrid.SelectedItems.Clear();
            foreach (var alert in _viewModel.SelectedAlerts)
            {
                AlertGrid.SelectedItems.Add(alert);
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    // A grouped alert's faults show under its row while it's expanded (#353).
    // The grid sets each row's AreDetailsVisible itself as it creates or
    // recycles the row, which outranks a style binding, so the row follows the
    // alert from here instead: setting it on the row also makes the grid keep
    // that choice for the row while it scrolls.

    private void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is AlertItemViewModel alert)
        {
            e.Row.AreDetailsVisible = alert.IsExpanded;
            alert.PropertyChanged += OnAlertPropertyChanged;
        }
    }

    private void OnUnloadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is AlertItemViewModel alert)
        {
            alert.PropertyChanged -= OnAlertPropertyChanged;
        }
    }

    private void OnAlertPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AlertItemViewModel.IsExpanded)
            && sender is AlertItemViewModel alert
            && AlertGrid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => ReferenceEquals(r.DataContext, alert)) is { } row)
        {
            row.AreDetailsVisible = alert.IsExpanded;
        }
    }

    /// <summary>The grid's several selected rows, which can't be bound, passed to the view model.</summary>
    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection)
        {
            return;
        }

        _viewModel?.UpdateSelectedAlerts(AlertGrid.SelectedItems.OfType<AlertItemViewModel>());
    }

    /// <summary>Keyboard activation of a flat-list row checkbox (#671).</summary>
    private void OnAlertRowCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is CheckBox { DataContext: AlertItemViewModel alert })
        {
            _viewModel.SetAlertSelected(alert, !alert.IsSelected);
            e.Handled = true;
        }
    }

    /// <summary>Toggles an alert's selection checkbox inside the Group by rule list (#671).</summary>
    private void OnGroupAlertCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is CheckBox { DataContext: AlertItemViewModel alert })
        {
            _viewModel.SetAlertSelected(alert, !alert.IsSelected);
            e.Handled = true;
        }
    }

    /// <summary>Selects an alert inside an expanded rule group to inspect it in the detail pane (#671).</summary>
    private void OnGroupAlertRowClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null && sender is Control { DataContext: AlertItemViewModel alert })
        {
            _viewModel.SelectSingleAlert(alert);
        }
    }

    /// <summary>Reveals and focuses the inline note input inside the bulk bar (#671).</summary>
    private void OnBulkAddNoteClick(object? sender, RoutedEventArgs e)
    {
        BulkNoteBox.IsVisible = true;
        BulkNoteBox.Focus();
        BulkNoteBox.SelectAll();
    }

    /// <summary>Space on a focused alert row toggles its selection checkbox (#671).</summary>
    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space
            && e.KeyModifiers == KeyModifiers.None
            && _viewModel is { SelectedAlert: { } alert }
            && e.Source is not TextBox
            && (e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) is null)
        {
            _viewModel.SetAlertSelected(alert, !alert.IsSelected);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Opens the device in this app (#158): the alert itself is already in the
    /// detail pane. Only a double-click on a row, not its header, checkbox or details.
    /// </summary>
    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) is not null)
        {
            return;
        }

        if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is not null
            && (e.Source as Visual)?.FindAncestorOfType<DataGridDetailsPresenter>(includeSelf: true) is null
            && _viewModel?.OpenDeviceCommand.CanExecute(null) == true)
        {
            _viewModel.OpenDeviceCommand.Execute(null);
        }
    }

    private void OnAlertMenuOpening(object? sender, CancelEventArgs e) => _viewModel?.RefreshNotificationMenu();

    /// <summary>
    /// Shift-clicking a severity count shows only that severity instead of toggling it;
    /// clicking a row selection checkbox toggles that row without clearing other selected rows (#671).
    /// </summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && (e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) is { Tag: "AlertRowCheckBox", DataContext: AlertItemViewModel alert })
        {
            _viewModel.SetAlertSelected(alert, !alert.IsSelected);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Shift
            && (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is { Tag: AlertSeverity severity } badge
            && badge.Classes.Contains("severity"))
        {
            _viewModel.IsolateSeverity(severity);
            e.Handled = true;
        }
    }
}
