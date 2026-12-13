using Avalonia.Controls;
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

    /// <summary>The More menu's Copy pattern (#685): the whole rule, which the column shows only one line of.</summary>
    private void OnCopyPattern(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GroupListItemViewModel { Pattern: { Length: > 0 } pattern } })
        {
            UiPlatform.Clipboard.SetText(pattern);
        }
    }
}
