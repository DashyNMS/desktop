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

/// <summary>
/// Opens an alert log row's raw detail beneath it, by its own button, Space or
/// the left and right arrows (#677). The network Alert log and a device's
/// Alert history behave the same.
/// </summary>
internal static class AlertRowDetails
{
    public static void Attach(DataGrid grid)
    {
        // DataGrid sets AreDetailsVisible itself when creating and recycling rows,
        // outranking a style binding, so each row's IsExpanded is mirrored here.
        void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ExpandableAlertRow.IsExpanded) && sender is ExpandableAlertRow row
                && grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => ReferenceEquals(r.DataContext, row)) is { } gridRow)
            {
                gridRow.AreDetailsVisible = row.IsExpanded;
            }
        }

        grid.LoadingRow += (_, e) =>
        {
            if (e.Row.DataContext is ExpandableAlertRow row)
            {
                e.Row.AreDetailsVisible = row.IsExpanded;
                row.PropertyChanged += OnRowPropertyChanged;
            }
        };
        grid.UnloadingRow += (_, e) =>
        {
            if (e.Row.DataContext is ExpandableAlertRow row)
            {
                row.PropertyChanged -= OnRowPropertyChanged;
            }
        };

        // Tunnelled, so the grid's own cell navigation doesn't take the arrows first.
        grid.AddHandler(InputElement.KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        grid.KeyDown += OnKeyDown;
    }

    private static void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Right or Key.Left) || Selected(sender, e) is not { } row)
        {
            return;
        }

        var expand = e.Key == Key.Right;
        if (row.IsExpanded != expand)
        {
            row.IsExpanded = expand;
            e.Handled = true;
        }
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Selected(sender, e) is { } row)
        {
            row.IsExpanded = !row.IsExpanded;
            e.Handled = true;
        }
    }

    /// <summary>The selected row, if it has detail and the key wasn't pressed inside the drawer, where it moves the caret.</summary>
    private static ExpandableAlertRow? Selected(object? sender, KeyEventArgs e) =>
        sender is DataGrid { SelectedItem: ExpandableAlertRow { HasDetail: true } row }
        && (e.Source as Visual)?.FindAncestorOfType<DataGridDetailsPresenter>(includeSelf: true) is null
            ? row
            : null;
}
