using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class VulnerabilitiesView : UserControl
{
    public VulnerabilitiesView()
    {
        InitializeComponent();
    }

    private void OnAllSeveritiesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is VulnerabilitiesViewModel vm)
        {
            vm.SelectAllSeverities();
        }
    }

    private void OnSeverityFilterClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not VulnerabilitiesViewModel vm ||
            sender is not Control { Tag: string bucket })
        {
            return;
        }

        var additive = TopLevel.GetTopLevel(this) is { } &&
                       (e is PointerEventArgs pe && pe.KeyModifiers.HasFlag(KeyModifiers.Control));
        vm.ToggleSeverityFilter(bucket, additive);
    }

    private void OnFiltersFlyoutOpening(object? sender, EventArgs e)
    {
        if (DataContext is VulnerabilitiesViewModel vm)
        {
            vm.FilterPopover.OpenFromLive();
        }
    }

    private void OnFindingDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is VulnerabilitiesViewModel vm && vm.SelectedFinding is not null)
        {
            vm.OpenDeviceForFinding(vm.SelectedFinding);
        }
    }
}
