using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Devices → Backups - see <see cref="BackupsViewModel"/>.</summary>
public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
        ChangesGrid.DoubleTapped += OnChangeDoubleTapped;
        ChangesGrid.AddHandler(KeyDownEvent, OnChangesKeyDown, RoutingStrategies.Tunnel);
        CompareView.PropertyChanged += (_, e) =>
        {
            // The button that opened the comparison has gone, or the comparison has: the keyboard follows.
            if (e.Property == IsVisibleProperty && IsEffectivelyVisible)
            {
                if (CompareView.IsVisible)
                {
                    CompareView.FocusBack();
                }
                else
                {
                    CompareButton.Focus();
                }
            }
        };
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        if (CompareView.IsVisible)
        {
            return;
        }

        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>Picks a chip's view and keeps the chip checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnFilterChipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is BackupsViewModel viewModel && sender is ToggleButton { Tag: BackupFilter filter } chip)
        {
            viewModel.Filter = filter;
            chip.IsChecked = true;
        }
    }

    /// <summary>Ticks the row for a bulk action; the binding only shows what the view model says.</summary>
    private void OnRowCheckBoxClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is BackupsViewModel viewModel && sender is CheckBox { DataContext: BackupItemViewModel item } box)
        {
            viewModel.ToggleSelection(item);
            box.IsChecked = item.IsSelected;
        }
    }

    /// <summary>A double-click on a change opens what it did; one on a link of the row's own doesn't.</summary>
    private void OnChangeDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is ConfigChangeItemViewModel change)
        {
            SeeChange(change);
        }
    }

    /// <summary>Enter on a change does what a double-click does.</summary>
    private void OnChangesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is not Button && ChangesGrid.SelectedItem is ConfigChangeItemViewModel change)
        {
            SeeChange(change);
            e.Handled = true;
        }
    }

    private void SeeChange(ConfigChangeItemViewModel change) => (DataContext as BackupsViewModel)?.SeeChangeCommand.Execute(change);
}
