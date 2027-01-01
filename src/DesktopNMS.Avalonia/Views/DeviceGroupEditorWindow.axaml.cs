using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class DeviceGroupEditorWindow : Window
{
    private readonly DeviceGroupEditorViewModel? _viewModel;

    /// <summary>For the designer.</summary>
    public DeviceGroupEditorWindow()
    {
        InitializeComponent();
    }

    public DeviceGroupEditorWindow(DeviceGroupEditorViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;
        UnsavedChangesGuard.Attach(this, viewModel, () => Saved);
        Opened += (_, _) => NameBox.Focus();
    }

    /// <summary>True once the group was saved.</summary>
    public bool Saved { get; private set; }

    /// <summary>LibreNMS's groups may differ from before the dialog opened, even when a save failed.</summary>
    public bool ChangedOnServer => Saved || _viewModel?.ChangedOnServer == true;

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnRequestClose(object? sender, bool saved)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Saved = saved;
        Close();
    }
}
