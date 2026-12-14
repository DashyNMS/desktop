using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class VulnerabilitiesView : UserControl
{
    private KeyModifiers _lastPointerModifiers;

    public VulnerabilitiesView()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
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
            sender is not ToggleButton { Tag: string bucket } button)
        {
            return;
        }

        var additive = _lastPointerModifiers.HasFlag(KeyModifiers.Control)
            || _lastPointerModifiers.HasFlag(KeyModifiers.Shift);
        _lastPointerModifiers = KeyModifiers.None;

        vm.ToggleSeverityFilter(bucket, additive);

        button.IsChecked = bucket switch
        {
            "Critical" => vm.IsCriticalFilterActive,
            "High" => vm.IsHighFilterActive,
            "Medium" => vm.IsMediumFilterActive,
            "Low" => vm.IsLowFilterActive,
            _ => false,
        };
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var hitSeverityChip = (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is { Tag: string };
        _lastPointerModifiers = hitSeverityChip ? e.KeyModifiers : KeyModifiers.None;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e) =>
        _lastPointerModifiers = KeyModifiers.None;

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
