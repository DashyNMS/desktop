using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Comparing configurations on the Backups page - see <see cref="BackupCompareViewModel"/>.</summary>
public partial class BackupCompareView : UserControl
{
    private BackupCompareViewModel? _viewModel;

    public BackupCompareView() => InitializeComponent();

    /// <summary>Puts the keyboard on the way back, the first thing on the page.</summary>
    public void FocusBack() => Dispatcher.UIThread.Post(() => BackButton.Focus(), DispatcherPriority.Loaded);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.ScrollRequested -= LinesView.ScrollTo;
            _viewModel.AddRequested -= OnAddRequested;
        }

        _viewModel = DataContext as BackupCompareViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ScrollRequested += LinesView.ScrollTo;
            _viewModel.AddRequested += OnAddRequested;
        }
    }

    /// <summary>Escape goes back, once any flyout it would close has gone.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            _viewModel?.Close();
            e.Handled = true;
        }
    }

    /// <summary>Opens the list of devices to add, once the page is laid out for it to sit under its button.</summary>
    private void OnAddRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (AddButton.IsEffectivelyVisible && AddButton.IsEffectivelyEnabled)
        {
            AddButton.Flyout?.ShowAt(AddButton);
        }
    }, DispatcherPriority.Background);

    /// <summary>The button goes with its row, so the keyboard moves to the row now showing, or to adding another.</summary>
    private void OnRemoveClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        Control? next = OthersList.SelectedIndex >= 0 ? OthersList.ContainerFromIndex(OthersList.SelectedIndex) : null;
        (next ?? AddButton).Focus();
    }, DispatcherPriority.Loaded);

    private void OnPickerChosen(object? sender, EventArgs e)
    {
        AddButton.Flyout?.Hide();
        ReferenceButton.Flyout?.Hide();
    }

    /// <summary>The first page of older versions is read when the list is first opened.</summary>
    private void OnVersionsOpened(object? sender, EventArgs e)
    {
        if (sender is Flyout { Target.DataContext: BackupSideViewModel side })
        {
            side.EnsureVersions();
        }
    }
}
