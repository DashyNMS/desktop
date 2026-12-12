using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>
/// Right-hand drawer for adding dashboard widgets (#674). Leaves the dashboard
/// grid visible beside it, resets scroll to the top on open and filter changes,
/// focuses the search box on open, and supports keyboard multi-select (Down,
/// Space, Enter, Esc).
/// </summary>
public sealed partial class WidgetPickerDrawer : UserControl
{
    private WidgetPickerViewModel? _viewModel;

    public WidgetPickerDrawer()
    {
        InitializeComponent();

        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        WidgetList.AddHandler(KeyDownEvent, OnWidgetKeyDown, RoutingStrategies.Tunnel);
        WidgetList.Tapped += OnWidgetTapped;
        WidgetList.DoubleTapped += OnWidgetDoubleTapped;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as WidgetPickerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            ResetScrollAndFocus();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WidgetPickerViewModel.SearchText) or nameof(WidgetPickerViewModel.SelectedCategory))
        {
            ResetScrollToTop();
        }
    }

    /// <summary>Resets the card list scroll offset to the top and focuses search when the drawer opens.</summary>
    public void ResetScrollAndFocus()
    {
        ResetScrollToTop();
        Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>Scrolls the widget grid back to the top so the first row is never clipped on open or filter change.</summary>
    public void ResetScrollToTop()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (WidgetList.Scroll is ScrollViewer scrollViewer)
            {
                scrollViewer.Offset = default;
            }
            else if (WidgetList.FindDescendantOfType<ScrollViewer>() is { } descendant)
            {
                descendant.Offset = default;
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && WidgetList.ItemCount > 0)
        {
            FocusSelectedCard();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel?.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnWidgetKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (e.Key == Key.Space && WidgetList.SelectedItem is WidgetCatalogEntry entry)
        {
            _viewModel.Toggle(entry);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _viewModel.AddChosenOrFocused();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnWidgetTapped(object? sender, TappedEventArgs e)
    {
        if (CardAt(e) is { IsAvailable: true } entry)
        {
            _viewModel?.Toggle(entry);
        }
    }

    private void OnWidgetDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (CardAt(e) is { IsAvailable: true } entry)
        {
            _viewModel?.AddNow(entry);
        }
    }

    private static WidgetCatalogEntry? CardAt(RoutedEventArgs e)
        => (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as WidgetCatalogEntry;

    private void FocusSelectedCard()
    {
        if (WidgetList.SelectedIndex < 0)
        {
            WidgetList.SelectedIndex = 0;
        }

        WidgetList.ContainerFromIndex(WidgetList.SelectedIndex)?.Focus(NavigationMethod.Directional);
    }
}
