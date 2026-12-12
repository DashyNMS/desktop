using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public sealed partial class AlertFiltersWindow : Window
{
    private MainViewModel? _viewModel;

    public AlertFiltersWindow()
    {
        InitializeComponent();
        Closed += OnWindowClosed;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.AlertFilterDialog.Applied -= OnFilterApplied;
        }

        _viewModel = DataContext as MainViewModel;
        if (_viewModel is not null)
        {
            _viewModel.AlertFilterDialog.Applied += OnFilterApplied;
        }
    }

    private void OnFilterApplied(object? sender, EventArgs e) => Close();

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.AlertFilterDialog.Applied -= OnFilterApplied;
        }
    }
}
