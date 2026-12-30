using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Server → Poller Performance - see <see cref="PollerPerformanceViewModel"/>.</summary>
public partial class PollerPerformanceView : UserControl
{
    public PollerPerformanceView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Picks a chip's view and keeps the chip checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnFilterChipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PollerPerformanceViewModel viewModel && sender is ToggleButton { Tag: DevicePollFilter filter } chip)
        {
            viewModel.Filter = filter;
            chip.IsChecked = true;
        }
    }
}
