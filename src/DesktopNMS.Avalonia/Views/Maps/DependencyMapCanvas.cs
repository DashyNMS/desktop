using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Intelligence;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// Draws the Dependencies map (#308), as dots or as cards, and handles its
/// pointer and keyboard: wheel to zoom, drag to pan, click to select,
/// double-click to open, Space or the count under a device to fold away what's
/// behind it. Drawn in Render like the network map, as thousands of devices
/// would be far too slow as controls. The view model's layout decides where
/// everything goes, so nothing here is dragged about.
/// </summary>
public sealed class DependencyMapCanvas : Control, IIntelligenceTargetSource
{
    public static readonly StyledProperty<IReadOnlyList<DependencyMapNode>?> NodesProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, IReadOnlyList<DependencyMapNode>?>(nameof(Nodes));

    public static readonly StyledProperty<IReadOnlyList<DependencyMapEdge>?> EdgesProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, IReadOnlyList<DependencyMapEdge>?>(nameof(Edges));

    public static readonly StyledProperty<DependencyMapNode?> SelectedNodeProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, DependencyMapNode?>(nameof(SelectedNode), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Everything that depends on the selected device.</summary>
    public static readonly StyledProperty<IReadOnlySet<int>?> DependentsProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, IReadOnlySet<int>?>(nameof(Dependents));

    /// <summary>Everything the selected device depends on.</summary>
    public static readonly StyledProperty<IReadOnlySet<int>?> DependsOnProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, IReadOnlySet<int>?>(nameof(DependsOn));

    public static readonly StyledProperty<bool> ShowsCardsProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, bool>(nameof(ShowsCards));

    /// <summary>Bump to redraw when names or states change in place.</summary>
    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<DependencyMapCanvas, int>(nameof(RenderVersion));

    private const double MinScale = 0.05;
    private const double MaxScale = 3;
    private const double ZoomStep = 1.25;

    /// <summary>Names stay this size however far out the map is; the ones that would overlap are left off (12 px floor, #666).</summary>
    private const double TextSize = 12;

    /// <summary>Below this a card is too small to write on, so it's drawn as a dot.</summary>
    private const double CardScale = 0.62;

    private const double DragThreshold = 3;

    private readonly Dictionary<(int Id, bool Second, double Size), FormattedText> _texts = new();
    private readonly List<(DependencyMapNode Node, Rect Bounds)> _labels = new();
    private readonly List<(DependencyMapNode Node, Rect Bounds)> _folds = new();
    private readonly MapStatusMotion _status;

    private double _scale = 1;
    private Vector _offset;
    private DependencyMapNode? _hover;
    private Point _pressPoint;
    private Point _lastPoint;
    private bool _isPanning;
    private bool _moved;
    private bool _isKeyboardFocused;
    private bool _notifying;
    private int _hiddenLabels;

    static DependencyMapCanvas()
    {
        AffectsRender<DependencyMapCanvas>(NodesProperty, EdgesProperty, SelectedNodeProperty, DependentsProperty, DependsOnProperty, ShowsCardsProperty, RenderVersionProperty);
        FocusableProperty.OverrideDefaultValue<DependencyMapCanvas>(true);
    }

    public DependencyMapCanvas()
    {
        ClipToBounds = true;
        _status = new MapStatusMotion(this);
        ActualThemeVariantChanged += (_, _) =>
        {
            _texts.Clear();
            InvalidateVisual();
        };
        GotFocus += (_, e) => SetKeyboardFocus(e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
        LostFocus += (_, _) => SetKeyboardFocus(false);
    }

    public IReadOnlyList<DependencyMapNode>? Nodes { get => GetValue(NodesProperty); set => SetValue(NodesProperty, value); }

    public IReadOnlyList<DependencyMapEdge>? Edges { get => GetValue(EdgesProperty); set => SetValue(EdgesProperty, value); }

    public DependencyMapNode? SelectedNode { get => GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }

    public IReadOnlySet<int>? Dependents { get => GetValue(DependentsProperty); set => SetValue(DependentsProperty, value); }

    public IReadOnlySet<int>? DependsOn { get => GetValue(DependsOnProperty); set => SetValue(DependsOnProperty, value); }

    public bool ShowsCards { get => GetValue(ShowsCardsProperty); set => SetValue(ShowsCardsProperty, value); }

    public int RenderVersion { get => GetValue(RenderVersionProperty); set => SetValue(RenderVersionProperty, value); }

    /// <summary>1 is full size.</summary>
    public double Scale => _scale;

    public int HiddenLabelCount => _hiddenLabels;

    /// <summary>Double-click, or Enter on the selected device.</summary>
    public event EventHandler<DependencyMapNode>? NodeActivated;

    /// <summary>Space on the selected device, or a click on the count under one.</summary>
    public event EventHandler<DependencyMapNode>? FoldRequested;

    public event EventHandler? ZoomChanged;

    /// <summary>The names last drawn and where, for tests to check nothing overlaps.</summary>
    internal IReadOnlyList<(DependencyMapNode Node, Rect Bounds)> LastLabels => _labels;

    internal IReadOnlyList<(DependencyMapNode Node, Rect Bounds)> LastFolds => _folds;

    internal bool DrawsCards => ShowsCards && _scale >= CardScale;

    private double DotRadius => Math.Clamp(8 * _scale, 3.5, 13);

    public void ZoomIn() => Zoom(_scale * ZoomStep, Middle);

    public void ZoomOut() => Zoom(_scale / ZoomStep, Middle);

    private Point Middle => new(Bounds.Width / 2, Bounds.Height / 2);

    /// <summary>It has room to fit the map in for the first time.</summary>
    public event EventHandler? FirstSized;

    /// <summary>How much of the left side the selected device's card covers, for fitting everything beside it.</summary>
    public double CoveredLeft { get; set; }

    /// <summary>How much of the right side the zoom buttons cover.</summary>
    public double CoveredRight { get; set; }

    /// <summary>Zooms and pans so everything fits, clear of the cards floating over the corners.</summary>
    /// <param name="everything">False to stop at the smallest size cards are drawn at, showing the top of the map when the rest doesn't fit: someone who chose cards shouldn't be given dots.</param>
    public void FitToView(bool everything = true)
    {
        if (Nodes is not { Count: > 0 } nodes || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var size = ShowsCards ? DependencyMapSizes.Cards : DependencyMapSizes.Dots;
        var left = nodes.Min(n => n.X) - (size.Width / 2);
        var right = nodes.Max(n => n.X) + (size.Width / 2);
        var top = nodes.Min(n => n.Y) - (size.Height / 2);
        var bottom = nodes.Max(n => n.Y) + (size.Height / 2);

        const double side = 24;
        const double above = 28;
        const double below = 76; // The legend.
        var width = Math.Max(Bounds.Width - CoveredLeft - CoveredRight - (side * 2), 1);
        var height = Math.Max(Bounds.Height - above - below, 1);
        _scale = Math.Clamp(Math.Min(width / (right - left), height / (bottom - top)), MinScale, 1);
        if (!everything && ShowsCards && !DrawsCards)
        {
            _scale = CardScale;
            var first = nodes.Where(n => n.Level == 0).MaxBy(n => n.Item.BehindCount) ?? nodes[0];
            _offset = new Vector(CoveredLeft + ((Bounds.Width - CoveredLeft - CoveredRight) / 2) - (first.X * _scale), above - (top * _scale));
            Moved();
            return;
        }

        _offset = new Vector(
            CoveredLeft + ((Bounds.Width - CoveredLeft - CoveredRight) / 2) - ((left + right) / 2 * _scale),
            above + (height / 2) - ((top + bottom) / 2 * _scale));
        Moved();
    }

    /// <summary>Puts a device in the middle, near enough to read.</summary>
    public void CenterOn(DependencyMapNode node)
    {
        _scale = Math.Max(_scale, 1);
        _offset = new Vector((Bounds.Width / 2) - (node.X * _scale), (Bounds.Height / 2) - (node.Y * _scale));
        Moved();
    }

    public override void Render(DrawingContext context)
    {
        // Something for the pointer to land on, for panning.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        _labels.Clear();
        _folds.Clear();

        if (Nodes is { Count: > 0 } nodes)
        {
            var paint = new Paint(this);
            foreach (var edge in (Edges ?? []).OrderBy(EdgeOrder))
            {
                DrawEdge(context, edge, paint);
            }

            var view = new Rect(Bounds.Size).Inflate(100 * Math.Max(_scale, 1));
            var inView = nodes.Where(n => view.Contains(ToScreen(n))).ToList();
            foreach (var node in inView)
            {
                // Its own patch of background at full strength first, or the lines behind it show through one that's faded.
                if (DrawsCards)
                {
                    var corner = 6 * Math.Min(_scale, 1);
                    context.DrawRectangle(paint.Background, null, CardBounds(node), corner, corner);
                }

                using (context.PushOpacity(OpacityOf(node)))
                {
                    if (DrawsCards)
                    {
                        DrawCard(context, node, paint);
                    }
                    else
                    {
                        DrawDot(context, node, paint);
                    }
                }
            }

            var hidden = DrawsCards ? 0 : DrawLabels(context, inView, paint);
            foreach (var node in inView.Where(n => n.HiddenCount > 0))
            {
                DrawFold(context, node, paint);
            }

            if (hidden != _hiddenLabels)
            {
                _hiddenLabels = hidden;
                NotifyLater();
            }
        }

        if (_isKeyboardFocused)
        {
            context.DrawRectangle(null, new Pen(Resource("AccentBrush"), 2), new Rect(Bounds.Size).Deflate(1.5), 4, 4);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NodesProperty)
        {
            _texts.Clear();
            SetHover(null);
        }
        else if (change.Property == RenderVersionProperty)
        {
            _texts.Clear();
            _status.Play((Nodes ?? []).Select(n => n.Item.StateChange));
        }
        else if (change.Property == BoundsProperty && change.GetOldValue<Rect>().Width == 0 && change.GetNewValue<Rect>().Width > 0)
        {
            // The first real size: there was nothing to fit into until now.
            FirstSized?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        SetKeyboardFocus(false);
        Focus(NavigationMethod.Pointer);
        e.Handled = true;
        var point = e.GetPosition(this);
        if (_folds.FirstOrDefault(f => f.Bounds.Inflate(4).Contains(point)).Node is { } folded)
        {
            FoldRequested?.Invoke(this, folded);
            return;
        }

        var hit = HitTest(point);
        if (hit is not null && e.ClickCount == 2)
        {
            NodeActivated?.Invoke(this, hit);
            return;
        }

        _pressPoint = _lastPoint = point;
        _moved = false;
        _isPanning = true;
        if (hit is not null)
        {
            SelectedNode = hit;
            _moved = true; // So letting go doesn't clear it.
        }

        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (!_isPanning)
        {
            SetHover(HitTest(point));
            return;
        }

        if (Point.Distance(point, _pressPoint) >= DragThreshold || _lastPoint != _pressPoint)
        {
            _moved = true;
            _offset += point - _lastPoint;
            _lastPoint = point;
            SetHover(null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isPanning && !_moved)
        {
            // A plain click on empty space.
            SelectedNode = null;
        }

        _isPanning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _isPanning = false;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Zoom(_scale * Math.Pow(1.2, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Escape when SelectedNode is not null:
                SelectedNode = null;
                return;
            case Key.Enter when SelectedNode is { } node:
                NodeActivated?.Invoke(this, node);
                return;
            case Key.Space when SelectedNode is { HasChildren: true } node:
                FoldRequested?.Invoke(this, node);
                return;
            case Key.Space when SelectedNode is null:
                Select(FindNext(Nodes ?? [], Edges ?? [], null, e.Key));
                return;
            case Key.Add or Key.OemPlus:
                ZoomIn();
                return;
            case Key.Subtract or Key.OemMinus:
                ZoomOut();
                return;
            case Key.D0 or Key.NumPad0:
                FitToView();
                return;
            case Key.Left or Key.Right or Key.Up or Key.Down when (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0:
                const double step = 60;
                _offset += e.Key switch
                {
                    Key.Left => new Vector(step, 0),
                    Key.Right => new Vector(-step, 0),
                    Key.Up => new Vector(0, step),
                    _ => new Vector(0, -step),
                };
                InvalidateVisual();
                return;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                Select(FindNext(Nodes ?? [], Edges ?? [], SelectedNode, e.Key));
                return;
            default:
                e.Handled = false;
                return;
        }
    }

    /// <summary>
    /// Up goes to what it depends on, down to what depends on it, and left and
    /// right along the row: past its end, to the next row, so every device can
    /// be reached.
    /// </summary>
    internal static DependencyMapNode? FindNext(IReadOnlyList<DependencyMapNode> nodes, IReadOnlyList<DependencyMapEdge> edges, DependencyMapNode? current, Key key)
    {
        var inOrder = nodes.OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
        if (current is null || inOrder.Count == 0)
        {
            return inOrder.FirstOrDefault();
        }

        switch (key)
        {
            case Key.Up:
                return edges.Where(e => e.Child.DeviceId == current.DeviceId && !e.IsLoop).Select(e => e.Parent).MinBy(p => Math.Abs(p.X - current.X)) ?? current;
            case Key.Down:
                return edges.Where(e => e.Parent.DeviceId == current.DeviceId && !e.IsLoop).Select(e => e.Child).OrderBy(c => c.Y).ThenBy(c => Math.Abs(c.X - current.X)).FirstOrDefault() ?? current;
            default:
                var at = inOrder.FindIndex(n => n.DeviceId == current.DeviceId);
                return inOrder[(at + (key == Key.Left ? -1 : 1) + inOrder.Count) % inOrder.Count];
        }
    }

    object? IIntelligenceTargetSource.IntelligenceTarget(Point? at) => at is { } point ? HitTest(point) : SelectedNode;

    private void Select(DependencyMapNode? node)
    {
        if (node is null)
        {
            return;
        }

        SelectedNode = node;
        var spot = ToScreen(node);
        if (!new Rect(Bounds.Size).Deflate(60).Contains(spot))
        {
            _offset += Middle - spot;
            InvalidateVisual();
        }
    }

    private void Zoom(double scale, Point around)
    {
        scale = Math.Clamp(scale, MinScale, MaxScale);
        var map = new Point((around.X - _offset.X) / _scale, (around.Y - _offset.Y) / _scale);
        _scale = scale;
        _texts.Clear(); // A card's text is drawn at the zoom, so every step would keep its own.
        _offset = new Vector(around.X - (map.X * scale), around.Y - (map.Y * scale));
        Moved();
    }

    private void Moved()
    {
        SetHover(null);
        InvalidateVisual();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>After this frame: changing a bound property while drawing would lay the window out again in the middle of it.</summary>
    private void NotifyLater()
    {
        if (_notifying)
        {
            return;
        }

        _notifying = true;
        Dispatcher.UIThread.Post(() =>
        {
            _notifying = false;
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }

    private void SetKeyboardFocus(bool focused)
    {
        if (_isKeyboardFocused != focused)
        {
            _isKeyboardFocused = focused;
            InvalidateVisual();
        }
    }

    private void SetHover(DependencyMapNode? node)
    {
        if (ReferenceEquals(node, _hover))
        {
            return;
        }

        _hover = node;
        Cursor = node is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        InvalidateVisual();
    }

    internal Point ToScreen(DependencyMapNode node) => new((node.X * _scale) + _offset.X, (node.Y * _scale) + _offset.Y);

    private Rect CardBounds(DependencyMapNode node)
    {
        var middle = ToScreen(node);
        var (width, height) = (DependencyMapSizes.Cards.Width * _scale, DependencyMapSizes.Cards.Height * _scale);
        return new Rect(middle.X - (width / 2), middle.Y - (height / 2), width, height);
    }

    private DependencyMapNode? HitTest(Point point)
    {
        if (Nodes is not { } nodes)
        {
            return null;
        }

        return DrawsCards
            ? nodes.FirstOrDefault(n => CardBounds(n).Contains(point))
            : nodes.Select(n => (Node: n, Distance: Point.Distance(ToScreen(n), point))).Where(n => n.Distance <= DotRadius + 5).OrderBy(n => n.Distance).FirstOrDefault().Node
              ?? _labels.FirstOrDefault(l => l.Bounds.Contains(point)).Node;
    }

    /// <summary>Part of what the selection shows: itself, what's behind it, or what it depends on.</summary>
    private bool IsPicked(DependencyMapNode node) => SelectedNode is not { } selected
        || node.DeviceId == selected.DeviceId
        || Dependents?.Contains(node.DeviceId) == true
        || DependsOn?.Contains(node.DeviceId) == true;

    private double OpacityOf(DependencyMapNode node) => !IsPicked(node) ? 0.35 : node.IsContext && SelectedNode is null ? 0.55 : 1;

    /// <summary>On the way down from the selection: what it would take with it.</summary>
    private bool IsBehind(DependencyMapEdge edge) => SelectedNode is { } selected
        && (edge.Parent.DeviceId == selected.DeviceId || Dependents?.Contains(edge.Parent.DeviceId) == true)
        && Dependents?.Contains(edge.Child.DeviceId) == true;

    /// <summary>On the way up from it.</summary>
    private bool IsAbove(DependencyMapEdge edge) => SelectedNode is { } selected
        && DependsOn?.Contains(edge.Parent.DeviceId) == true
        && (edge.Child.DeviceId == selected.DeviceId || DependsOn?.Contains(edge.Child.DeviceId) == true);

    /// <summary>Plain lines first, so the ones that say something aren't crossed out by them.</summary>
    private int EdgeOrder(DependencyMapEdge edge) => IsBehind(edge) ? 3 : IsAbove(edge) ? 2 : edge.Child.Item.IsUp ? 0 : 1;

    private void DrawEdge(DrawingContext context, DependencyMapEdge edge, Paint paint)
    {
        var (from, to) = (ToScreen(edge.Parent), ToScreen(edge.Child));
        var view = new Rect(Bounds.Size);
        if (!view.Intersects(new Rect(from, to).Normalize().Inflate(2)))
        {
            return;
        }

        var (behind, above) = (IsBehind(edge), IsAbove(edge));
        var child = edge.Child.Item;
        var colour = edge.IsLoop ? paint.Warning
            : behind || above ? paint.Accent
            : child.IsDown ? paint.Critical
            : paint.Line;
        var thickness = behind ? 2.5 : above ? 2 : 1.5;

        // Dashes say the same as the colour, for anyone who can't tell the colours apart.
        var broken = edge.IsLoop || child.IsDown || child.IsUnreachable;
        var solid = new Pen(behind || above ? paint.Accent : paint.Line, thickness, lineJoin: PenLineJoin.Round);
        var last = broken ? new Pen(colour, thickness, new DashStyle([4, 3], 0), PenLineCap.Flat, PenLineJoin.Round) : new Pen(colour, thickness, lineJoin: PenLineJoin.Round);

        using (context.PushOpacity(behind || above ? 1 : SelectedNode is not null ? 0.2 : edge.Child.IsContext || edge.Parent.IsContext ? 0.45 : 0.75))
        {
            var row = (ShowsCards ? DependencyMapSizes.Cards : DependencyMapSizes.Dots) is var size ? size.RowGap * _scale : 0;
            var half = size.Height / 2 * _scale;
            if (edge.IsLoop)
            {
                context.DrawLine(last, from, to);
                return;
            }

            if (!ShowsCards && !edge.Child.InBlock)
            {
                context.DrawLine(last, from, to);
                return;
            }

            // Down from the parent, along the gap above the child's row, then
            // into the child: from above, or from the side for one in a block.
            var firstRow = (edge.Child.Level * (size.Height + size.RowGap) * _scale) + _offset.Y - half;
            var bus = firstRow - (row / 2);
            if (edge.Child.InBlock)
            {
                var lane = to.X - ((size.Width + size.ColumnGap) / 2 * _scale);
                Polyline(context, solid, from, new Point(from.X, bus), new Point(lane, bus));
                Polyline(context, last, new Point(lane, bus), new Point(lane, to.Y), to);
            }
            else
            {
                Polyline(context, solid, from, new Point(from.X, bus), new Point(to.X, bus));
                Polyline(context, last, new Point(to.X, bus), to);
            }
        }
    }

    private static void Polyline(DrawingContext context, IPen pen, params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(points[0], isFilled: false);
            foreach (var point in points.Skip(1))
            {
                figure.LineTo(point);
            }

            figure.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawDot(DrawingContext context, DependencyMapNode node, Paint paint)
    {
        var middle = ToScreen(node);
        var radius = DotRadius;
        context.DrawEllipse(paint.Background, null, middle, radius + 2, radius + 2);
        DrawState(context, node, middle, radius, paint);
        if (node.DeviceId == SelectedNode?.DeviceId)
        {
            context.DrawEllipse(null, new Pen(paint.Accent, 3), middle, radius + 5, radius + 5);
        }
        else if (ReferenceEquals(node, _hover))
        {
            context.DrawEllipse(null, new Pen(paint.Line, 1.5), middle, radius + 4, radius + 4);
        }
    }

    /// <summary>The state itself: a filled dot, a cross in it for down, a dashed ring for unreachable and a hollow one for not polled.</summary>
    private void DrawState(DrawingContext context, DependencyMapNode node, Point middle, double radius, Paint paint)
    {
        var item = node.Item;
        if (item.IsUnreachable)
        {
            context.DrawEllipse(paint.Background, new Pen(paint.Text2, Math.Max(1.5, radius * 0.24), new DashStyle([1.6, 1.4], 0)), middle, radius - 1, radius - 1);
            return;
        }

        var fill = _status.Colour(item.StateChange, Converters.StateBrush(item.StateChange?.From), Converters.StateBrush(item.State));
        if (item.State is DeviceState.Disabled or DeviceState.Ignored)
        {
            context.DrawEllipse(paint.Background, new Pen(fill, 2), middle, radius - 1, radius - 1);
            return;
        }

        var size = radius * _status.Scale(item.StateChange, item.IsDown, radius * 2);
        context.DrawEllipse(fill, null, middle, size, size);
        if (item.IsDown && radius >= 5)
        {
            var arm = size * 0.42;
            var pen = new Pen(Brushes.White, Math.Clamp(size * 0.22, 1.2, 2), lineCap: PenLineCap.Round);
            context.DrawLine(pen, new Point(middle.X - arm, middle.Y - arm), new Point(middle.X + arm, middle.Y + arm));
            context.DrawLine(pen, new Point(middle.X + arm, middle.Y - arm), new Point(middle.X - arm, middle.Y + arm));
        }
    }

    private void DrawCard(DrawingContext context, DependencyMapNode node, Paint paint)
    {
        var bounds = CardBounds(node);
        var item = node.Item;
        var isSelected = node.DeviceId == SelectedNode?.DeviceId;
        var isBehind = Dependents?.Contains(node.DeviceId) == true;
        var outline = isSelected ? new Pen(paint.Accent, 3)
            : isBehind ? new Pen(paint.Accent, 1.5)
            : item.IsUnreachable ? new Pen(paint.Text2, 1.5, new DashStyle([4, 3], 0))
            : item.IsDown ? new Pen(paint.Critical, 1.5)
            : new Pen(ReferenceEquals(node, _hover) ? paint.Text2 : paint.Border, 1);
        var corner = 6 * Math.Min(_scale, 1);

        context.DrawRectangle(isSelected ? paint.AccentSoft : paint.Surface, outline, bounds, corner, corner);

        var radius = 5 * _scale;
        var pad = 12 * _scale;
        DrawState(context, node, new Point(bounds.X + pad + radius, bounds.Y + (17 * _scale)), radius, paint);

        // Text grows with the card but is never smaller than 12: the card just holds less of it.
        var size = Math.Max(TextSize, 13 * _scale);
        var small = Math.Max(TextSize, 12 * _scale);
        var left = bounds.X + pad + (radius * 2) + (8 * _scale);
        var room = bounds.Right - (8 * _scale) - left;
        var name = Text(node.DeviceId, item.Name, size, false, room, paint.Text);
        var second = Text(node.DeviceId, node.CardText, small, true, room, item.IsDown ? paint.CriticalText : paint.Text2);
        var top = bounds.Y + ((bounds.Height - name.Height - second.Height) / 2);
        if (top >= bounds.Y - 1)
        {
            context.DrawText(name, new Point(left, top));
            context.DrawText(second, new Point(left, top + name.Height));
        }
        else
        {
            context.DrawText(name, new Point(left, bounds.Y + ((bounds.Height - name.Height) / 2)));
        }

        _labels.Add((node, bounds));
    }

    /// <summary>
    /// The names under the dots, the ones that matter most first, leaving off
    /// any that would print over another name or another device.
    /// </summary>
    /// <returns>How many were left off.</returns>
    private int DrawLabels(DrawingContext context, IReadOnlyList<DependencyMapNode> nodes, Paint paint)
    {
        var radius = DotRadius;
        var taken = nodes.Select(n => ToScreen(n)).Select(p => new Rect(p.X - radius, p.Y - radius, radius * 2, radius * 2)).ToList();
        var grid = new LabelGrid();
        foreach (var dot in taken)
        {
            grid.Add(dot);
        }

        var hidden = 0;
        foreach (var node in nodes.OrderBy(Priority).ThenByDescending(n => n.Item.BehindCount).ThenBy(n => n.Item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var text = Text(node.DeviceId, node.Item.Name, TextSize, false, 240, paint.Text);
            var middle = ToScreen(node);
            var bounds = new Rect(middle.X - (text.Width / 2), middle.Y + radius + (Priority(node) == 0 ? 8 : 5), text.Width, text.Height);
            var plate = bounds.Inflate(new Thickness(4, 1));
            if (Priority(node) > 0 && grid.Intersects(plate))
            {
                hidden++;
                continue;
            }

            grid.Add(plate);
            using (context.PushOpacity(OpacityOf(node)))
            {
                // A plate, so no line runs through the name.
                context.DrawRectangle(paint.Background, null, plate, 3, 3);
                context.DrawText(text, bounds.TopLeft);
            }

            _labels.Add((node, bounds));
        }

        return hidden;

        int Priority(DependencyMapNode node) =>
            node.DeviceId == SelectedNode?.DeviceId || ReferenceEquals(node, _hover) ? 0
            : node.Item.IsDown ? 1
            : SelectedNode is not null && IsPicked(node) ? 2
            : node.HiddenCount > 0 ? 3
            : 4;
    }

    /// <summary>"+12" on a device whose branch is folded away: click it to bring them back.</summary>
    private void DrawFold(DrawingContext context, DependencyMapNode node, Paint paint)
    {
        var text = new FormattedText("+" + node.HiddenCount.ToString("N0", CultureInfo.CurrentCulture), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(paint.Font, weight: FontWeight.SemiBold), TextSize, paint.AccentText);
        var width = Math.Max(text.Width + 12, 24);
        var middle = DrawsCards
            ? new Point(CardBounds(node).Center.X, CardBounds(node).Bottom)
            : new Point(ToScreen(node).X + DotRadius + (width / 2) + 4, ToScreen(node).Y);
        var bounds = new Rect(middle.X - (width / 2), middle.Y - 9, width, 18);
        using (context.PushOpacity(OpacityOf(node)))
        {
            context.DrawRectangle(paint.AccentFill, null, bounds, 9, 9);
            context.DrawText(text, new Point(middle.X - (text.Width / 2), middle.Y - (text.Height / 2)));
        }

        _folds.Add((node, bounds));
    }

    private FormattedText Text(int id, string value, double size, bool second, double room, IBrush brush)
    {
        var key = (id, second, Math.Round(size, 1));
        if (!_texts.TryGetValue(key, out var text))
        {
            text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(BodyFont, weight: second || !ShowsCards ? FontWeight.Normal : FontWeight.SemiBold), size, brush)
            {
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            _texts[key] = text;
        }

        text.MaxTextWidth = Math.Max(room, 1);
        return text;
    }

    private IBrush Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    private FontFamily BodyFont => this.TryFindResource("BodyFont", ActualThemeVariant, out var font) && font is FontFamily family ? family : FontFamily.Default;

    /// <summary>The theme's colours, looked up once a frame.</summary>
    private readonly struct Paint(DependencyMapCanvas map)
    {
        public IBrush Accent { get; } = map.Resource("AccentBrush");

        public IBrush AccentSoft { get; } = map.Resource("AccentSubtleBrush");

        public IBrush AccentFill { get; } = map.Resource("AccentFillBrush");

        public IBrush AccentText { get; } = map.Resource("AccentForegroundBrush");

        public IBrush Background { get; } = map.Resource("BackgroundBrush");

        public IBrush Border { get; } = map.Resource("BorderBrush");

        public IBrush Critical { get; } = map.Resource("CriticalBrush");

        public IBrush CriticalText { get; } = map.Resource("CriticalTagForegroundBrush");

        public IBrush Line { get; } = map.Resource("TextSecondaryBrush");

        public IBrush Surface { get; } = map.Resource("SurfaceBrush");

        public IBrush Text { get; } = map.Resource("TextPrimaryBrush");

        public IBrush Text2 { get; } = map.Resource("TextSecondaryBrush");

        public IBrush Warning { get; } = map.Resource("WarningBrush");

        public FontFamily Font { get; } = map.BodyFont;
    }

    /// <summary>What's been drawn so far, by the squares it touches, so placing thousands of names doesn't compare each with every other.</summary>
    private sealed class LabelGrid
    {
        private const double Square = 80;

        private readonly Dictionary<(int X, int Y), List<Rect>> _squares = new();

        public void Add(Rect rect)
        {
            foreach (var square in Squares(rect))
            {
                if (!_squares.TryGetValue(square, out var there))
                {
                    _squares[square] = there = [];
                }

                there.Add(rect);
            }
        }

        public bool Intersects(Rect rect) => Squares(rect).Any(s => _squares.TryGetValue(s, out var there) && there.Any(rect.Intersects));

        private static IEnumerable<(int X, int Y)> Squares(Rect rect)
        {
            for (var x = (int)Math.Floor(rect.X / Square); x <= (int)Math.Floor(rect.Right / Square); x++)
            {
                for (var y = (int)Math.Floor(rect.Y / Square); y <= (int)Math.Floor(rect.Bottom / Square); y++)
                {
                    yield return (x, y);
                }
            }
        }
    }
}
