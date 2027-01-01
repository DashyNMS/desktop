using System;
using Avalonia.Controls;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.DeviceDetail;

/// <summary>Device Details' Edit - the Edit* members of DeviceDetailViewModel.</summary>
public partial class EditSection : UserControl
{
    private DeviceDetailViewModel? _viewModel;

    public EditSection()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(DataContext as DeviceDetailViewModel);
        AttachedToVisualTree += (_, _) => Follow(DataContext as DeviceDetailViewModel);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    private void Follow(DeviceDetailViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.EditNeedsCorrection -= OnNeedsCorrection;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.EditNeedsCorrection += OnNeedsCorrection;
        }
    }

    private void OnNeedsCorrection(object? sender, EventArgs e) => FieldCheck.FocusFirst(this);
}
