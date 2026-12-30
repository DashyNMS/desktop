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
/// Draws the network map (#56, #250) and handles its pointer interaction:
/// wheel to zoom (around the cursor), drag the background to pan, drag a
/// node to move it, click to select, double-click to open the device.
/// Drawn directly in Render - hundreds of nodes and lines as controls would
/// be far slower to lay out and pan - with node positions in map units,
/// mapped to the screen by one scale and offset.
/// </summary>
public sealed class NetworkMapCanvas : Control, IIntelligenceTargetSource
{
    public static readonly StyledProperty<IReadOnlyList<MapNode>?> NodesProperty =
        AvaloniaProperty.Register<NetworkMapCanvas, IReadOnlyList<MapNode>?>(nameof(Nodes));

    public static readonly StyledProperty<IReadOnlyList<MapEdge>?> EdgesProperty =
        AvaloniaProperty.Register<NetworkMapCanvas, IReadOnlyList<MapEdge>?>(nameof(Edges));

    public static readonly StyledProperty<MapNode?> SelectedNodeProperty =
        AvaloniaProperty.Register<NetworkMapCanvas, MapNode?>(nameof(SelectedNode), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Bump to redraw when node names/states change in place (the view model's RenderVersion).</summary>
    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<NetworkMapCanvas, int>(nameof(RenderVersion));

    /// <summary>Settings, Maps, "Jiggle physics" (#207, #220).</summary>
    public static readonly StyledProperty<bool> JiggleEnabledProperty =
        AvaloniaProperty.Register<NetworkMapCanvas, bool>(nameof(JiggleEnabled));

    private const double MinScale = 0.05;
    private const double MaxScale = 4;

    /// <summary>Zoom step used by toolbar buttons and keyboard +/- shortcuts (#675).</summary>
    private const double ZoomStepFactor = 1.25;

    /// <summary>
    /// Below 100% zoom, only alerting (down), selected, hovered and
    /// selected-neighbour nodes are eligible for labels so dense maps stay
    /// readable; at 100% and above, all non-overlapping labels render (#675).
    /// </summary>
    public const double LabelAllScale = 1.0;

    /// <summary>Minimum readable label size (12 px floor, #666/#675).</summary>
    private const double LabelFontSize = 12;

    /// <summary>Extra clearance around each placed label when checking for overlap.</summary>
    private const double LabelHorizontalPadding = 4;
    private const double LabelVerticalPadding = 2;

    /// <summary>How far (screen pixels) the pointer must move before a press becomes a drag rather than a click.</summary>
    private const double DragThreshold = 3;

    private readonly Dictionary<MapNode, FormattedText> _labels = new();
    private readonly List<(MapNode Node, Rect Bounds)> _lastRenderedLabels = new();
    private readonly MapStatusMotion _status;
    private readonly JiggleSimulation<MapNode> _jiggle;

    private double _scale = 1;
    private Vector _offset;
    private MapNode? _hover;
    private MapNode? _dragNode;
    private Point _pressPoint;
    private Point _lastPoint;
    private bool _isPanning;
    private bool _moved;
    private int _lastHiddenLabelCount;
    private bool _zoomNotificationPending;
    private bool _isKeyboardFocused;

    static NetworkMapCanvas()
    {
        AffectsRender<NetworkMapCanvas>(NodesProperty, EdgesProperty, SelectedNodeProperty, RenderVersionProperty, IsFocusedProperty);
        FocusableProperty.OverrideDefaultValue<NetworkMapCanvas>(true);
    }

    public NetworkMapCanvas()
    {
        ClipToBounds = true;
        _jiggle = new JiggleSimulation<MapNode>(InvalidateVisual);
        _status = new MapStatusMotion(this);
        ActualThemeVariantChanged += (_, _) =>
        {
            _labels.Clear();
            InvalidateVisual();
        };
        GotFocus += (_, e) =>
        {
            var keyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            if (_isKeyboardFocused != keyboard)
            {
                _isKeyboardFocused = keyboard;
                InvalidateVisual();
            }
        };
        LostFocus += (_, _) =>
        {
            if (_isKeyboardFocused)
            {
                _isKeyboardFocused = false;
                InvalidateVisual();
            }
        };
    }

    public IReadOnlyList<MapNode>? Nodes { get => GetValue(NodesProperty); set => SetValue(NodesProperty, value); }

    public IReadOnlyList<MapEdge>? Edges { get => GetValue(EdgesProperty); set => SetValue(EdgesProperty, value); }

    public MapNode? SelectedNode { get => GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }

    public int RenderVersion { get => GetValue(RenderVersionProperty); set => SetValue(RenderVersionProperty, value); }

    public bool JiggleEnabled { get => GetValue(JiggleEnabledProperty); set => SetValue(JiggleEnabledProperty, value); }

    /// <summary>Current zoom factor (1.0 = 100%).</summary>
    public double Scale => _scale;

    /// <summary>True when zoom is at or above the threshold that labels non-alerting nodes.</summary>
    public bool IsShowingAllLabels => _scale >= LabelAllScale;

    /// <summary>How many eligible labels were hidden due to overlap on the most recent render pass.</summary>
    public int HiddenLabelCount => _lastHiddenLabelCount;

    /// <summary>True only when the canvas received focus via keyboard navigation (Tab/arrows), not pointer clicks (#730).</summary>
    internal bool IsKeyboardFocused => _isKeyboardFocused;

    /// <summary>Screen-space bounds of every label drawn on the most recent render pass, exposed for layout verification tests.</summary>
    internal IReadOnlyList<(MapNode Node, Rect Bounds)> LastRenderedLabels => _lastRenderedLabels;

    /// <summary>Raised when the user drops a node they dragged - the view model saves the layout.</summary>
    public event EventHandler<MapNode>? NodeMoved;

    /// <summary>Raised on double-clicking a node or pressing Enter on the selected node.</summary>
    public event EventHandler<MapNode>? NodeActivated;

    /// <summary>Raised whenever zoom or the collision-hidden label count changes.</summary>
    public event EventHandler<double>? ZoomChanged;

    /// <summary>Raised when the hovered node changes, with its screen-space centre for positioning the hover card.</summary>
    public event EventHandler<(MapNode? Node, Point ScreenPosition)>? HoveredNodeChanged;

    /// <summary>Zooms in one step around the centre of the viewport.</summary>
    public void ZoomIn() => ZoomAroundViewportCenter(_scale * ZoomStepFactor);

    /// <summary>Zooms out one step around the centre of the viewport.</summary>
    public void ZoomOut() => ZoomAroundViewportCenter(_scale / ZoomStepFactor);

    /// <summary>Sets the zoom factor around the viewport centre (used by zoom controls and tests).</summary>
    internal void SetZoom(double scale) => ZoomAroundViewportCenter(scale);

    private void ZoomAroundViewportCenter(double targetScale)
    {
        var clamped = Math.Clamp(targetScale, MinScale, MaxScale);
        if (Math.Abs(clamped - _scale) < 0.0001)
        {
            return;
        }

        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var before = ToMap(centre);
        _scale = clamped;
        _offset = new Vector(centre.X - (before.X * _scale), centre.Y - (before.Y * _scale));
        SetHover(null);
        ZoomChanged?.Invoke(this, _scale);
        InvalidateVisual();
    }

    /// <summary>Zooms and pans so every node fits, with a margin; leaves small maps at no more than 1:1.</summary>
    public void FitToView()
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (Nodes is not { Count: > 0 } nodes || width <= 0 || height <= 0)
        {
            return;
        }

        var left = nodes.Min(n => n.X);
        var right = nodes.Max(n => n.X);
        var top = nodes.Min(n => n.Y);
        var bottom = nodes.Max(n => n.Y);

        const double margin = 60;
        _scale = Math.Clamp(Math.Min((width - (margin * 2)) / Math.Max(right - left, 1), (height - (margin * 2)) / Math.Max(bottom - top, 1)), MinScale, 1);

        var centre = new Point((left + right) / 2, (top + bottom) / 2);
        _offset = new Vector((width / 2) - (centre.X * _scale), (height / 2) - (centre.Y * _scale));
        SetHover(null);
        ZoomChanged?.Invoke(this, _scale);
        InvalidateVisual();
    }

    /// <summary>Pans (without changing zoom, unless zoomed right out) so this node is in the middle.</summary>
    public void CenterOn(MapNode node)
    {
        var scaleChanged = false;
        if (_scale < LabelAllScale)
        {
            _scale = LabelAllScale;
            scaleChanged = true;
        }

        _offset = new Vector((Bounds.Width / 2) - (node.X * _scale), (Bounds.Height / 2) - (node.Y * _scale));
        SetHover(null);
        if (scaleChanged)
        {
            ZoomChanged?.Invoke(this, _scale);
        }

        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == NodesProperty)
        {
            _labels.Clear();
            _lastRenderedLabels.Clear();
            _jiggle.Clear();
            SetHover(null);
        }
        else if (change.Property == RenderVersionProperty)
        {
            _labels.Clear();
            _status.Play((Nodes ?? []).Select(n => n.StateChange));
        }
        else if (change.Property == JiggleEnabledProperty)
        {
            _jiggle.IsEnabled = change.GetNewValue<bool>();
        }
        else if (change.Property == BoundsProperty
                 && change.GetOldValue<Rect>().Width == 0 && change.GetNewValue<Rect>().Width > 0)
        {
            // First real size after being hidden (the tab wasn't shown yet):
            // there was nothing to fit against until now.
            FitToView();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _zoomNotificationPending = false;
        _jiggle.Clear();
    }

    /// <summary>Whether a node is easing to a new status.</summary>
    internal bool IsStatusMoving => _status.IsRunning;

    private static DrawingContext.PushedState? Swell(DrawingContext context, double scale, Point centre) => scale > 1
        ? context.PushTransform(Matrix.CreateTranslation(-centre.X, -centre.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(centre.X, centre.Y))
        : null;

    public override void Render(DrawingContext context)
    {
        // A transparent fill so empty space takes the pointer, for panning.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        if (Nodes is not { Count: > 0 } nodes)
        {
            _lastRenderedLabels.Clear();
            if (_lastHiddenLabelCount != 0)
            {
                _lastHiddenLabelCount = 0;
                PostZoomChanged();
            }

            DrawFocusFrame(context);
            return;
        }

        var edges = Edges ?? Array.Empty<MapEdge>();
        var selected = SelectedNode;
        var lineBrush = Resource("TextSecondaryBrush", Brushes.Gray);
        var criticalBrush = Resource("CriticalBrush", Brushes.IndianRed);
        var accent = Resource("AccentBrush", Brushes.DodgerBlue);
        var surface = Resource("SurfaceBrush", Brushes.Black);
        var background = Resource("BackgroundBrush", Brushes.Black);

        var neighbours = selected is null
            ? new HashSet<MapNode>()
            : edges.Where(e => e.Touches(selected)).Select(e => ReferenceEquals(e.A, selected) ? e.B : e.A).ToHashSet();

        // Everything not connected to the selection is dimmed, so its
        // connections stand out on a busy map.
        var dimOthers = selected is not null;

        foreach (var edge in edges)
        {
            var highlighted = selected is not null && edge.Touches(selected);
            var thickness = (edge.LinkCount > 1 ? 2.5 : 1.5) * (highlighted ? 1.5 : 1);

            // A link to a down device is both dashed and red so status is clear
            // without relying on colour alone (#675).
            var pen = edge.IsToOfflineDevice
                ? new Pen(criticalBrush, thickness, new DashStyle([4.0, 3.0], 0), PenLineCap.Round)
                : new Pen(highlighted ? accent : lineBrush, thickness);

            var opacity = highlighted ? 1.0 : dimOthers ? 0.15 : edge.IsToOfflineDevice ? 0.85 : 0.70;
            using (context.PushOpacity(opacity))
            {
                DrawEdgeLine(context, pen, edge);
            }
        }

        var radius = NodeRadius;
        var outline = new Pen(surface, 1.5);
        var selectedRing = new Pen(accent, 3);
        var keyboardFocusRing = new Pen(accent, 1.5, new DashStyle([3.0, 2.5], 0), PenLineCap.Round);
        var downMarkPen = new Pen(Brushes.White, Math.Clamp(radius * 0.22, 1.2, 2.0), lineCap: PenLineCap.Round);

        foreach (var node in nodes)
        {
            var centre = Shown(node);
            var isSelected = ReferenceEquals(node, selected);
            var faded = dimOthers && !isSelected && !neighbours.Contains(node);

            using (context.PushOpacity(faded ? 0.3 : 1))
            using (_jiggle.Stretch(node, centre, _scale) is { } stretch ? context.PushTransform(stretch) : default(DrawingContext.PushedState?))
            {
                var fill = _status.Colour(node.StateChange, Converters.StateBrush(node.StateChange?.From), Converters.StateBrush(node.State));
                using var swell = Swell(context, _status.Scale(node.StateChange, node.State == DeviceState.Down, radius * 2), centre);
                var isDisabled = node.State is DeviceState.Disabled or DeviceState.Ignored;

                if (node.IsNeighbour)
                {
                    // A neighbour isn't a LibreNMS device - smaller, and square.
                    var half = radius * 0.7;
                    var rect = new Rect(centre.X - half, centre.Y - half, half * 2, half * 2);
                    if (isDisabled)
                    {
                        context.DrawRectangle(background, new Pen(fill, 2), rect, 2, 2);
                    }
                    else
                    {
                        context.DrawRectangle(fill, outline, rect, 2, 2);
                    }

                    if (isSelected)
                    {
                        context.DrawRectangle(null, selectedRing, new Rect(centre.X - half - 4, centre.Y - half - 4, (half + 4) * 2, (half + 4) * 2), 3, 3);
                        if (_isKeyboardFocused)
                        {
                            context.DrawRectangle(null, keyboardFocusRing, new Rect(centre.X - half - 8, centre.Y - half - 8, (half + 8) * 2, (half + 8) * 2), 4, 4);
                        }
                    }
                }
                else
                {
                    if (isDisabled)
                    {
                        // Hollow circle for disabled/ignored devices so state doesn't rely on colour alone (#675).
                        context.DrawEllipse(background, new Pen(fill, 2), centre, radius, radius);
                    }
                    else
                    {
                        context.DrawEllipse(fill, outline, centre, radius, radius);
                    }

                    // Crisp white cross inside down nodes for a redundant non-colour status cue (#675).
                    if (node.State == DeviceState.Down && radius >= 5)
                    {
                        var arm = radius * 0.42;
                        context.DrawLine(downMarkPen, new Point(centre.X - arm, centre.Y - arm), new Point(centre.X + arm, centre.Y + arm));
                        context.DrawLine(downMarkPen, new Point(centre.X + arm, centre.Y - arm), new Point(centre.X - arm, centre.Y + arm));
                    }

                    if (isSelected)
                    {
                        context.DrawEllipse(null, selectedRing, centre, radius + 4, radius + 4);
                        if (_isKeyboardFocused)
                        {
                            context.DrawEllipse(null, keyboardFocusRing, centre, radius + 8, radius + 8);
                        }
                    }
                }
            }
        }

        // Labels last, in priority order with collision-hiding so no two labels
        // ever print over each other (#675).
        RenderLabels(context, nodes, selected, neighbours, dimOthers, radius, surface, background);
        DrawFocusFrame(context);
    }

    /// <summary>Candidate label passed to <see cref="SelectNonOverlappingLabels"/>.</summary>
    internal readonly record struct LabelCandidate(MapNode Node, Rect Bounds, Rect PaddedBounds, bool Emphasise);

    /// <summary>
    /// Greedy priority-order collision filter: accepts a candidate only when its
    /// padded screen rectangle does not intersect any higher-priority label.
    /// </summary>
    internal static List<LabelCandidate> SelectNonOverlappingLabels(IReadOnlyList<LabelCandidate> orderedCandidates)
    {
        var accepted = new List<LabelCandidate>(orderedCandidates.Count);
        foreach (var candidate in orderedCandidates)
        {
            var overlaps = false;
            for (var i = 0; i < accepted.Count; i++)
            {
                if (candidate.PaddedBounds.Intersects(accepted[i].PaddedBounds))
                {
                    overlaps = true;
                    break;
                }
            }

            if (!overlaps)
            {
                accepted.Add(candidate);
            }
        }

        return accepted;
    }

    private void RenderLabels(
        DrawingContext context,
        IReadOnlyList<MapNode> nodes,
        MapNode? selected,
        HashSet<MapNode> neighbours,
        bool dimOthers,
        double radius,
        IBrush surface,
        IBrush background)
    {
        var labelAll = _scale >= LabelAllScale;
        var candidates = new List<(int Priority, int Connections, MapNode Node, bool Emphasise)>();

        foreach (var node in nodes)
        {
            var isFocus = ReferenceEquals(node, selected) || ReferenceEquals(node, _hover);
            var isAlerting = node.IsAlerting;
            var isNeighbourOfSelected = neighbours.Contains(node);

            int priority;
            if (isFocus)
            {
                priority = 0;
            }
            else if (isAlerting && (!dimOthers || isNeighbourOfSelected))
            {
                priority = 1;
            }
            else if (isNeighbourOfSelected)
            {
                priority = 2;
            }
            else if (labelAll && !dimOthers)
            {
                priority = 3;
            }
            else
            {
                continue;
            }

            candidates.Add((priority, node.ConnectionCount, node, isFocus || isAlerting));
        }

        candidates.Sort((a, b) =>
        {
            var byPriority = a.Priority.CompareTo(b.Priority);
            if (byPriority != 0)
            {
                return byPriority;
            }

            var byDegree = b.Connections.CompareTo(a.Connections);
            if (byDegree != 0)
            {
                return byDegree;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.Node.Name, b.Node.Name);
        });

        var prepared = new List<LabelCandidate>(candidates.Count);
        foreach (var item in candidates)
        {
            var text = GetOrCreateLabel(item.Node);
            var centre = Shown(item.Node);
            var origin = new Point(centre.X - (text.Width / 2), centre.Y + radius + 4);
            var bounds = new Rect(origin.X, origin.Y, text.Width, text.Height);
            var padded = new Rect(
                origin.X - LabelHorizontalPadding,
                origin.Y - LabelVerticalPadding,
                text.Width + (LabelHorizontalPadding * 2),
                text.Height + (LabelVerticalPadding * 2));
            prepared.Add(new LabelCandidate(item.Node, bounds, padded, item.Emphasise));
        }

        var visible = SelectNonOverlappingLabels(prepared);
        var hiddenCount = prepared.Count - visible.Count;
        if (hiddenCount != _lastHiddenLabelCount)
        {
            _lastHiddenLabelCount = hiddenCount;
            PostZoomChanged();
        }

        _lastRenderedLabels.Clear();

        foreach (var placed in visible)
        {
            var text = GetOrCreateLabel(placed.Node);
            var origin = placed.Bounds.TopLeft;

            // Every label gets a backing plate so links never slice through text;
            // focused and alerting labels use a stronger surface plate (#675).
            var plateBrush = placed.Emphasise ? surface : background;
            var plateOpacity = placed.Emphasise ? 0.92 : 0.78;
            using (context.PushOpacity(plateOpacity))
            {
                context.DrawRectangle(
                    plateBrush,
                    null,
                    new Rect(origin.X - 4, origin.Y - 1, text.Width + 8, text.Height + 2),
                    3,
                    3);
            }

            context.DrawText(text, origin);
            _lastRenderedLabels.Add((placed.Node, placed.Bounds));
        }
    }

    private FormattedText GetOrCreateLabel(MapNode node)
    {
        if (!_labels.TryGetValue(node, out var text))
        {
            text = new FormattedText(
                node.Name,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(this.TryFindResource("BodyFont", ActualThemeVariant, out var font) && font is FontFamily family ? family : FontFamily.Default),
                LabelFontSize,
                Resource("TextPrimaryBrush", Brushes.White));
            _labels[node] = text;
        }

        return text;
    }

    private void DrawFocusFrame(DrawingContext context)
    {
        if (!_isKeyboardFocused)
        {
            return;
        }

        var accent = Resource("AccentBrush", Brushes.DodgerBlue);
        var rect = new Rect(Bounds.Size).Deflate(1.5);
        context.DrawRectangle(null, new Pen(accent, 2), rect, 4, 4);
    }

    /// <summary>
    /// Coalesces and posts <see cref="ZoomChanged"/> after the current render
    /// pass finishes so raising <c>PropertyChanged</c> never invalidates layout
    /// synchronously inside <see cref="Render"/> (#728).
    /// </summary>
    private void PostZoomChanged()
    {
        if (_zoomNotificationPending)
        {
            return;
        }

        _zoomNotificationPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _zoomNotificationPending = false;
            if (VisualRoot is not null)
            {
                ZoomChanged?.Invoke(this, _scale);
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Node size tracks zoom, within limits - still findable zoomed out, not huge zoomed in.</summary>
    private double NodeRadius => Math.Clamp(8 * _scale, 3.5, 13);

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private Point ToScreen(MapNode node) => new((node.X * _scale) + _offset.X, (node.Y * _scale) + _offset.Y);

    /// <summary>The nodes linked to <paramref name="node"/>, which wobble a little in sympathy when it's dragged.</summary>
    private IEnumerable<MapNode> LinkedTo(MapNode node)
        => (Edges ?? Array.Empty<MapEdge>()).Where(e => e.Touches(node)).Select(e => ReferenceEquals(e.A, node) ? e.B : e.A);

    /// <summary>Where <paramref name="node"/> is drawn: its real position plus any jiggle still settling.</summary>
    private Point Shown(MapNode node) => ToScreen(node) + (_jiggle.Offset(node) * _scale);

    /// <summary>
    /// A link, straight - or, while either end is still jiggling, bowed back
    /// towards where its ends are coming from, like a rubber band dragged
    /// through jelly.
    /// </summary>
    private void DrawEdgeLine(DrawingContext context, IPen pen, MapEdge edge)
    {
        var a = Shown(edge.A);
        var b = Shown(edge.B);
        var bow = (_jiggle.Offset(edge.A) + _jiggle.Offset(edge.B)) * (_scale * 0.6);
        if (bow.SquaredLength < 0.25)
        {
            context.DrawLine(pen, a, b);
            return;
        }

        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(a, isFilled: false);
            figure.QuadraticBezierTo(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2) + bow, b);
            figure.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private Point ToMap(Point screen) => new((screen.X - _offset.X) / _scale, (screen.Y - _offset.Y) / _scale);

    private MapNode? HitTest(Point screen)
    {
        if (Nodes is not { } nodes)
        {
            return null;
        }

        var reach = NodeRadius + 4;
        MapNode? best = null;
        var bestDistance = double.MaxValue;

        foreach (var node in nodes)
        {
            var distance = Point.Distance(Shown(node), screen);
            if (distance <= reach && distance < bestDistance)
            {
                best = node;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>What a right-click asks Intelligence about (#331): the node under it, else the link.</summary>
    object? IIntelligenceTargetSource.IntelligenceTarget(Point? at)
        => at is { } point ? (object?)HitTest(point) ?? HitEdge(point) : SelectedNode;

    private MapEdge? HitEdge(Point screen)
    {
        MapEdge? best = null;
        var bestDistance = EdgeReach;
        foreach (var edge in Edges ?? Array.Empty<MapEdge>())
        {
            var (a, b) = (Shown(edge.A), Shown(edge.B));
            Vector line = b - a;
            var along = line.SquaredLength > 0 ? Math.Clamp(Vector.Dot((Vector)(screen - a), line) / line.SquaredLength, 0, 1) : 0;
            var distance = Point.Distance(a + line * along, screen);
            if (distance <= bestDistance) (best, bestDistance) = (edge, distance);
        }

        return best;
    }

    /// <summary>How near a link counts as on it: it's drawn a pixel or two wide.</summary>
    private const double EdgeReach = 6;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (_isKeyboardFocused)
        {
            _isKeyboardFocused = false;
            InvalidateVisual();
        }

        Focus(NavigationMethod.Pointer);
        var point = e.GetPosition(this);
        var hit = HitTest(point);

        if (e.ClickCount == 2 && hit is not null)
        {
            NodeActivated?.Invoke(this, hit);
            e.Handled = true;
            return;
        }

        _pressPoint = point;
        _lastPoint = point;
        _moved = false;

        if (hit is not null)
        {
            SelectedNode = hit;
            _dragNode = hit;
        }
        else
        {
            _isPanning = true;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);

        if (_dragNode is not null || _isPanning)
        {
            if (!_moved && Point.Distance(point, _pressPoint) < DragThreshold)
            {
                return;
            }

            _moved = true;
            SetHover(null);

            if (_dragNode is not null)
            {
                var map = ToMap(point);
                var delta = new Vector(map.X - _dragNode.X, map.Y - _dragNode.Y);
                _dragNode.X = map.X;
                _dragNode.Y = map.Y;
                _jiggle.Moved(_dragNode, delta, LinkedTo(_dragNode));
            }
            else
            {
                _offset += point - _lastPoint;
            }

            _lastPoint = point;
            InvalidateVisual();
            return;
        }

        var hover = HitTest(point);
        SetHover(hover);
    }

    private void SetHover(MapNode? hover)
    {
        if (ReferenceEquals(hover, _hover))
        {
            return;
        }

        _hover = hover;
        Cursor = hover is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        HoveredNodeChanged?.Invoke(this, (hover, hover is null ? default : Shown(hover)));
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (_dragNode is not null && _moved)
        {
            NodeMoved?.Invoke(this, _dragNode);
        }
        else if (_isPanning && !_moved)
        {
            // A plain click on empty space clears the selection.
            SelectedNode = null;
        }

        _dragNode = null;
        _isPanning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHover(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        switch (e.Key)
        {
            case Key.Escape when SelectedNode is not null:
                SelectedNode = null;
                e.Handled = true;
                return;
            case Key.Enter when SelectedNode is not null:
                NodeActivated?.Invoke(this, SelectedNode);
                e.Handled = true;
                return;
            case Key.Space when SelectedNode is null && Nodes is { Count: > 0 } nodes:
                var first = FindNextNodeByKey(nodes, null, Key.Right);
                if (first is not null)
                {
                    SelectedNode = first;
                    EnsureNodeVisible(first);
                    e.Handled = true;
                }

                return;
            case Key.Add or Key.OemPlus:
                ZoomIn();
                e.Handled = true;
                return;
            case Key.Subtract or Key.OemMinus:
                ZoomOut();
                e.Handled = true;
                return;
            case Key.D0 or Key.NumPad0:
                FitToView();
                e.Handled = true;
                return;
            case Key.PageDown or Key.OemCloseBrackets:
                SelectSequentialNode(step: 1);
                e.Handled = true;
                return;
            case Key.PageUp or Key.OemOpenBrackets:
                SelectSequentialNode(step: -1);
                e.Handled = true;
                return;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                HandleArrowKey(e);
                return;
        }
    }

    private void SelectSequentialNode(int step)
    {
        if (Nodes is not { Count: > 0 } nodes)
        {
            return;
        }

        var next = FindSequentialNode(nodes, SelectedNode, step);
        if (next is not null)
        {
            SelectedNode = next;
            EnsureNodeVisible(next);
        }
    }

    /// <summary>
    /// Deterministic sequential traversal (PageDown/PageUp or ]/[) across all
    /// nodes in alerting-first order, guaranteeing 100% reachability in any layout (#675).
    /// </summary>
    internal static MapNode? FindSequentialNode(IReadOnlyList<MapNode> nodes, MapNode? current, int step)
    {
        if (nodes.Count == 0)
        {
            return null;
        }

        var ordered = nodes
            .OrderBy(n => n.IsAlerting ? 0 : 1)
            .ThenByDescending(n => n.ConnectionCount)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (current is null)
        {
            return step < 0 ? ordered[^1] : ordered[0];
        }

        var index = ordered.IndexOf(current);
        if (index < 0)
        {
            return ordered[0];
        }

        return ordered[(index + step + ordered.Count) % ordered.Count];
    }

    private void HandleArrowKey(KeyEventArgs e)
    {
        var panMode = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (panMode)
        {
            const double panStep = 60;
            _offset += e.Key switch
            {
                Key.Left => new Vector(panStep, 0),
                Key.Right => new Vector(-panStep, 0),
                Key.Up => new Vector(0, panStep),
                Key.Down => new Vector(0, -panStep),
                _ => default,
            };
            SetHover(null);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (Nodes is not { Count: > 0 } nodes)
        {
            return;
        }

        var next = FindNextNodeByKey(nodes, SelectedNode, e.Key);
        if (next is not null)
        {
            SelectedNode = next;
            EnsureNodeVisible(next);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Picks the next node for arrow-key navigation: chooses the nearest node in
    /// the arrow's direction, falling back to deterministic cycling so every node
    /// is reachable from the keyboard (#675).
    /// </summary>
    internal static MapNode? FindNextNodeByKey(IReadOnlyList<MapNode> nodes, MapNode? current, Key key)
    {
        if (nodes.Count == 0)
        {
            return null;
        }

        var ordered = nodes
            .OrderBy(n => n.IsAlerting ? 0 : 1)
            .ThenByDescending(n => n.ConnectionCount)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (current is null)
        {
            return ordered[0];
        }

        var dir = key switch
        {
            Key.Right => new Vector(1, 0),
            Key.Left => new Vector(-1, 0),
            Key.Down => new Vector(0, 1),
            Key.Up => new Vector(0, -1),
            _ => default,
        };

        MapNode? best = null;
        var bestScore = double.MaxValue;
        foreach (var candidate in nodes)
        {
            if (ReferenceEquals(candidate, current))
            {
                continue;
            }

            var dx = candidate.X - current.X;
            var dy = candidate.Y - current.Y;
            var forward = (dx * dir.X) + (dy * dir.Y);
            if (forward <= 0.5)
            {
                continue;
            }

            var lateral = Math.Abs((dx * dir.Y) - (dy * dir.X));
            var score = forward + (lateral * 2.2);
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (best is not null)
        {
            return best;
        }

        var index = ordered.IndexOf(current);
        if (index < 0)
        {
            return ordered[0];
        }

        var step = key is Key.Left or Key.Up ? -1 : 1;
        return ordered[(index + step + ordered.Count) % ordered.Count];
    }

    private void EnsureNodeVisible(MapNode node)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var screen = Shown(node);
        const double pad = 48;
        if (screen.X < pad || screen.X > Bounds.Width - pad || screen.Y < pad || screen.Y > Bounds.Height - pad)
        {
            SetHover(null);
            _offset = new Vector((Bounds.Width / 2) - (node.X * _scale), (Bounds.Height / 2) - (node.Y * _scale));
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        var point = e.GetPosition(this);
        var before = ToMap(point);
        _scale = Math.Clamp(_scale * Math.Pow(1.15, e.Delta.Y), MinScale, MaxScale);

        // Keep the point under the cursor fixed while zooming.
        SetHover(null);
        _offset = new Vector(point.X - (before.X * _scale), point.Y - (before.Y * _scale));
        ZoomChanged?.Invoke(this, _scale);
        InvalidateVisual();
        e.Handled = true;
    }
}
