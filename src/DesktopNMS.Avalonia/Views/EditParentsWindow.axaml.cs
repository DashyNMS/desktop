using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Sets what one or more devices depend on - see <see cref="EditParentsViewModel"/>.</summary>
public partial class EditParentsWindow : Window
{
    private readonly EditParentsViewModel? _viewModel;

    /// <summary>For the designer.</summary>
    public EditParentsWindow()
    {
        InitializeComponent();
    }

    public EditParentsWindow(EditParentsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;
        UnsavedChangesGuard.Attach(this, viewModel, () => Saved);
        Opened += (_, _) => SearchBox.Focus();
    }

    /// <summary>True once the parents were saved.</summary>
    public bool Saved { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnRequestClose(object? sender, bool saved)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Saved = saved;
        Close();
    }
}
