using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Changes or clears a port's description - see <see cref="EditPortDescriptionViewModel"/>.</summary>
public partial class EditPortDescriptionWindow : Window
{
    private bool _finished;

    /// <summary>For the designer.</summary>
    public EditPortDescriptionWindow()
    {
        InitializeComponent();
    }

    public EditPortDescriptionWindow(EditPortDescriptionViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Finished += (_, edit) =>
        {
            _finished = true;
            Edit = edit;
            Close();
        };
        viewModel.Invalid += (_, _) => FieldCheck.FocusFirst(this);

        // Posted, because the box is only turned on by the binding that follows.
        viewModel.Loaded += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            DescriptionBox.Focus();
            DescriptionBox.SelectAll();
        });
        UnsavedChangesGuard.Attach(this, viewModel, () => _finished);
        Opened += (_, _) => viewModel.LoadCommand.Execute(null);
    }

    /// <summary>What was saved, or null if nothing was.</summary>
    public PortDescriptionEdit? Edit { get; private set; }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
