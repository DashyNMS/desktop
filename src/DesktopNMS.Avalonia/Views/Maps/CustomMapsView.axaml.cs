using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>A heading row in the custom maps list: a menu group's name.</summary>
public sealed record MapGroupHeading(string Label);

/// <summary>
/// Maps › Custom - connects the canvas's clicks and drags to the view model,
/// and fit requests back to the canvas. Avalonia's ListBox has no grouping,
/// so the maps list is built here with a heading row before each menu group.
/// </summary>
public partial class CustomMapsView : UserControl
{
    private readonly ObservableCollection<object> _rows = new();
    private CustomMapsViewModel? _viewModel;
    private bool _syncingSelection;

    public CustomMapsView()
    {
        InitializeComponent();

        MapList.ItemsSource = _rows;
        MapList.ContainerPrepared += (_, e) => e.Container.Classes.Set("heading", e.Container.DataContext is MapGroupHeading);
        MapList.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection || _viewModel is null)
            {
                return;
            }

            if (MapList.SelectedItem is CustomMapSummary summary)
            {
                _viewModel.SelectedSummary = summary;
            }

            // The change may have been refused (unsaved edits) or landed on a heading.
            SyncSelection();
        };

        MapCanvas.BackgroundClicked += (_, p) => _viewModel?.OnBackgroundClicked(p.X, p.Y);
        MapCanvas.NodeClicked += (_, id) => _viewModel?.OnNodeClicked(id);
        MapCanvas.NodeToggled += (_, id) => _viewModel?.OnNodeToggled(id);
        MapCanvas.BendClicked += (_, at) => _viewModel?.OnBendClicked(at.EdgeId, at.Bend);
        MapCanvas.BendRemoved += (_, at) => _viewModel?.OnBendRemoved(at.EdgeId, at.Bend);
        MapCanvas.NodeActivated += (_, id) => _viewModel?.OnNodeActivated(id);
        MapCanvas.EdgeClicked += (_, id) => _viewModel?.OnEdgeClicked(id);
        MapCanvas.EdgeActivated += (_, id) => _viewModel?.OnEdgeActivated(id);
        MapCanvas.MenuRequested += OnMenuRequested;
        MapCanvas.Describe = hit => _viewModel?.Describe(hit.NodeId, hit.EdgeId);
        MapCanvas.Moved += (_, _) => _viewModel?.OnMoved();
        MapCanvas.KeyDown += OnCanvasKeyDown;
        MapCanvas.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod == NavigationMethod.Tab)
            {
                _viewModel?.BeginKeyboardTraversal();
            }
        };

        // A number out of range, or no name, is ignored as it's typed; leaving the box puts back the
        // one in use. Only a blank name, as one just typed may still be on its way to the map.
        AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox box && (box.Classes.Contains("number") || (box.Classes.Contains("required") && string.IsNullOrWhiteSpace(box.Text))))
            {
                BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateTarget();
            }
        });

        // Tool keys and Ctrl+S anywhere on the page, but never while typing (#684).
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested -= OnFitToViewRequested;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ((INotifyCollectionChanged)_viewModel.MapsView).CollectionChanged -= OnMapsChanged;
        }

        _viewModel = DataContext as CustomMapsViewModel;

        if (_viewModel is not null)
        {
            _viewModel.FitToViewRequested += OnFitToViewRequested;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            ((INotifyCollectionChanged)_viewModel.MapsView).CollectionChanged += OnMapsChanged;
        }

        RebuildList();
    }

    private void OnMapsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildList();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CustomMapsViewModel.SelectedSummary))
        {
            SyncSelection();
        }
        else if (e.PropertyName == nameof(CustomMapsViewModel.IsUnsaved) && _viewModel?.IsUnsaved == true)
        {
            // The starter card that had focus has gone; the new map takes it (#684).
            Dispatcher.UIThread.Post(() => MapCanvas.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
        }
    }

    /// <summary>The maps in their menu groups, a heading before each; ungrouped maps first, as LibreNMS lists them.</summary>
    private void RebuildList()
    {
        var maps = _viewModel?.MapsView.OfType<CustomMapSummary>().ToList() ?? [];
        var groups = maps.GroupBy(m => string.IsNullOrWhiteSpace(m.MenuGroup) ? null : m.MenuGroup.Trim())
            .OrderBy(g => g.Key is not null)
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

        _syncingSelection = true;
        _rows.Clear();
        foreach (var group in groups)
        {
            _rows.Add(new MapGroupHeading((group.Key ?? "Ungrouped").ToUpperInvariant()));
            foreach (var map in group)
            {
                _rows.Add(map);
            }
        }

        _syncingSelection = false;
        SyncSelection();
    }

    private void SyncSelection()
    {
        _syncingSelection = true;
        MapList.SelectedItem = _viewModel?.SelectedSummary is { } summary && _rows.Contains(summary) ? summary : null;
        _syncingSelection = false;
    }

    // Once laid out, so the canvas has the new map (bound) before fitting to it.
    private void OnFitToViewRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(MapCanvas.FitToView, DispatcherPriority.Loaded);

    private void OnFitClick(object? sender, RoutedEventArgs e) => MapCanvas.FitToView();

    private void OnZoomInClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomBy(1.25);

    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => MapCanvas.ZoomBy(0.8);

    /// <summary>A node's, link's or the map's own menu (#784); the map's offers Edit map while viewing.</summary>
    private void OnMenuRequested(object? sender, CustomMapHit hit)
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        var items = hit.NodeId is { } node ? vm.NodeMenu(node)
            : hit.EdgeId is { } edge ? vm.EdgeMenu(edge)
            : [];
        CustomMapMenus.Open(MapCanvas, hit, items, vm.IsViewing ? () => vm.EditMapCommand.Execute(null) : null, vm.SubjectOf(hit.NodeId, hit.EdgeId));
    }

    /// <summary>
    /// The map's keyboard path (#684), only while the map itself has focus so
    /// it never eats keys in a text box: Delete removes the selection; Tab and
    /// Shift+Tab step through the nodes, then the links, and past either end
    /// leave the map; Enter acts as a click with the current tool; arrows nudge
    /// the selected nodes or bend (Shift for a pixel), and Page Up and Page
    /// Down pick the bend (#757); Ctrl+A selects every node (#786); Esc returns
    /// to Select, then clears the selection.
    /// </summary>
    private void OnCanvasKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Delete when _viewModel.DeleteSelectionCommand.CanExecute(null):
                _viewModel.DeleteFromKeyboard();
                e.Handled = true;
                break;
            case Key.A when _viewModel.IsEditing && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta:
                _viewModel.SelectAllNodes();
                e.Handled = true;
                break;
            case Key.PageUp or Key.PageDown when _viewModel.IsEditing:
                e.Handled = _viewModel.SelectNextBend(backwards: e.Key == Key.PageUp);
                break;
            case Key.Tab:
                e.Handled = _viewModel.SelectNextNode(backwards: shift);
                break;
            case Key.Enter:
                _viewModel.ActivateFromKeyboard();
                e.Handled = true;
                break;
            case Key.Escape when _viewModel.IsEditing:
                _viewModel.Escape();
                e.Handled = true;
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when _viewModel.IsEditing && (_viewModel.SelectedNodeId ?? _viewModel.SelectedEdgeId) is not null:
                var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), _ => (0, 1) };
                _viewModel.NudgeSelection(dx, dy, fine: shift);
                e.Handled = true;
                break;
        }
    }

    /// <summary>V, N and L pick the editing tools, and Ctrl+S saves - unless focus is in a text box, where they're just typing.</summary>
    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        // Typing - or type-to-select in a drop-down - takes the keys, not the tools.
        var source = e.Source as Visual;
        if (_viewModel is not { IsEditing: true }
            || source is TextBox or ComboBox or AutoCompleteBox
            || source?.FindAncestorOfType<TextBox>() is not null
            || source?.FindAncestorOfType<ComboBox>() is not null
            || source?.FindAncestorOfType<AutoCompleteBox>() is not null)
        {
            return;
        }

        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control)
        {
            // Mid-drag, the map isn't where it will land yet: save once it's dropped.
            if (!MapCanvas.IsDragging)
            {
                _viewModel.SaveMapCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        CustomMapTool? tool = e.Key switch
        {
            Key.V => CustomMapTool.Select,
            Key.N => CustomMapTool.AddNode,
            Key.L => CustomMapTool.AddLink,
            _ => null,
        };

        if (tool is { } picked)
        {
            _viewModel.Tool = picked;
            e.Handled = true;
        }
    }

    /// <summary>The From a group starter fetches the groups the first time it opens.</summary>
    private void OnGroupsFlyoutOpening(object? sender, EventArgs e) => _viewModel?.LoadGroupsCommand.Execute(null);

    /// <summary>
    /// A group picked from the From a group list: closes the list and starts
    /// the map. Run from here because the flyout's popup is outside this
    /// view's tree, where a binding to the page's view model can't reach.
    /// </summary>
    private void OnGroupChosen(object? sender, RoutedEventArgs e)
    {
        // Read the group before closing: the popup's content loses its data as it closes.
        var group = (sender as Control)?.DataContext as DeviceGroup;
        ChooseGroupButton.Flyout?.Hide();
        if (group is not null && _viewModel?.NewMapFromGroupCommand.CanExecute(group) == true)
        {
            _viewModel.NewMapFromGroupCommand.Execute(group);
        }
    }
}
