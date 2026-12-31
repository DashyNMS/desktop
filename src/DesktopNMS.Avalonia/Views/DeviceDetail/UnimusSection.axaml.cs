using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>
/// Device Details' Unimus backups (#115): the grid's selection drives the
/// viewer - one backup views it, two are compared (DeviceDetailViewModel.
/// OnConfigSelectionChanged) - and <see cref="ConfigLinesView"/> shows the lines.
/// </summary>
public partial class UnimusSection : UserControl
{
    private DeviceDetailViewModel? _viewModel;
    private bool _suppressSelectionForward;

    public UnimusSection()
    {
        InitializeComponent();

        BackupsGrid.SelectionChanged += (_, _) =>
        {
            if (!_suppressSelectionForward)
            {
                ForwardSelection();
            }
        };

        // A tick-box click toggles its row in or out of the selection, like
        // ctrl-click - seen tunnelling, before the row would single-select itself.
        BackupsGrid.AddHandler(PointerPressedEvent, OnBackupsPointerPressed, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.ScrollToConfigLineRequested -= OnScrollToLineRequested;
            _viewModel.SelectConfigBackupsRequested -= OnSelectBackupsRequested;
        }

        _viewModel = DataContext as DeviceDetailViewModel;

        if (_viewModel is not null)
        {
            _viewModel.ScrollToConfigLineRequested += OnScrollToLineRequested;
            _viewModel.SelectConfigBackupsRequested += OnSelectBackupsRequested;
        }
    }

    /// <summary>A config change opened from a graph (#753): its backups selected as a click would, so the grid shows what's compared.</summary>
    private void OnSelectBackupsRequested(IReadOnlyList<UnimusBackupItemViewModel> backups)
    {
        _suppressSelectionForward = true;
        BackupsGrid.SelectedItems.Clear();
        foreach (var backup in backups)
        {
            BackupsGrid.SelectedItems.Add(backup);
        }

        _suppressSelectionForward = false;
        ForwardSelection();
        BackupsGrid.ScrollIntoView(backups[0], null);
    }

    private void ForwardSelection() =>
        _viewModel?.OnConfigSelectionChanged(BackupsGrid.SelectedItems.OfType<UnimusBackupItemViewModel>().ToList());

    private void OnBackupsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(BackupsGrid).Properties.IsLeftButtonPressed
            || (e.Source as Visual)?.FindAncestorOfType<Border>(includeSelf: true) is not { DataContext: UnimusBackupItemViewModel item } tick
            || !tick.Classes.Contains("tick"))
        {
            return;
        }

        e.Handled = true;
        var desired = BackupsGrid.SelectedItems.OfType<UnimusBackupItemViewModel>().ToList();
        if (!desired.Remove(item))
        {
            desired.Add(item);
        }

        _suppressSelectionForward = true;
        BackupsGrid.SelectedItems.Clear();
        foreach (var backup in desired)
        {
            BackupsGrid.SelectedItems.Add(backup);
        }

        _suppressSelectionForward = false;
        ForwardSelection();
    }

    private void OnScrollToLineRequested(int? row) => LinesView.ScrollTo(row);
}
