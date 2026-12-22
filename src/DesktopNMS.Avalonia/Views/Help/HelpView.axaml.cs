using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Help;

public partial class HelpView : UserControl
{
    /// <summary>Narrower than this, related pages go under the page rather than beside it, so the text keeps its width.</summary>
    private const double RelatedPaneMinWidth = 900;

    private HelpViewModel? _model;

    public HelpView()
    {
        InitializeComponent();
        PageView.ResolveLink = target => _model?.Resolve(target) ?? new DesktopNMS.Core.Help.HelpBrokenLink(target);
        PageView.ResolveImage = target => _model?.Image(target);
        PageView.LinkActivated += (_, target) => _model?.Activate(target);
        PageView.PictureChosen += OnPictureChosen;
        PageArea.SizeChanged += (_, _) => PlaceRelated();
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_model is not null)
        {
            _model.Navigated -= OnNavigated;
            _model.PropertyChanged -= OnModelPropertyChanged;
            _model.SearchFocusRequested -= OnSearchFocusRequested;
        }

        // Before the page is bound: drawing it asks the model where its links go.
        _model = DataContext as HelpViewModel;
        base.OnDataContextChanged(e);
        if (_model is not null)
        {
            _model.Navigated += OnNavigated;
            _model.PropertyChanged += OnModelPropertyChanged;
            _model.SearchFocusRequested += OnSearchFocusRequested;
        }

        PlaceRelated();
    }

    /// <summary>Alt+Left and Alt+Right as in a browser (Cmd+[ and Cmd+] on macOS), Escape out of a search.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _model is null)
        {
            return;
        }

        var back = (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) || (e.Key == Key.OemOpenBrackets && e.KeyModifiers == KeyModifiers.Meta);
        var forward = (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.Alt) || (e.Key == Key.OemCloseBrackets && e.KeyModifiers == KeyModifiers.Meta);
        var command = back ? _model.BackCommand : forward ? _model.ForwardCommand : null;
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _model.IsSearching)
        {
            _model.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HelpViewModel.HasRelated))
        {
            PlaceRelated();
        }
    }

    private void PlaceRelated()
    {
        var beside = PageArea.Bounds.Width >= RelatedPaneMinWidth;
        RelatedPane.IsVisible = beside && _model?.HasRelated == true;
        RelatedBelow.IsVisible = !beside && _model?.HasRelated == true;
    }

    private void OnPictureChosen(object? sender, HelpPictureChosen chosen)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || HelpPictureWindow.For(chosen.Image, chosen.Description) is not { } window)
        {
            return;
        }

        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
        {
            window.FitTo(screen.WorkingArea.Size.ToSize(screen.Scaling));
        }

        Modal.Open(window, owner);
    }

    private void OnSearchFocusRequested(object? sender, EventArgs e) => FocusSearch();

    private void OnPageScrolled(object? sender, ScrollChangedEventArgs e) => _model?.ReadTo(PageScroller.Offset.Y);

    /// <summary>Once the page is laid out: where it was left, or its heading at the top, which is focused so a screen reader starts there.</summary>
    private void OnNavigated(object? sender, HelpNavigation to) => Dispatcher.UIThread.Post(() =>
    {
        if (PageView.FindHeading(to.Anchor) is not { } heading)
        {
            return;
        }

        // Not while someone is typing a search. Before scrolling, as focusing brings the heading into view.
        if (to.MovesFocus && !SearchBox.IsFocused && IsEffectivelyVisible)
        {
            heading.Focus(NavigationMethod.Unspecified);
        }

        var top = to.Anchor is null ? null : heading.TranslatePoint(default, PageContent);
        PageScroller.Offset = new Vector(0, to.Offset ?? (top is { } point ? Math.Max(0, point.Y + PageContent.Margin.Top - 12) : 0));
    }, DispatcherPriority.Background);
}
