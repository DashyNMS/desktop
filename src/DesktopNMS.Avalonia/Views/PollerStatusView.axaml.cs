using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Server → Poller Status - see <see cref="PollerStatusViewModel"/>.</summary>
public partial class PollerStatusView : UserControl
{
    /// <summary>Room for a row's state, name and figures.</summary>
    private const double MinCardWidth = 520;

    private PollerStatusViewModel? _viewModel;
    private (Button Button, object? Item, object? Group, bool IsVisible)? _focused;
    private (Button Button, PollerGroupViewModel Group)? _left;
    private Window? _window;

    public PollerStatusView()
    {
        InitializeComponent();

        // The cards fill the list, but in a small window they scroll sideways as the table does, rather than lose what each row is.
        GroupsScroller.SizeChanged += (_, e) => GroupsList.Width = Math.Max(MinCardWidth, e.NewSize.Width - GroupsScroller.Padding.Left - GroupsScroller.Padding.Right);
        GroupsList.AddHandler(LostFocusEvent, OnCardLostFocus, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window = null;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is { } old)
        {
            old.GroupsChanging -= RememberFocus;
            old.GroupsChanged -= RestoreFocus;
        }

        _viewModel = DataContext as PollerStatusViewModel;
        if (_viewModel is { } now)
        {
            now.GroupsChanging += RememberFocus;
            now.GroupsChanged += RestoreFocus;
        }
    }

    /// <summary>A poller in a group shows its details beside the cards, as one in the table does.</summary>
    private void OnGroupedRowClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PollerGroupRowViewModel row } && _viewModel is { } viewModel)
        {
            viewModel.Selected = row.Item;
        }
    }

    /// <summary>
    /// A card's maintenance buttons go once they've done their job (#881), which
    /// would leave the keyboard nowhere. Put into maintenance goes while its
    /// dialog is open, so that one is seen to when the window is back in front.
    /// </summary>
    private void OnCardLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { DataContext: PollerGroupViewModel group } button)
        {
            _left = (button, group);
            Dispatcher.UIThread.Post(FocusCardLeftBehind);
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(FocusCardLeftBehind);

    /// <summary>Moves on to the card's heading, if the button that had the focus can't be used any more and nothing else has taken it.</summary>
    private void FocusCardLeftBehind()
    {
        if (_left is not var (button, group) || _window is not { IsActive: true } window)
        {
            return;
        }

        _left = null;
        if (window.FocusManager?.GetFocusedElement() is null or Window && !(button.IsEffectivelyVisible && button.IsEffectivelyEnabled))
        {
            GroupsList.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => ReferenceEquals(b.DataContext, group) && b.Classes.Contains("groupHeader"))
                ?.Focus(NavigationMethod.Tab);
        }
    }

    /// <summary>Notes which button has the keyboard focus before the cards move, as on Routing's grouped pages (#876).</summary>
    private void RememberFocus()
        => _focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button button && GroupsList.IsVisualAncestorOf(button)
            ? (button, button.DataContext, button.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.DataContext is PollerGroupViewModel)?.DataContext, button.Classes.Contains(":focus-visible"))
            : null;

    /// <summary>
    /// Gives it to the button that took the place of one that was built afresh. A
    /// device that's been polled has no row any more, so its card's heading takes
    /// it, or the first one if the card went too.
    /// </summary>
    private void RestoreFocus()
    {
        if (_focused is not var (old, item, group, isVisible))
        {
            return;
        }

        _focused = null;
        GroupsList.UpdateLayout();
        if (!old.IsFocused)
        {
            // A card has several buttons, which differ by what they're classed as.
            var classes = old.Classes.Where(c => !c.StartsWith(':')).ToHashSet();
            var buttons = GroupsList.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            var headings = buttons.Where(b => b.Classes.Contains("groupHeader")).ToList();
            (buttons.FirstOrDefault(b => ReferenceEquals(b.DataContext, item) && classes.SetEquals(b.Classes.Where(c => !c.StartsWith(':'))))
                ?? headings.FirstOrDefault(b => ReferenceEquals(b.DataContext, group))
                ?? headings.FirstOrDefault())
                ?.Focus(isVisible ? NavigationMethod.Tab : NavigationMethod.Unspecified);
        }
    }
}
