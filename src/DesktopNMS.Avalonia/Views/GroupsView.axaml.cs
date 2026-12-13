using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>The Groups tab - see <see cref="GroupsViewModel"/>.</summary>
public partial class GroupsView : UserControl
{
    public GroupsView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// An All / Static / Dynamic chip: picks that view and puts every chip
    /// back in step, since a click on the chip in use would otherwise
    /// uncheck it while the filter stays the same (#685).
    /// </summary>
    private void OnTypeChipClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not GroupsViewModel viewModel || sender is not ToggleButton { Tag: string type } chip)
        {
            return;
        }

        switch (type)
        {
            case "static":
                viewModel.IsStaticOnly = true;
                break;
            case "dynamic":
                viewModel.IsDynamicOnly = true;
                break;
            default:
                viewModel.IsAllTypes = true;
                break;
        }

        chip.IsChecked = true;
    }

    /// <summary>The More menu's Copy pattern (#685): the whole rule, which the column shows only one line of.</summary>
    private void OnCopyPattern(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GroupListItemViewModel { Pattern: { Length: > 0 } pattern } })
        {
            UiPlatform.Clipboard.SetText(pattern);
        }
    }
}
