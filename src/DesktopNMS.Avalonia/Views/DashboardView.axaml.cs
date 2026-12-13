using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views;

/// <summary>
/// The Dashboard tab: widgets laid out on a snapped grid of whole cells
/// (<see cref="DashboardWidget.CellSize"/> pixels each). Dragging or resizing
/// one over another pushes that one down, so rearranging reflows the layout
/// rather than hunting for a gap.
/// </summary>
public partial class DashboardView : UserControl
{
    /// <summary>A generous ceiling on column, row and span, so a wild drag can't grow the canvas without bound.</summary>
    private const int MaxGridExtent = 500;

    /// <summary>Horizontal padding inside the scroll host: 14 px + 6 px widget chrome margin = 20 px side gutters (#673).</summary>
    private const double HorizontalGutterPadding = 14;

    /// <summary>Bottom padding below the furthest widget so the canvas breathes.</summary>
    private const double VerticalGutterPadding = 18;

    /// <summary>Minimum responsive column width before very wide custom layouts fall back to horizontal scrolling.</summary>
    private const double MinCellWidth = 20;

    /// <summary>Current horizontal pixels per grid cell; scales down when the rail expands or the window narrows so right-column widgets never clip (#673).</summary>
    public static readonly StyledProperty<double> CellWidthProperty =
        AvaloniaProperty.Register<DashboardView, double>(nameof(CellWidth), DashboardWidget.CellSize);

    public double CellWidth
    {
        get => GetValue(CellWidthProperty);
        private set => SetValue(CellWidthProperty, value);
    }

    private DashboardViewModel? _viewModel;

    private DashboardWidgetViewModel? _movingWidget;
    private DashboardWidgetViewModel? _resizingWidget;
    private Point _gestureStart;
    private double _gestureCellWidth = DashboardWidget.CellSize;
    private int _originColumn;
    private int _originRow;
    private int _originColumnSpan;
    private int _originRowSpan;

    public DashboardView()
    {
        InitializeComponent();
        PauseGeneration.IsCheckedChanged += (_, _) => HexField.Paused = PauseGeneration.IsChecked == true;
#if WINDOWS
        PauseGeneration.IsChecked = !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
#endif

        WidgetsHost.ContainerPrepared += OnContainerPrepared;
        CanvasScroll.SizeChanged += (_, _) => UpdateCanvasExtent();
        CanvasScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
            {
                UpdateCanvasExtent();
            }
        };

        // Tunnelling, so they see a click or key before the controls under it do.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private DashboardViewModel? ViewModel => DataContext as DashboardViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.Widgets.CollectionChanged -= OnWidgetsChanged;
            _viewModel.WidgetAdded -= OnWidgetAdded;
            _viewModel.LayoutUpdated -= OnLayoutUpdated;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = ViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Widgets.CollectionChanged += OnWidgetsChanged;
            _viewModel.WidgetAdded += OnWidgetAdded;
            _viewModel.LayoutUpdated += OnLayoutUpdated;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        UpdateCanvasExtent();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => UpdateCanvasExtent();

