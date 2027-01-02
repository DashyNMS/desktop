using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Adds ports to a port group - see <see cref="AddPortsToGroupViewModel"/>.</summary>
public partial class AddPortsToGroupWindow : Window
{
    /// <summary>For the designer.</summary>
    public AddPortsToGroupWindow()
    {
        InitializeComponent();
    }

    public AddPortsToGroupWindow(AddPortsToGroupViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += (_, saved) =>
        {
            Saved = saved;
            Close();
        };
        UnsavedChangesGuard.Attach(this, viewModel, () => Saved);
        Opened += (_, _) => SearchBox.Focus();
    }

    /// <summary>True once the ports were added.</summary>
    public bool Saved { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
