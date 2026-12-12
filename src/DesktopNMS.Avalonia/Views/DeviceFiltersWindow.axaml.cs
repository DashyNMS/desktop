using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public sealed partial class DeviceFiltersWindow : Window
{
    private DeviceListViewModel? _viewModel;

    public DeviceFiltersWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _viewModel = DataContext as DeviceListViewModel;
        if (_viewModel is not null)
        {
            _viewModel.FilterPopover.Open();
            _viewModel.FilterPopover.Applied += OnApplied;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.FilterPopover.Applied -= OnApplied;
        }
    }

    private void OnApplied(object? sender, EventArgs e) => Close();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