    private bool _returnToAsk;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.IsGenerating))
        {
            if (ViewModel?.Builder is { } builder) _returnToAsk = builder.IsDashboard;
            HexField.SetGenerating(ViewModel?.IsGenerating == true, ViewModel?.IsBuilderOpen == false);
            Dispatcher.UIThread.Post(() =>
            {
                if (ViewModel?.IsGenerating == true) StopGeneration.Focus();
                else if (ViewModel?.IsBuilderOpen == true) BuilderView.FocusEditor();
                else if (_returnToAsk && AskDashboardButton.IsEffectivelyVisible) AskDashboardButton.Focus();
                else if (ViewModel?.IsEditMode == true) AddWidgetsEditButton.Focus();
                else Focus();
            }, DispatcherPriority.Input);
        }
        if (e.PropertyName == nameof(DashboardViewModel.IsWidgetPickerOpen)
            && _viewModel is { IsWidgetPickerOpen: false, IsEditMode: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_viewModel is { IsWidgetPickerOpen: false, IsEditMode: true })
                {
                    AddWidgetsEditButton.Focus();
                }
            }, DispatcherPriority.Input);
        }
    }

    /// <summary>Places each widget on the canvas at its cell, scaling columns with <see cref="CellWidth"/>.</summary>
    private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        e.Container.Bind(Canvas.LeftProperty, new MultiBinding
        {
            Converter = Converters.ScaleGridUnits,
            Bindings =
            {
                new Binding(nameof(DashboardWidgetViewModel.Column)),
                new Binding(nameof(CellWidth)) { Source = this },
            },
        });
        e.Container.Bind(Canvas.TopProperty, new Binding(nameof(DashboardWidgetViewModel.Row)) { Converter = Converters.GridUnitToPixels });
    }

    private void OnWidgetsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateCanvasExtent();

    /// <summary>
    /// Computes a responsive <see cref="CellWidth"/> so the full grid keeps a
    /// 20 px gutter on both sides at every rail width and window size (#673),
    /// then sizes the canvas to the larger of the viewport and the furthest widget.
    /// </summary>
    private void UpdateCanvasExtent()
    {
        if (ViewModel is not { } viewModel || WidgetsHost.ItemsPanelRoot is not Canvas canvas)
        {
            return;
        }

        var maxColumns = 0;
        var maxRows = 0;
        foreach (var widget in viewModel.Widgets)
        {
            maxColumns = Math.Max(maxColumns, widget.Column + widget.ColumnSpan);
            maxRows = Math.Max(maxRows, widget.Row + widget.RowSpan);
        }

        var availableWidth = Math.Max(0, CanvasScroll.Viewport.Width - (HorizontalGutterPadding * 2));
        var availableHeight = Math.Max(0, CanvasScroll.Viewport.Height - VerticalGutterPadding);
        viewModel.UpdateCanvasCapacity((int)(availableWidth / MinCellWidth), (int)(availableHeight / DashboardWidget.CellSize));

        var cellWidth = availableWidth > 0 && maxColumns > 0
            ? Math.Clamp(availableWidth / maxColumns, MinCellWidth, DashboardWidget.CellSize)
            : DashboardWidget.CellSize;

        if (Math.Abs(CellWidth - cellWidth) > 0.01)
        {
            CellWidth = cellWidth;
        }

        var contentWidth = maxColumns * CellWidth;
        var contentHeight = maxRows * DashboardWidget.CellSize;

        canvas.Width = Math.Max(availableWidth, contentWidth);
        canvas.Height = Math.Max(availableHeight, contentHeight);
    }

    /// <summary>Scrolls a widget just added from the picker into sight, once it's laid out.</summary>
    private void OnWidgetAdded(object? sender, DashboardWidgetViewModel widget)
    {
        Dispatcher.UIThread.Post(
            () =>
            {
                UpdateCanvasExtent();
                WidgetsHost.ContainerFromItem(widget)?.BringIntoView();
            },
            DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------ move and resize

    // The target cell is worked out afresh from the pointer's position over
    // this view (which never moves) each time, not by adding up deltas: once
    // a whole-cell jump moves the widget out from under the pointer, deltas
    // measured against the widget feed back into more jumps and it shakes.

    private void OnMovePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: DashboardWidgetViewModel widget } handle && e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            _movingWidget = widget;
            _gestureStart = e.GetPosition(this);
            _gestureCellWidth = CellWidth > 0 ? CellWidth : DashboardWidget.CellSize;
            _originColumn = widget.Column;
            _originRow = widget.Row;
            e.Pointer.Capture(handle);
            e.Handled = true;
        }
    }

    private void OnMoveMoved(object? sender, PointerEventArgs e)
    {
        if (_movingWidget is not { } widget)
        {
            return;
        }

        var (columns, rows) = CellsMoved(e);
        var column = Math.Clamp(_originColumn + columns, 0, MaxGridExtent);
        var row = Math.Clamp(_originRow + rows, 0, MaxGridExtent);
        if (column == widget.Column && row == widget.Row)
        {
            return;
        }

        widget.Column = column;
        widget.Row = row;
        AfterGestureStep(widget);
    }

    private void OnMoveReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        EndGesture();
    }

    private void OnMoveCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndGesture();

    private void OnResizePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: DashboardWidgetViewModel widget } handle && e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            _resizingWidget = widget;
            _gestureStart = e.GetPosition(this);
            _gestureCellWidth = CellWidth > 0 ? CellWidth : DashboardWidget.CellSize;
            _originColumnSpan = widget.ColumnSpan;
            _originRowSpan = widget.RowSpan;
            e.Pointer.Capture(handle);
            e.Handled = true;
        }
    }

    private void OnResizeMoved(object? sender, PointerEventArgs e)
    {
        if (_resizingWidget is not { } widget)
        {
            return;
        }

        var (columns, rows) = CellsMoved(e);
        var columnSpan = Math.Clamp(_originColumnSpan + columns, DashboardWidget.MinColumnSpan, MaxGridExtent);
        var rowSpan = Math.Clamp(_originRowSpan + rows, DashboardWidget.MinRowSpan, MaxGridExtent);
        if (columnSpan == widget.ColumnSpan && rowSpan == widget.RowSpan)
        {
            return;
        }

        widget.ColumnSpan = columnSpan;
        widget.RowSpan = rowSpan;
        AfterGestureStep(widget);
    }

    private void OnResizeReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        EndGesture();
    }

    private void OnResizeCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndGesture();

    private (int Columns, int Rows) CellsMoved(PointerEventArgs e)
    {
        var current = e.GetPosition(this);
        var cellWidth = _gestureCellWidth > 0 ? _gestureCellWidth : DashboardWidget.CellSize;
        return ((int)Math.Round((current.X - _gestureStart.X) / cellWidth),
                (int)Math.Round((current.Y - _gestureStart.Y) / DashboardWidget.CellSize));
    }

    private void AfterGestureStep(DashboardWidgetViewModel widget)
    {
        ViewModel?.Reflow(widget);
        UpdateCanvasExtent();
        ShowGuides(widget);
    }

    private void EndGesture()
    {
        if (_movingWidget is null && _resizingWidget is null)
        {
            return;
        }

        _movingWidget = null;
        _resizingWidget = null;
        GuideLayer.Children.Clear();
        ViewModel?.CommitLayout();
    }

    /// <summary>
    /// Alignment guides (#278): dashed lines where the widget being moved or
    /// resized lines up with another's edges - see DashboardGrid.AlignedEdges.
    /// </summary>
    private void ShowGuides(DashboardWidgetViewModel moving)
    {
        GuideLayer.Children.Clear();
        if (ViewModel is not { } viewModel || WidgetsHost.ItemsPanelRoot is not Canvas canvas)
        {
            return;
        }

        static GridItem Item(DashboardWidgetViewModel w) => new(w.Id, w.Column, w.Row, w.ColumnSpan, w.RowSpan);
        var (columns, rows) = DashboardGrid.AlignedEdges(Item(moving), viewModel.Widgets.Select(Item));
        var accent = this.TryFindResource("AccentBrush", ActualThemeVariant, out var found) && found is IBrush brush
            ? brush
            : Brushes.DodgerBlue;

        Line Guide(Point from, Point to) => new()
        {
            StartPoint = from,
            EndPoint = to,
            Stroke = accent,
            StrokeThickness = 1,
            StrokeDashArray = new AvaloniaList<double> { 4, 3 },
        };

        foreach (var column in columns)
        {
            var x = column * CellWidth;
            GuideLayer.Children.Add(Guide(new Point(x, 0), new Point(x, canvas.Bounds.Height)));
        }

        foreach (var row in rows)
        {
            var y = row * DashboardWidget.CellSize;
            GuideLayer.Children.Add(Guide(new Point(0, y), new Point(canvas.Bounds.Width, y)));
        }
    }

    // ------------------------------------------------------------ clicks and keys

    /// <summary>
    /// Before the controls see a press: in edit mode, a click on a widget
    /// selects it, so the keys act on it (#278); and shift-clicking an Alerts
    /// widget's severity chip shows only that severity instead of toggling it.
    /// </summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source)
        {
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Shift
            && source.FindAncestorOfType<ToggleButton>(includeSelf: true) is { DataContext: AlertsWidgetHeader header } chip
            && chip.Classes.Contains("severity"))
        {
            header.Widget.IsolateSeverity(chip.Tag as string == "Critical" ? AlertSeverity.Critical : AlertSeverity.Warning);
            e.Handled = true;
            return;
        }

        if (ViewModel is { IsEditMode: true } viewModel
            && source.GetSelfAndVisualAncestors().OfType<Panel>().FirstOrDefault(p => p.Classes.Contains("widget")) is { DataContext: DashboardWidgetViewModel widget })
        {
            viewModel.SelectedWidget = widget;
            if (source is not TextBox)
            {
                Focus();
            }
        }
    }

    /// <summary>
    /// The keys in edit mode (#278): arrows move the selected widget a cell,
    /// Shift + arrows resize it, Del removes it, F2 renames it, Ctrl+D
    /// duplicates it, Ctrl+Z undoes and Esc lets go of it. Typing in a box is
    /// left alone.
    /// </summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.Builder is { } builder)
        {
            if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && builder.CanAsk && !builder.Busy)
            {
                builder.AskCommand.Execute(null);
                e.Handled = true;
            }
            if (e.Key == Key.Escape && !BuilderView.GetVisualDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen))
            {
                builder.CloseCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }
        if (ViewModel is { IsWidgetPickerOpen: true } openViewModel)
        {
            if (e.Key == Key.Escape)
            {
                openViewModel.CloseWidgetPicker();
                e.Handled = true;
            }

            return;
        }

        // Outside edit mode F2 renames the dashboard itself (#93), as its ⋯ menu says.
        if (ViewModel is { IsEditMode: false } browsing && e.Key == Key.F2 && e.Source is not TextBox)
        {
            browsing.RenameDashboardCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (ViewModel is not { IsEditMode: true } viewModel || e.Source is TextBox)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && e.Key == Key.Z)
        {
            viewModel.UndoCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (viewModel.SelectedWidget is not { } widget)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                viewModel.Nudge(-1, 0, shift);
                break;
            case Key.Right:
                viewModel.Nudge(1, 0, shift);
                break;
            case Key.Up:
                viewModel.Nudge(0, -1, shift);
                break;
            case Key.Down:
                viewModel.Nudge(0, 1, shift);
                break;
            case Key.Delete or Key.Back:
                widget.RemoveCommand.Execute(null);
                break;
            case Key.F2:
                widget.RenameCommand.Execute(null);
                break;
            case Key.D when ctrl:
                widget.DuplicateCommand.Execute(null);
                break;
            case Key.Escape:
                viewModel.SelectedWidget = null;
                break;
            default:
                return;
        }

        UpdateCanvasExtent();
        e.Handled = true;
    }

    // ------------------------------------------------------------ renaming

    private void OnRenameBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty && sender is TextBox { IsVisible: true } box)
        {
            Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    /// <summary>Enter keeps the new title, Esc the old one; either way renaming ends.</summary>
    private void OnRenameBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: DashboardWidgetViewModel widget } box || e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        var binding = BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty);
        if (e.Key == Key.Enter)
        {
            binding?.UpdateSource();
        }
        else
        {
            binding?.UpdateTarget();
        }

        widget.IsRenaming = false;
        e.Handled = true;
    }

    private void OnRenameBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: DashboardWidgetViewModel widget })
        {
            widget.IsRenaming = false;
        }
    }

    // ------------------------------------------------------------ dashboards (#93)

    /// <summary>
    /// A switcher row runs its command; this closes the flyout behind it.
    /// Posted, because Click comes before the command, and hiding the flyout
    /// at once takes away the DataContext New and Import bind their commands to.
    /// </summary>
    private void OnDashboardMenuItemClick(object? sender, RoutedEventArgs e)
        => Dispatcher.UIThread.Post(() => DashboardSwitcherButton.Flyout?.Hide());

    /// <summary>
    /// Up and Down step through the switcher's rows, as they would in a menu -
    /// so flipping between dashboards from the keyboard doesn't mean tabbing
    /// past every one. Wraps at either end.
    /// </summary>
    private void OnSwitcherKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control panel || e.Key is not (Key.Up or Key.Down))
        {
            return;
        }

        var rows = panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled).ToList();
        if (rows.Count == 0)
        {
            return;
        }

        var current = rows.FindIndex(b => b.IsFocused);
        var next = current < 0 ? 0 : (current + (e.Key == Key.Down ? 1 : rows.Count - 1)) % rows.Count;
        rows[next].Focus(NavigationMethod.Directional);
        rows[next].BringIntoView();
        e.Handled = true;
    }

    /// <summary>Enter keeps the new name, Esc the old one; either way renaming ends and focus goes back to the title.</summary>
    private void OnDashboardNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel || e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        viewModel.FinishRenamingDashboard(keep: e.Key == Key.Enter);
        e.Handled = true;
        Dispatcher.UIThread.Post(() => DashboardSwitcherButton.Focus(), DispatcherPriority.Input);
    }

    private void OnDashboardNameLostFocus(object? sender, RoutedEventArgs e) => ViewModel?.FinishRenamingDashboard(keep: true);
}
