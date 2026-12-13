using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>The Logs tab's Event log and Alert log - see <see cref="FleetLogsViewModel"/>.</summary>
public partial class FleetLogsView : UserControl
{
    public FleetLogsView()
    {
        InitializeComponent();

        EventsGrid.DoubleTapped += OnRowDoubleTapped;
        AlertsGrid.DoubleTapped += OnRowDoubleTapped;
        AlertsGrid.LoadingRow += OnLoadingAlertRow;
        AlertsGrid.UnloadingRow += OnUnloadingAlertRow;
        AlertsGrid.AddHandler(KeyDownEvent, OnAlertsGridPreviewKeyDown, RoutingStrategies.Tunnel);
        AlertsGrid.KeyDown += OnAlertsGridKeyDown;
    }

    /// <summary>Puts the caret in the log search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Double-clicking an entry opens that device's log in Device Details.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source
            && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridDetailsPresenter>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true) is { DataContext: FleetEventRow or FleetAlertRow }
            && DataContext is FleetLogsViewModel viewModel
            && viewModel.OpenSelectedCommand.CanExecute(null))
        {
            viewModel.OpenSelectedCommand.Execute(null);
        }
    }

    // An alert log row's raw detail drawer opens under its row while expanded (#677).
    // DataGrid sets AreDetailsVisible itself when creating/recycling rows, outranking
    // a style binding, so we mirror FleetAlertRow.IsExpanded here (same as AlertsView).
    private void OnLoadingAlertRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is FleetAlertRow row)
        {
            e.Row.AreDetailsVisible = row.IsExpanded;
            row.PropertyChanged += OnAlertRowPropertyChanged;
        }
    }

    private void OnUnloadingAlertRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is FleetAlertRow row)
        {
            row.PropertyChanged -= OnAlertRowPropertyChanged;
        }
    }

    private void OnAlertRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FleetAlertRow.IsExpanded) || sender is not FleetAlertRow row)
        {
            return;
        }

        var gridRow = AlertsGrid.GetVisualDescendants()
            .OfType<DataGridRow>()
            .FirstOrDefault(r => ReferenceEquals(r.DataContext, row));
        if (gridRow is not null)
        {
            gridRow.AreDetailsVisible = row.IsExpanded;
        }
    }

    /// <summary>
    /// Tunnel handler for Right/Left arrow expansion so DataGrid cell navigation does not
    /// swallow them first; ignores events inside the expanded drawer so caret movement works (#677).
    /// </summary>
    private void OnAlertsGridPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Right or Key.Left)
            || DataContext is not FleetLogsViewModel { SelectedAlert: { HasDetail: true } selected }
            || (e.Source as Visual)?.FindAncestorOfType<DataGridDetailsPresenter>(includeSelf: true) is not null)
        {
            return;
        }

        if (e.Key == Key.Right && !selected.IsExpanded)
        {
            selected.IsExpanded = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Left && selected.IsExpanded)
        {
            selected.IsExpanded = false;
            e.Handled = true;
        }
    }

    /// <summary>Bubble handler for Space to toggle the selected alert row's raw detail (#677).</summary>
    private void OnAlertsGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space
            && DataContext is FleetLogsViewModel { SelectedAlert: { HasDetail: true } selected }
            && (e.Source as Visual)?.FindAncestorOfType<DataGridDetailsPresenter>(includeSelf: true) is null)
        {
            selected.IsExpanded = !selected.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnIntervalOptionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: GraylogIntervalOption option }
            && DataContext is FleetLogsViewModel viewModel)
        {
            viewModel.SelectedAutoUpdateInterval = option;
            IntervalButton.Flyout?.Hide();
        }
    }
}
