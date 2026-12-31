using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Routing → BGP, OSPF or VRFs (#132) - see <see cref="RoutingPageViewModel"/>.</summary>
public partial class RoutingPageView : UserControl
{
    /// <summary>Room for a row's state, device and an IPv6 peer.</summary>
    private const double MinCardWidth = 580;

    /// <summary>A VRF's row has no state to make room for.</summary>
    private const double MinVrfCardWidth = 450;

    private bool _hasColumns;
    private (Button Button, object? Item, bool IsVisible)? _focused;

    public RoutingPageView()
    {
        InitializeComponent();
        RoutingGrid.DoubleTapped += OnRowDoubleTapped;

        // The cards fill the list, but in a small window they scroll sideways as the table does, rather than lose what each row is.
        GroupsScroller.SizeChanged += (_, e) => GroupsList.Width = Math.Max(DataContext is VrfsPageViewModel ? MinVrfCardWidth : MinCardWidth, e.NewSize.Width - GroupsScroller.Padding.Left - GroupsScroller.Padding.Right);
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>
    /// Each page has its own view, so what the others' columns are for goes
    /// for good. The layout's name follows, as a saved one is matched by the
    /// number of columns.
    /// </summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_hasColumns || DataContext is not RoutingPageViewModel { Page: var page } viewModel)
        {
            return;
        }

        _hasColumns = true;
        viewModel.GroupsChanging += RememberFocus;
        viewModel.GroupsChanged += RestoreFocus;
        string[] headers = page switch
        {
            MainTab.RoutingBgp => ["State", "Device", "Peer", "Remote AS", "Up for"],
            MainTab.RoutingOspf => ["State", "Device", "Neighbour", "Router ID", "Interface", "Version"],
            _ => ["Name", "Device", "Route distinguisher", "Local AS", "Interfaces"],
        };
        foreach (var column in RoutingGrid.Columns.Where(c => !headers.Contains((string?)c.Header)).ToList())
        {
            RoutingGrid.Columns.Remove(column);
        }

        GridLayoutMemory.SetKey(RoutingGrid, page.ToString());
    }

    /// <summary>Notes which heading, row or device link has the keyboard focus before the cards move (#876).</summary>
    private void RememberFocus()
    {
        // What it's for is noted too, as a button taken away no longer says.
        _focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button button && GroupsList.IsVisualAncestorOf(button)
            ? (button, button.DataContext, button.Classes.Contains(":focus-visible"))
            : null;
    }

    /// <summary>Gives it to the button that took the place of one that was built afresh.</summary>
    private void RestoreFocus()
    {
        if (_focused is not var (old, item, isVisible))
        {
            return;
        }

        _focused = null;
        GroupsList.UpdateLayout();
        if (!old.IsFocused)
        {
            GroupsList.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => IsSame(b.DataContext, item) && b.Classes.Contains("link") == old.Classes.Contains("link"))
                ?.Focus(isVisible ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
    }

    /// <summary>A row whose AS, router or name changed is in another card, as another row for the same item.</summary>
    private static bool IsSame(object? now, object? before) =>
        ReferenceEquals(now, before) || (now is RoutingGroupRowViewModel row && before is RoutingGroupRowViewModel old && row.Item.Id == old.Item.Id);

    /// <summary>Picks a chip and keeps it checked, as a click on the one in use would otherwise uncheck it.</summary>
    private void OnStateChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { DataContext: RoutingStateOption option } chip)
        {
            option.IsSelected = true;
            chip.IsChecked = true;
        }
    }

    /// <summary>A row in a group (#876) shows its details beside the cards, as one in the table does.</summary>
    private void OnGroupedRowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RoutingGroupRowViewModel row } && DataContext is RoutingPageViewModel viewModel)
        {
            viewModel.Selected = row.Item;
        }
    }

    private void OnGroupedRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: RoutingGroupRowViewModel row } && DataContext is RoutingPageViewModel viewModel)
        {
            viewModel.OpenDeviceCommand.Execute(row.Item);
        }
    }

    /// <summary>A double-click on a row opens its device; one on a header, or on a link of the row's own, doesn't.</summary>
    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is RoutingItemViewModel row
            && DataContext is RoutingPageViewModel viewModel)
        {
            viewModel.OpenDeviceCommand.Execute(row);
        }
    }
}
