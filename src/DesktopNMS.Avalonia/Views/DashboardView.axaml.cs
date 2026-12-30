using System;
using System.Collections.Generic;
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
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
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
        WidgetsHost.ContainerPrepared += OnContainerPrepared;
        ProposalLayer.ContainerPrepared += OnSlotPrepared;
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

    /// <summary>Pause animation was ticked because the system asks for less motion, not by the person.</summary>
    private bool _pausedBySystem;
    private Window? _window;

    /// <summary>
    /// Unticks a pause the system's setting ticked. The setting changes in
    /// another window, so coming back to this one is when to ask again.
    /// </summary>
    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (!ReducedMotion.IsOn) EndSystemPause();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _window = window;
            window.Activated += OnWindowActivated;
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

    private void EndSystemPause()
    {
        if (_pausedBySystem && _viewModel is not null)
        {
            _pausedBySystem = false;
            _viewModel.PauseAnimations = false;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel is not null)
        {
            _viewModel.Widgets.CollectionChanged -= OnWidgetsChanged;
            _viewModel.WidgetAdded -= OnWidgetAdded;
            _viewModel.FirstLayoutApplied -= OnFirstLayoutApplied;
            _viewModel.LayoutUpdated -= OnLayoutUpdated;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PropertyChanged -= OnBuilderChanged;
            EndSystemPause();
        }

        _appliedCellWidth = null;
        _viewModel = ViewModel;
        if (_viewModel is not null)
        {
            // Only a pause someone chose: reduced motion is asked about as it's needed, so turning it off applies at once (#835).
            Motion.SetIsPaused(this, _viewModel.PauseAnimations);
            if (ReducedMotion.IsOn && !_viewModel.PauseAnimations)
            {
                _viewModel.PauseAnimations = true;
                _pausedBySystem = true;
            }

            _viewModel.Widgets.CollectionChanged += OnWidgetsChanged;
            _viewModel.WidgetAdded += OnWidgetAdded;
            _viewModel.FirstLayoutApplied += OnFirstLayoutApplied;
            _viewModel.LayoutUpdated += OnLayoutUpdated;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.PropertyChanged += OnBuilderChanged;
        }

        WidgetPickerDrawer.DataContext = _viewModel?.WidgetPicker;
        WatchSlots(_viewModel?.Builder?.Slots);
        UpdateBuilderDock();
        UpdateCanvasExtent();
    }

    // ------------------------------------------------------------ builder dock and slots (#770, #771)

    private INotifyCollectionChanged? _slots;

    private void OnBuilderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.Builder))
        {
            WatchSlots(ViewModel?.Builder?.Slots);
            UpdateCanvasExtent();
        }

        if (e.PropertyName is nameof(DashboardViewModel.Builder) or nameof(DashboardViewModel.LocksDashboard) or nameof(DashboardViewModel.ShowBuilderPanel))
        {
            UpdateBuilderDock();
        }
    }

    /// <summary>
    /// Review slots can sit below or beside the widgets, so they count towards
    /// the scroll extent. Each slot's bounds are watched as well as the list,
    /// since slots are moved in place rather than replaced.
    /// </summary>
    private void WatchSlots(IEnumerable<ProposalSlot>? slots)
    {
        if (_slots is IEnumerable<ProposalSlot> previous)
        {
            _slots.CollectionChanged -= OnSlotsChanged;
            foreach (var slot in previous) slot.PropertyChanged -= OnSlotMoved;
        }

        _slots = slots as INotifyCollectionChanged;
        if (_slots is not null && slots is not null)
        {
            _slots.CollectionChanged += OnSlotsChanged;
            foreach (var slot in slots) slot.PropertyChanged += OnSlotMoved;
        }
    }

    private void OnSlotsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var slot in e.OldItems?.OfType<ProposalSlot>() ?? []) slot.PropertyChanged -= OnSlotMoved;
        foreach (var slot in e.NewItems?.OfType<ProposalSlot>() ?? []) slot.PropertyChanged += OnSlotMoved;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            WatchSlots(sender as IEnumerable<ProposalSlot>);
        }

        UpdateCanvasExtent();
    }

    private void OnSlotMoved(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProposalSlot.Column) or nameof(ProposalSlot.Row) or nameof(ProposalSlot.ColumnSpan) or nameof(ProposalSlot.RowSpan))
        {
            UpdateCanvasExtent();
        }
    }

    /// <summary>
    /// The docked builder takes up to 460 px but leaves the canvas at least
    /// half the width on a narrow window. Tab stays inside it only while a
    /// whole-dashboard proposal locks the canvas; a single widget's builder
    /// leaves the dashboard usable, so Tab carries on into it.
    /// </summary>
    private void UpdateBuilderDock()
    {
        BuilderDock.Width = Math.Clamp(Bounds.Width * .4, 320, 460);
        KeyboardNavigation.SetTabNavigation(BuilderDock, ViewModel?.LocksDashboard == true ? KeyboardNavigationMode.Cycle : KeyboardNavigationMode.Continue);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateBuilderDock();
        if (e.WidthChanged && _appliedCellWidth != null)
        {
            _appliedCellWidth = null;
            UpdateCanvasExtent();
        }
    }

    private double? _appliedCellWidth;

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (ViewModel?.IsApplyingPreview != true) _appliedCellWidth = null;
        InvalidateLayoutPreview();
    }

    private bool _returnToAsk;
    private (bool Generating, bool Open, bool Panel) _builderState;

    /// <summary>The builder the person can see: the centred dialog, or the panel docked beside the canvas.</summary>
    private DashboardBuilderView ActiveBuilder => ViewModel?.ShowBuilderPanel == true ? BuilderPanel : BuilderView;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.PauseAnimations))
        {
            // Ticked or unticked by hand from here on, so it's theirs to change back.
            _pausedBySystem = false;
            Motion.SetIsPaused(this, ViewModel?.PauseAnimations == true);
            foreach (var container in ProposalLayer.GetRealizedContainers()) SetSlotTransitions(container);
        }
        if (e.PropertyName is nameof(DashboardViewModel.IsGenerating) or nameof(DashboardViewModel.IsBuilderOpen) or nameof(DashboardViewModel.ShowBuilderPanel)
            && ViewModel is { } viewModel)
        {
            // Busy and drafts both re-raise these; act only on a real change, so focus never jumps while someone types (#771).
            (bool Generating, bool Open, bool Panel) state = (viewModel.IsGenerating, viewModel.IsBuilderOpen, viewModel.ShowBuilderPanel);
            if (state == _builderState) return;
            var previous = _builderState;
            _builderState = state;
            if (viewModel.Builder is { } builder) _returnToAsk = builder.IsDashboard;
            if (state.Generating) HexField.SetGenerating(true);
            else if (previous.Generating) HexField.SetGenerating(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (ViewModel?.IsGenerating == true) StopGeneration.Focus();
                else if (ViewModel?.IsBuilderOpen == true) ActiveBuilder.FocusEditor();
                else if (_returnToAsk && AskDashboardButton.IsEffectivelyVisible) AskDashboardButton.Focus();
                else if (ViewModel?.IsEditMode == true) AddWidgetsEditButton.Focus();
                else Focus();
            }, DispatcherPriority.Input);
        }
        // A closed picker is kept, so the drawer slides out with its cards still in it rather than empty (#726).
        if (e.PropertyName == nameof(DashboardViewModel.WidgetPicker) && _viewModel?.WidgetPicker is { } picker)
        {
            WidgetPickerDrawer.DataContext = picker;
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

    private void OnWidgetsChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateLayoutPreview();

    private void InvalidateLayoutPreview()
    {
        if (HexField.IsRevealing) HexField.SetGenerating(false);
        UpdateCanvasExtent();
    }

    /// <summary>
    /// Computes a responsive <see cref="CellWidth"/> so the full grid keeps a
    /// 20 px gutter on both sides at every rail width and window size (#673),
    /// then sizes the canvas to the larger of the viewport and the furthest widget.
    /// </summary>
    private void UpdateCanvasExtent()
    {
        // Capacity feeds the builder, which moves slots, which land back here; the outer pass measures them once they settle.
        if (_updatingExtent || ViewModel is not { } viewModel || WidgetsHost.ItemsPanelRoot is not Canvas canvas)
        {
            return;
        }

        _updatingExtent = true;
        try
        {
            UpdateCanvasExtent(viewModel, canvas);
        }
        finally
        {
            _updatingExtent = false;
        }
    }

    private bool _updatingExtent;

    private void UpdateCanvasExtent(DashboardViewModel viewModel, Canvas canvas)
    {
        var maxColumns = 0;
        var maxRows = 0;
        foreach (var widget in viewModel.Widgets)
        {
            maxColumns = Math.Max(maxColumns, widget.Column + widget.ColumnSpan);
            maxRows = Math.Max(maxRows, widget.Row + widget.RowSpan);
        }

        // Whole cells at full size (#765): what's left after the rail, header, edit bar and gutters, in logical
        // pixels so system scaling is already applied. A layout fitted to this shows without either scroll bar.
        var availableWidth = Math.Max(0, CanvasScroll.Viewport.Width - (HorizontalGutterPadding * 2));
        var availableHeight = Math.Max(0, CanvasScroll.Viewport.Height - VerticalGutterPadding);
        viewModel.UpdateCanvasCapacity((int)(availableWidth / DashboardWidget.CellSize), (int)(availableHeight / DashboardWidget.CellSize));

        if (viewModel.IsApplyingPreview) _appliedCellWidth ??= CellWidth;
        var cellWidth = _appliedCellWidth ?? (availableWidth > 0 && maxColumns > 0
            ? Math.Clamp(availableWidth / maxColumns, MinCellWidth, DashboardWidget.CellSize)
            : DashboardWidget.CellSize);

        if (Math.Abs(CellWidth - cellWidth) > 0.01)
        {
            CellWidth = cellWidth;
        }

        // Review slots widen the scrollable area but not the cell width, so previewing never moves existing widgets.
        foreach (var slot in viewModel.Builder?.Slots ?? [])
        {
            maxColumns = Math.Max(maxColumns, slot.Column + slot.ColumnSpan);
            maxRows = Math.Max(maxRows, slot.Row + slot.RowSpan);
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

    // ------------------------------------------------------------ generation (#770, #771)

    /// <summary>
    /// After a first generation is applied: hands the canvas-wide field each
    /// widget's actual frame, measured from the laid-out canvas rather than
    /// predicted, so the reveal ends exactly where the real widgets are.
    /// </summary>
    private void OnFirstLayoutApplied(object? sender, EventArgs args)
    {
        if (ViewModel is not { PauseAnimations: false } model || !IsEffectivelyVisible) return;
        var first = model.Widgets.FirstOrDefault();
        HexField.SetGenerating(true);
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel?.IsGenerating == true) return;
            if (ViewModel != model || first == null || model.Widgets.FirstOrDefault() != first || model.IsBuilderOpen)
                HexField.SetGenerating(false);
            else RevealGeneratedDashboard();
        }, DispatcherPriority.Loaded);
    }

    private void RevealGeneratedDashboard()
    {
        if (ViewModel is not { } viewModel)
        {
            HexField.SetGenerating(false);
            return;
        }

        UpdateCanvasExtent();
        WidgetsHost.UpdateLayout();
        var frames = new List<(Rect, string)>();
        foreach (var widget in viewModel.Widgets)
        {
            if (WidgetsHost.ContainerFromItem(widget)?.GetVisualDescendants().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("chrome")) is not { } chrome
                || chrome.TranslatePoint(default, HexField) is not { } origin)
            {
                continue;
            }

            var frame = new Rect(origin, chrome.Bounds.Size);
            if (frame.Intersects(new Rect(HexField.Bounds.Size)))
            {
                if (chrome.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Name == "WidgetHeading") is { } heading
                    && heading.TranslatePoint(default, chrome) is { } offset) HexField.TitleInset = offset.X;
                frames.Add((frame, widget.Title));
            }
        }

        HexField.Reveal(frames);
    }

    /// <summary>
    /// Places a proposal slot on the canvas like a widget. A slot that grows
    /// from its temporary placement into the proposed size eases there, unless
    /// animation is paused or the system asks for reduced motion.
    /// </summary>
    private void OnSlotPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        Binding Units(string path) => new(path);
        e.Container.Bind(Canvas.LeftProperty, new MultiBinding
        {
            Converter = Converters.ScaleGridUnits,
            Bindings = { Units(nameof(ProposalSlot.Column)), new Binding(nameof(CellWidth)) { Source = this } },
        });
        e.Container.Bind(WidthProperty, new MultiBinding
        {
            Converter = Converters.ScaleGridUnits,
            Bindings = { Units(nameof(ProposalSlot.ColumnSpan)), new Binding(nameof(CellWidth)) { Source = this } },
        });
        e.Container.Bind(Canvas.TopProperty, new Binding(nameof(ProposalSlot.Row)) { Converter = Converters.GridUnitToPixels });
        e.Container.Bind(HeightProperty, new Binding(nameof(ProposalSlot.RowSpan)) { Converter = Converters.GridUnitToPixels });
        SetSlotTransitions(e.Container);
    }

    private void SetSlotTransitions(Control container)
    {
        if (ViewModel?.PauseAnimations == true) container.Transitions = null;
        else
        {
            var duration = TimeSpan.FromMilliseconds(240);
            container.Transitions =
            [
                new DoubleTransition { Property = Canvas.LeftProperty, Duration = duration, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = Canvas.TopProperty, Duration = duration, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = WidthProperty, Duration = duration, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = HeightProperty, Duration = duration, Easing = new CubicEaseOut() },
            ];
        }
    }

    /// <summary>Refine on a slot's preview: the builder's request box, switching from Build to Describe if needed.</summary>
    private void OnSlotRefine(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.Builder is not { } builder)
        {
            return;
        }

        if (!builder.CanAsk)
        {
            builder.DescribeCommand.Execute(null);
        }

        Dispatcher.UIThread.Post(() => BuilderPanel.FocusRequest(), DispatcherPriority.Input);
    }

    /// <summary>Edit on a slot's preview: the builder's settings, starting at the title.</summary>
    private void OnSlotEdit(object? sender, RoutedEventArgs e)
        => Dispatcher.UIThread.Post(() => BuilderPanel.FocusSettings(), DispatcherPriority.Input);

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
        // A whole-dashboard builder owns the keyboard. A single widget's builder only owns keys
        // pressed inside it or its preview, so the rest of the dashboard keeps working (#771).
        if (ViewModel?.Builder is { } builder
            && (builder.IsDashboard || (e.Source is Visual origin && (ActiveBuilder.IsVisualAncestorOf(origin) || ProposalLayer.IsVisualAncestorOf(origin)))))
        {
            if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && builder.CanAsk && !builder.Busy && !builder.ConfirmingSharing)
            {
                builder.AskCommand.Execute(null);
                e.Handled = true;
            }
            if (e.Key == Key.Escape && !ActiveBuilder.GetVisualDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen))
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

    private void OnMapFitClick(object? sender, RoutedEventArgs e) => MapDashboardViewer.Fit();

    private void OnMapZoomInClick(object? sender, RoutedEventArgs e) => MapDashboardViewer.ZoomBy(1.25);

    private void OnMapZoomOutClick(object? sender, RoutedEventArgs e) => MapDashboardViewer.ZoomBy(0.8);

    private void OnArrangeMenuItemClick(object? sender, RoutedEventArgs e)
        => Dispatcher.UIThread.Post(() => ArrangeEditButton.Flyout?.Hide());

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
