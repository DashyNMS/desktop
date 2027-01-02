using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Creates a port group - see <see cref="NewPortGroupViewModel"/>.</summary>
public partial class NewPortGroupWindow : Window
{
    /// <summary>For the designer.</summary>
    public NewPortGroupWindow()
    {
        InitializeComponent();
    }

    public NewPortGroupWindow(NewPortGroupViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Created += (_, name) =>
        {
            CreatedName = name;
            Close();
        };
        viewModel.Invalid += (_, _) => FieldCheck.FocusFirst(this);
        UnsavedChangesGuard.Attach(this, viewModel, () => CreatedName is not null);
        Opened += (_, _) => NameBox.Focus();
    }

    /// <summary>What the group was called, once it was created.</summary>
    public string? CreatedName { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
