using Avalonia.Controls;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Suggest parents - see <see cref="SuggestParentsViewModel"/>.</summary>
public partial class SuggestParentsWindow : Window
{
    private readonly SuggestParentsViewModel? _viewModel;

    /// <summary>For the designer.</summary>
    public SuggestParentsWindow()
    {
        InitializeComponent();
    }

    public SuggestParentsWindow(SuggestParentsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;

        // Closing part-way through would leave some set with nobody told which.
        Closing += (_, e) => e.Cancel = viewModel.IsSaving && !Saved;
    }

    /// <summary>True once any parents were set.</summary>
    public bool Saved { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnRequestClose(object? sender, bool saved)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Saved = saved;
        Close();
    }
}
