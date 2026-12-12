using Avalonia.Controls;
using Avalonia.Input;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

public partial class ConfirmDialog : Window
{
    private readonly ConfirmDialogViewModel? _viewModel;

    /// <summary>For the designer.</summary>
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(ConfirmDialogViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose += OnRequestClose;

        // Focus the typed-confirmation box when one is required, else the safe choice.
        Opened += (_, _) =>
        {
            if (viewModel.RequiresTypedConfirmation)
            {
                ConfirmationInputBox.Focus();
            }
            else
            {
                (viewModel.IsDestructive && viewModel.ShowCancel ? CancelButton : ConfirmButton).Focus();
            }
        };
    }

    /// <summary>True once the confirm button was chosen; closing any other way is a no.</summary>
    public bool Confirmed { get; private set; }

    private void OnDragHeader(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnRequestClose(object? sender, bool confirmed)
    {
        _viewModel!.RequestClose -= OnRequestClose;
        Confirmed = confirmed;
        Close();
    }
}
