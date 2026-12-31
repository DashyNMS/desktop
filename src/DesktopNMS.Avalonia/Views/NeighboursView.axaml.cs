using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>Ports → Neighbours - see <see cref="NeighboursViewModel"/>.</summary>
public partial class NeighboursView : UserControl
{
    private NeighboursViewModel? _viewModel;

    public NeighboursView()
    {
        InitializeComponent();

        // Tunnelling, so a shift-click on a state count is seen before it toggles,
        // and a right-click on a column header before the grid takes it.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);

        NeighboursGrid.LoadingRow += OnLoadingNeighbourRow;
        NeighboursGrid.UnloadingRow += OnUnloadingNeighbourRow;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.ScrollRequested -= OnScrollRequested;
        }

        _viewModel = DataContext as NeighboursViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ScrollRequested += OnScrollRequested;
        }
    }

    /// <summary>Once the grid has laid out, with the chosen row's graphs open under it.</summary>
    private void OnScrollRequested(object? sender, NeighbourItemViewModel item) =>
        Dispatcher.UIThread.Post(() => NeighboursGrid.ScrollIntoView(item, null), DispatcherPriority.Loaded);

    private void OnLoadingNeighbourRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is NeighbourItemViewModel row)
        {
            e.Row.AreDetailsVisible = row.IsDescriptionExpanded;
            row.PropertyChanged -= OnNeighbourRowPropertyChanged;
            row.PropertyChanged += OnNeighbourRowPropertyChanged;
        }
    }

    private void OnUnloadingNeighbourRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is NeighbourItemViewModel row)
        {
            row.PropertyChanged -= OnNeighbourRowPropertyChanged;
        }
    }

    private void OnNeighbourRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NeighbourItemViewModel.IsDescriptionExpanded) || sender is not NeighbourItemViewModel row)
        {
            return;
        }

        var gridRow = NeighboursGrid.GetVisualDescendants()
            .OfType<DataGridRow>()
            .FirstOrDefault(r => ReferenceEquals(r.DataContext, row));
        if (gridRow is not null)
        {
            gridRow.AreDetailsVisible = row.IsDescriptionExpanded;
        }
    }

    private async void OnCopyMacClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NeighbourItemViewModel { HasMac: true } row })
        {
            e.Handled = true;
            if (UiPlatform.Clipboard.SetText(row.MacText))
            {
                row.IsMacCopied = true;
                await System.Threading.Tasks.Task.Delay(1500);
                row.IsMacCopied = false;
            }
        }
    }

    /// <summary>Puts the caret in the search box (Ctrl+F).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var source = e.Source as Visual;

        // Shift-clicking a state count shows only that state instead of toggling it.
        if (e.KeyModifiers == KeyModifiers.Shift
            && DataContext is NeighboursViewModel viewModel
            && source?.FindAncestorOfType<ToggleButton>(includeSelf: true) is { Tag: NeighbourState state } badge
            && badge.Classes.Contains("state"))
        {
            viewModel.IsolateState(state);
            e.Handled = true;
            return;
        }

        // Right-clicking a column header offers every column to show or hide, as on the Devices tab.
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed
            && source?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is { } header
            && header.FindAncestorOfType<DataGrid>() == NeighboursGrid)
        {
            e.Handled = true;
            ColumnsMenu.Open(NeighboursGrid, header);
        }
    }

    /// <summary>A neighbourhood's own menu: edit, show on the map, move, delete. "All" has none.</summary>
    private void OnChipContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: NeighbourhoodChipViewModel { IsNeighbourhood: true } chip } control
            || DataContext is not NeighboursViewModel viewModel)
        {
            return;
        }

        var showOnMap = new MenuItem
        {
            Header = new TextBlock { Text = "Show on network map" },
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = chip.ShowsOnMap,
            Command = viewModel.ToggleShowOnMapCommand,
            CommandParameter = chip,
        };

        new ContextMenu
        {
            ItemsSource = new Control[]
            {
                new MenuItem { Header = new TextBlock { Text = "Edit…" }, Command = viewModel.EditViewCommand, CommandParameter = chip },
                showOnMap,
                new Separator(),
                new MenuItem { Header = new TextBlock { Text = "Move left" }, IsEnabled = chip.CanMoveLeft, Command = viewModel.MoveLeftCommand, CommandParameter = chip },
                new MenuItem { Header = new TextBlock { Text = "Move right" }, IsEnabled = chip.CanMoveRight, Command = viewModel.MoveRightCommand, CommandParameter = chip },
                new Separator(),
                new MenuItem
                {
                    Header = new TextBlock { Text = "Delete", Foreground = this.TryFindResource("CriticalBrush", ActualThemeVariant, out var red) ? red as IBrush : null },
                    Command = viewModel.DeleteViewCommand,
                    CommandParameter = chip,
                },
            },
        }.Open(control);
    }
}
