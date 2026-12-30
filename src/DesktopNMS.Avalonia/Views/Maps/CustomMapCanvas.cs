using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using DesktopNMS.Core.CustomMaps;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>What's under the pointer on a custom map: a node, a link, or neither (the map itself).</summary>
public readonly record struct CustomMapHit(string? NodeId, string? EdgeId)
{
    public bool IsEmpty => NodeId is null && EdgeId is null;
}

/// <summary>
/// Draws a custom map and handles its pointer interaction (#250, from the WPF
/// app's CustomMapCanvas). Everything is drawn in the map's own coordinates
/// (its Width × Height, like LibreNMS's) under one scale and offset, so text
/// and lines zoom with the diagram. Viewing: pan, zoom, click a node for
/// details, double-click to open it. Editing: drag nodes (snapped to the
/// map's grid, several together), link midpoints and bends, and the legend;
/// click to select for the properties panel.
/// </summary>
public sealed class CustomMapCanvas : Control
{
    public static readonly StyledProperty<CustomMapDocument?> MapProperty =
        AvaloniaProperty.Register<CustomMapCanvas, CustomMapDocument?>(nameof(Map));

    public static readonly StyledProperty<CustomMapVisuals> VisualsProperty =
        AvaloniaProperty.Register<CustomMapCanvas, CustomMapVisuals>(nameof(Visuals), CustomMapVisuals.Empty);

    public static readonly StyledProperty<bool> IsEditingProperty =
        AvaloniaProperty.Register<CustomMapCanvas, bool>(nameof(IsEditing));

    public static readonly StyledProperty<string?> SelectedNodeIdProperty =
        AvaloniaProperty.Register<CustomMapCanvas, string?>(nameof(SelectedNodeId));

    public static readonly StyledProperty<string?> SelectedEdgeIdProperty =
        AvaloniaProperty.Register<CustomMapCanvas, string?>(nameof(SelectedEdgeId));

    /// <summary>Every selected node (#786), when a host can select several; otherwise <see cref="SelectedNodeId"/> alone.</summary>
    public static readonly StyledProperty<IReadOnlySet<string>?> SelectedNodeIdsProperty =
        AvaloniaProperty.Register<CustomMapCanvas, IReadOnlySet<string>?>(nameof(SelectedNodeIds));

    /// <summary>The selected link's picked bend (#757), or -1.</summary>
    public static readonly StyledProperty<int> SelectedBendProperty =
        AvaloniaProperty.Register<CustomMapCanvas, int>(nameof(SelectedBend), -1);

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<CustomMapCanvas, int>(nameof(RenderVersion));

    public static readonly StyledProperty<IMapTiles?> TilesProperty =
        AvaloniaProperty.Register<CustomMapCanvas, IMapTiles?>(nameof(Tiles));

    public static readonly StyledProperty<string> TileTemplateProperty =
        AvaloniaProperty.Register<CustomMapCanvas, string>(nameof(TileTemplate), TileUrlTemplate.Default);

    /// <summary>Settings, Maps, "Jiggle physics" (#207, #220).</summary>
    public static readonly StyledProperty<bool> JiggleEnabledProperty =
        AvaloniaProperty.Register<CustomMapCanvas, bool>(nameof(JiggleEnabled));

    /// <summary>Off hides the link-utilisation legend - a compact dashboard tile (#787).</summary>
    public static readonly StyledProperty<bool> ShowLegendProperty =
        AvaloniaProperty.Register<CustomMapCanvas, bool>(nameof(ShowLegend), true);

    /// <summary>What resting the pointer on a node or link shows (#784); null for no tooltips.</summary>
    public static readonly StyledProperty<Func<CustomMapHit, CustomMapHoverText?>?> DescribeProperty =
        AvaloniaProperty.Register<CustomMapCanvas, Func<CustomMapHit, CustomMapHoverText?>?>(nameof(Describe));

    private const double MinScale = 0.05;

    /// <summary>Text smaller than this on screen, in pixels, isn't drawn - it can't be read.</summary>
    private const double MinReadableText = 8;
    private const double MaxScale = 8;
    private const double DragThreshold = 3;

    private readonly Dictionary<string, Rect> _nodeBounds = new();
    private readonly Dictionary<string, Bitmap?> _images = new();
    private readonly Dictionary<(string Symbol, string Colour), IImage> _symbols = new();
    private readonly Dictionary<string, IBrush> _brushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly JiggleSimulation<CustomMapNode> _jiggle;
    private readonly MapStatusMotion _status;
    private Rect? _legendBounds;

    private double _scale = 1;
    private Vector _offset;
    private Point _pressScreen;
    private Point _lastScreen;
    private bool _moved;
    private DragKind _drag;

    /// <summary>A node, link midpoint or bend, or the legend is being dragged - so Ctrl+S waits for it to land (#684).</summary>
    public bool IsDragging => _drag is DragKind.Node or DragKind.Midpoint or DragKind.Bend or DragKind.NewBend or DragKind.Legend;
    private CustomMapNode? _dragNode;
    private CustomMapEdge? _dragEdge;
    private int _dragBend;
    private Vector _grabOffset;

    /// <summary>One of several selected nodes was pressed: a click picks just it, but a drag moves them all, so it waits to see which.</summary>
    private string? _clickOnRelease;

    private enum DragKind
    {
        None,
        Pan,
        Node,
        Midpoint,
        Bend,
        NewBend,
        Legend,
    }

    static CustomMapCanvas()
    {
        AffectsRender<CustomMapCanvas>(MapProperty, VisualsProperty, IsEditingProperty, SelectedNodeIdProperty, SelectedEdgeIdProperty, SelectedNodeIdsProperty, SelectedBendProperty, RenderVersionProperty, TileTemplateProperty, ShowLegendProperty);
        FocusableProperty.OverrideDefaultValue<CustomMapCanvas>(true);
    }

    public CustomMapCanvas()
    {
        ClipToBounds = true;
        _jiggle = new JiggleSimulation<CustomMapNode>(InvalidateVisual);
        _status = new MapStatusMotion(this);
    }

    public CustomMapDocument? Map { get => GetValue(MapProperty); set => SetValue(MapProperty, value); }

    public CustomMapVisuals Visuals { get => GetValue(VisualsProperty); set => SetValue(VisualsProperty, value); }

    public bool IsEditing { get => GetValue(IsEditingProperty); set => SetValue(IsEditingProperty, value); }

    public string? SelectedNodeId { get => GetValue(SelectedNodeIdProperty); set => SetValue(SelectedNodeIdProperty, value); }

    public string? SelectedEdgeId { get => GetValue(SelectedEdgeIdProperty); set => SetValue(SelectedEdgeIdProperty, value); }

    public IReadOnlySet<string>? SelectedNodeIds { get => GetValue(SelectedNodeIdsProperty); set => SetValue(SelectedNodeIdsProperty, value); }

    public int SelectedBend { get => GetValue(SelectedBendProperty); set => SetValue(SelectedBendProperty, value); }

    public int RenderVersion { get => GetValue(RenderVersionProperty); set => SetValue(RenderVersionProperty, value); }

    public IMapTiles? Tiles { get => GetValue(TilesProperty); set => SetValue(TilesProperty, value); }

    public string TileTemplate { get => GetValue(TileTemplateProperty); set => SetValue(TileTemplateProperty, value); }

    public bool JiggleEnabled { get => GetValue(JiggleEnabledProperty); set => SetValue(JiggleEnabledProperty, value); }

    public bool ShowLegend { get => GetValue(ShowLegendProperty); set => SetValue(ShowLegendProperty, value); }

    public Func<CustomMapHit, CustomMapHoverText?>? Describe { get => GetValue(DescribeProperty); set => SetValue(DescribeProperty, value); }

    /// <summary>A click on empty space, in map coordinates.</summary>
    public event EventHandler<Point>? BackgroundClicked;

    public event EventHandler<string>? NodeClicked;

    /// <summary>A node pressed with Ctrl (or Cmd) held while editing: add it to the selection or take it out (#786).</summary>
    public event EventHandler<string>? NodeToggled;

    public event EventHandler<string>? NodeActivated;

    /// <summary>A bend of the selected link was pressed (#757).</summary>
    public event EventHandler<(string EdgeId, int Bend)>? BendClicked;

    /// <summary>A bend was double-clicked, to take it out (#757).</summary>
    public event EventHandler<(string EdgeId, int Bend)>? BendRemoved;

    public event EventHandler<string>? EdgeClicked;

    /// <summary>A double-click on a link while viewing - opens its port (#784).</summary>
    public event EventHandler<string>? EdgeActivated;

    /// <summary>A right-click, or the Menu key or Shift+F10 on the selected node (#784): what's under it, empty for the map itself.</summary>
    public event EventHandler<CustomMapHit>? MenuRequested;

    /// <summary>The zoom changed, from the wheel, keys or a menu - so a host can drop its auto-fit (#787).</summary>
    public event EventHandler? ZoomedByUser;

    /// <summary>The whole map was fitted to the view - so a host can take up its auto-fit again (#787).</summary>
    public event EventHandler? FittedToView;

    /// <summary>A node, link midpoint or the legend was dragged to a new place.</summary>
    public event EventHandler? Moved;

    /// <summary>Scales and centres the whole map area in the window.</summary>
    public void FitToView()
    {
        if (Map is not { } map || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        const double margin = 20;
        _scale = Math.Clamp(Math.Min((Bounds.Width - (margin * 2)) / map.Width, (Bounds.Height - (margin * 2)) / map.Height), MinScale, 2);
        _offset = new Vector((Bounds.Width - (map.Width * _scale)) / 2, (Bounds.Height - (map.Height * _scale)) / 2);
        InvalidateVisual();
        FittedToView?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Zooms by <paramref name="factor"/> about the middle of the view - the +/- keys, buttons and menu (#784).</summary>
    public void ZoomBy(double factor) => ZoomAbout(new Point(Bounds.Width / 2, Bounds.Height / 2), _scale * factor);

    /// <summary>One map pixel per screen pixel, keeping the middle of the view where it is - the 1 key (#784).</summary>
    public void ActualSize() => ZoomAbout(new Point(Bounds.Width / 2, Bounds.Height / 2), 1);

    private void ZoomAbout(Point screen, double scale)
    {
        var before = ToMap(screen);
        _scale = Math.Clamp(scale, MinScale, MaxScale);
        _offset = new Vector(screen.X - (before.X * _scale), screen.Y - (before.Y * _scale));
        InvalidateVisual();
        ZoomedByUser?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The selected node's middle on screen, for a keyboard-opened menu.</summary>
    public Point? ScreenPointOf(string? nodeId) =>
        nodeId is not null && _nodeBounds.TryGetValue(nodeId, out var bounds)
            ? new Point((bounds.Center.X * _scale) + _offset.X, (bounds.Center.Y * _scale) + _offset.Y)
            : null;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MapProperty)
        {
            _images.Clear();
            _jiggle.Clear();
        }
        else if (change.Property == VisualsProperty)
        {
            _status.Play(Visuals.Nodes.Values.Select(n => n.Change));
        }
        else if (change.Property == JiggleEnabledProperty)
        {
            _jiggle.IsEnabled = change.GetNewValue<bool>();
        }
        else if (change.Property == TilesProperty)
        {
            if (change.OldValue is IMapTileService old)
            {
                old.TileLoaded -= OnTileLoaded;
            }

            if (change.NewValue is IMapTileService tiles)
            {
                tiles.TileLoaded += OnTileLoaded;
            }
        }
        else if (change.Property == BoundsProperty && change.GetOldValue<Rect>().Width == 0 && change.GetNewValue<Rect>().Width > 0)
        {
            FitToView();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _jiggle.Clear();
    }

    private void OnTileLoaded(object? sender, EventArgs e)
    {
        if (Map?.Background.Type == CustomMapBackgroundType.Map)
        {
            InvalidateVisual();
        }
    }

    // ------------------------------------------------------------------ render

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Resource("BackgroundBrush", Brushes.Black), new Rect(Bounds.Size));
        _nodeBounds.Clear();
        _legendBounds = null;

        if (Map is not { } map)
        {
            return;
        }

        var view = context.PushTransform(new Matrix(_scale, 0, 0, _scale, _offset.X, _offset.Y));

        var area = new Rect(0, 0, map.Width, map.Height);
        DrawBackground(context, map, area);

        if (IsEditing)
        {
            DrawGrid(context, map, area);
        }

        var nodes = map.Nodes.ToDictionary(n => n.Id);

        // Nodes are measured first - links end at a node's edge, not its centre.
        var shapes = map.Nodes.ToDictionary(n => n.Id, MeasureNode);

        foreach (var edge in map.Edges)
        {
            if (nodes.TryGetValue(edge.Node1Id, out var a) && nodes.TryGetValue(edge.Node2Id, out var b))
            {
                DrawEdge(context, map, edge, (a, shapes[a.Id]), (b, shapes[b.Id]));
            }
        }

        foreach (var node in map.Nodes)
        {
            DrawNode(context, map, node, shapes[node.Id]);
        }

        view.Dispose();

        // On screen rather than on the map, so it stays a small key at any zoom.
        if (map.Legend.IsVisible && ShowLegend && (IsEditing || map.Edges.Any(e => e.PortId is not null)))
        {
            DrawLegend(context, map);
        }
    }

    private void DrawBackground(DrawingContext context, CustomMapDocument map, Rect area)
    {
        var border = new Pen(Resource("BorderBrush", Brushes.Gray), 1 / _scale);

        switch (map.Background.Type)
        {
            case CustomMapBackgroundType.Colour:
                context.DrawRectangle(BrushFor(map.Background.Colour), border, area);
                break;

            case CustomMapBackgroundType.Image when ImageFor(map, map.Background.ImageId) is { } image:
                // Stretched to the map area, as LibreNMS does.
                context.DrawImage(image, area);
                context.DrawRectangle(null, border, area);
                break;

            case CustomMapBackgroundType.Map:
                context.DrawRectangle(Resource("SurfaceAltBrush", Brushes.DimGray), null, area);
                using (context.PushClip(area))
                {
                    DrawTiles(context, map);
                }

                context.DrawRectangle(null, border, area);
                break;

            default:
                context.DrawRectangle(Resource("SurfaceBrush", Brushes.Black), border, area);
                break;
        }
    }

    /// <summary>
    /// A geographic background: the map area is a window onto web map tiles
    /// at the chosen zoom, centred on the chosen point, one map pixel per
    /// tile pixel - LibreNMS's "map" background.
    /// </summary>
    private void DrawTiles(DrawingContext context, CustomMapDocument map)
    {
        if (Tiles is not IMapTileService tiles)
        {
            return;
        }

        var zoom = Math.Clamp(map.Background.Zoom, 0, 19);
        var scale = Math.Pow(2, zoom);
        var centre = WebMercator.ToWorld(map.Background.Latitude, map.Background.Longitude);

        var left = (centre.X * scale) - (map.Width / 2.0);
        var top = (centre.Y * scale) - (map.Height / 2.0);
        var count = 1 << zoom;
        var size = WebMercator.TileSize;

        var x0 = Math.Max(0, (int)Math.Floor(left / size));
        var x1 = Math.Min(count - 1, (int)Math.Floor((left + map.Width) / size));
        var y0 = Math.Max(0, (int)Math.Floor(top / size));
        var y1 = Math.Min(count - 1, (int)Math.Floor((top + map.Height) / size));

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (tiles.GetTile(TileTemplate, zoom, x, y) is { } image)
                {
                    context.DrawImage(image, new Rect((x * size) - left, (y * size) - top, size + 0.5, size + 0.5));
                }
            }
        }
    }

    /// <summary>The snapping grid, while editing - thinned out when zoomed far enough out that it'd be a solid wash.</summary>
    private void DrawGrid(DrawingContext context, CustomMapDocument map, Rect area)
    {
        if (map.NodeAlign <= 0)
        {
            return;
        }

        var step = (double)map.NodeAlign;
        while (step * _scale < 12)
        {
            step *= 2;
        }

        var pen = new Pen(Resource("BorderBrush", Brushes.Gray), 1 / _scale);
        using (context.PushOpacity(0.35))
        {
            for (var x = step; x < area.Width; x += step)
            {
                context.DrawLine(pen, new Point(x, 0), new Point(x, area.Height));
            }

            for (var y = step; y < area.Height; y += step)
            {
                context.DrawLine(pen, new Point(0, y), new Point(area.Width, y));
            }
        }
    }

    /// <summary>How big a node is drawn and where its label goes - shared by drawing and hit-testing.</summary>
    private sealed record NodeShape(FormattedText? Label, Size Body, bool LabelInside);

    private NodeShape MeasureNode(CustomMapNode node)
    {
        var visual = Visuals.Nodes.GetValueOrDefault(node.Id);

        // A hidden label (a compact widget) still sizes its box, so the
        // diagram keeps its shape; it just isn't drawn.
        var text = visual?.Label ?? node.Label;
        var measured = string.IsNullOrWhiteSpace(text) ? node.Label : text;
        var label = string.IsNullOrWhiteSpace(measured)
            ? null
            : new FormattedText(measured, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFor(node.TextFace)),
                Math.Max(1, node.TextSize), BrushFor(visual?.Text ?? node.TextColour));

        var inside = CustomMapNodeStyles.HasLabelInside(node.Style);
        var textSize = label is null ? default : new Size(label.Width, label.Height);
        if (string.IsNullOrWhiteSpace(text))
        {
            label = null;
        }
        const double padding = 6;

        var body = node.Style switch
        {
            CustomMapNodeStyles.Text => textSize,
            CustomMapNodeStyles.Box => new Size(textSize.Width + (padding * 2), textSize.Height + (padding * 2)),
            CustomMapNodeStyles.Ellipse => new Size((textSize.Width + (padding * 2)) * 1.3, (textSize.Height + (padding * 2)) * 1.3),
            CustomMapNodeStyles.Circle => Square(Math.Max(textSize.Width, textSize.Height) + (padding * 2)),
            CustomMapNodeStyles.Database => new Size(textSize.Width + (padding * 2), textSize.Height + (padding * 2) + 12),
            _ => Square(node.Size * 1.2),
        };

        return new NodeShape(label, new Size(Math.Max(body.Width, 8), Math.Max(body.Height, 8)), inside);
    }

    private static Size Square(double side) => new(side, side);

    private void DrawNode(DrawingContext context, CustomMapDocument map, CustomMapNode node, NodeShape shape)
    {
        var visual = Visuals.Nodes.GetValueOrDefault(node.Id) ?? new CustomMapNodeVisual(node.BackgroundColour, node.BorderColour, node.TextColour);

        // Disabled, ignored or unknown has a dashed outline, so it reads
        // without the grey (#783, like the Network map's #675 cues), and is
        // muted so the least important node doesn't draw the eye first. It
        // keeps its fill, so its label stays readable on any background.
        var dashed = visual.Status == CustomMapNodeStatus.Unknown;
        using var muted = dashed ? context.PushOpacity(0.55) : default(DrawingContext.PushedState?);
        IBrush? fill = _status.Colour(visual.Change, BrushFor(visual.Change?.From.Background ?? visual.Background), BrushFor(visual.Background));
        var border = _status.Colour(visual.Change, BrushFor(visual.Change?.From.Border ?? visual.Border), BrushFor(visual.Border));
        var pen = dashed
            ? new Pen(border, Math.Max(1.5, node.BorderWidth), new DashStyle([3.0, 2.0], 0))
            : node.BorderWidth > 0 || visual.Status != CustomMapNodeStatus.None
                ? new Pen(border, Math.Max(node.BorderWidth, visual.Status == CustomMapNodeStatus.None ? 0 : 1.5))
                : null;
        var centre = new Point(node.X, node.Y) + _jiggle.Offset(node);
        var stretch = _jiggle.Stretch(node, centre, _scale);
        var swell = _status.Scale(visual.Change, visual.Status == CustomMapNodeStatus.Down, Math.Max(shape.Body.Width, shape.Body.Height));
        using var swollen = swell > 1
            ? context.PushTransform(Matrix.CreateTranslation(-centre.X, -centre.Y) * Matrix.CreateScale(swell, swell) * Matrix.CreateTranslation(centre.X, centre.Y))
            : default(DrawingContext.PushedState?);
        DrawingContext.PushedState? stretched = stretch is { } matrix ? context.PushTransform(matrix) : null;

        var body = new Rect(centre.X - (shape.Body.Width / 2), centre.Y - (shape.Body.Height / 2), shape.Body.Width, shape.Body.Height);
        var r = Math.Min(body.Width, body.Height) / 2;

        switch (node.Style)
        {
            case CustomMapNodeStyles.Text:
                break;
            case CustomMapNodeStyles.Box:
                context.DrawRectangle(fill, pen, body, 4, 4);
                break;
            case CustomMapNodeStyles.Ellipse:
            case CustomMapNodeStyles.Circle:
            case CustomMapNodeStyles.Dot:
                context.DrawEllipse(fill, pen, centre, body.Width / 2, body.Height / 2);
                break;
            case CustomMapNodeStyles.Database:
                DrawDatabase(context, fill, pen, body);
                break;
            case CustomMapNodeStyles.Square:
                context.DrawRectangle(fill, pen, body);
                break;
            case CustomMapNodeStyles.Diamond:
                context.DrawGeometry(fill, pen, Polygon(centre, r, 4, -90));
                break;
            case CustomMapNodeStyles.Triangle:
                context.DrawGeometry(fill, pen, Polygon(centre, r, 3, -90));
                break;
            case CustomMapNodeStyles.TriangleInverted:
                context.DrawGeometry(fill, pen, Polygon(centre, r, 3, 90));
                break;
            case CustomMapNodeStyles.Hexagon:
                context.DrawGeometry(fill, pen, Polygon(centre, r, 6, 0));
                break;
            case CustomMapNodeStyles.Star:
                context.DrawGeometry(fill, pen, Star(centre, r));
                break;
            case CustomMapNodeStyles.Image when ImageFor(map, node.ImageId) is { } image:
                context.DrawImage(image, Fit(image, body));
                break;
            case CustomMapNodeStyles.ImageCircle when ImageFor(map, node.ImageId) is { } image:
                // Cropped to a circle - vis.js's circularImage fills it, so the image covers rather than fits.
                var circle = new Rect(centre.X - r, centre.Y - r, r * 2, r * 2);
                using (context.PushGeometryClip(new EllipseGeometry(circle)))
                {
                    context.DrawImage(image, Cover(image, circle));
                }

                context.DrawEllipse(null, pen, centre, r, r);
                break;
            case CustomMapNodeStyles.Icon:
            case CustomMapNodeStyles.DeviceImage:
            case CustomMapNodeStyles.DeviceImageCircle:
            case CustomMapNodeStyles.Image:
            case CustomMapNodeStyles.ImageCircle:
                if (node.Style is CustomMapNodeStyles.DeviceImageCircle or CustomMapNodeStyles.ImageCircle)
                {
                    context.DrawEllipse(fill, pen, centre, r, r);
                }
                else
                {
                    context.DrawRectangle(fill, pen, body, 6, 6);
                }

                // The app has no copy of LibreNMS's per-OS images, so a device image is the general device symbol.
                // Muted grey on muted grey disappears in the dark theme, so an unknown one takes the darker text colour.
                CustomMapSymbols.Draw(context, SymbolFor(node.Style == CustomMapNodeStyles.Icon ? node.Icon : null, dashed ? visual.Text : visual.Border),
                    new Rect(centre.X - (r * 0.65), centre.Y - (r * 0.65), r * 1.3, r * 1.3));
                break;
        }

        DrawStatusBadge(context, visual, body);

        // Below about 8 px on screen a label is a smudge, so a small tile shows the shapes alone.
        if (shape.Label is { } label && node.TextSize * _scale >= MinReadableText)
        {
            var origin = shape.LabelInside
                ? new Point(centre.X - (label.Width / 2), centre.Y - (label.Height / 2))
                : new Point(centre.X - (label.Width / 2), body.Bottom + 3);
            context.DrawText(label, origin);

            if (!shape.LabelInside)
            {
                body = body.Union(new Rect(origin, new Size(label.Width, label.Height)));
            }
        }

        _nodeBounds[node.Id] = body;

        if (IsSelected(node.Id))
        {
            var ring = new Pen(Resource("AccentBrush", Brushes.DodgerBlue), 2.5 / _scale);
            context.DrawRectangle(null, ring, body.Inflate(5), 6, 6);
        }

        stretched?.Dispose();
    }

    /// <summary>
    /// A small mark on the node's top-right corner so status never relies on
    /// colour alone (#783): a cross for down, bars for maintenance (alerts
    /// paused) and "!" for a recent reboot. Up needs no mark, and unknown is
    /// already dashed.
    /// </summary>
    private void DrawStatusBadge(DrawingContext context, CustomMapNodeVisual visual, Rect body)
    {
        if (visual.Status is not (CustomMapNodeStatus.Down or CustomMapNodeStatus.Maintenance or CustomMapNodeStatus.Warning))
        {
            return;
        }

        // Never smaller than 5 px on screen: on a small tile it's the only cue besides colour.
        var radius = Math.Max(Math.Clamp(Math.Min(body.Width, body.Height) / 4, 5, 9), 5 / _scale);
        var centre = new Point(body.Right, body.Top);
        context.DrawEllipse(BrushFor(visual.Border), new Pen(Brushes.White, 1.5), centre, radius, radius);

        var mark = new Pen(Brushes.White, Math.Max(1.2, radius * 0.24), lineCap: PenLineCap.Round);
        var arm = radius * 0.42;
        switch (visual.Status)
        {
            case CustomMapNodeStatus.Down:
                context.DrawLine(mark, new Point(centre.X - arm, centre.Y - arm), new Point(centre.X + arm, centre.Y + arm));
                context.DrawLine(mark, new Point(centre.X + arm, centre.Y - arm), new Point(centre.X - arm, centre.Y + arm));
                break;
            case CustomMapNodeStatus.Maintenance:
                context.DrawLine(mark, new Point(centre.X - (arm * 0.5), centre.Y - arm), new Point(centre.X - (arm * 0.5), centre.Y + arm));
                context.DrawLine(mark, new Point(centre.X + (arm * 0.5), centre.Y - arm), new Point(centre.X + (arm * 0.5), centre.Y + arm));
                break;
            case CustomMapNodeStatus.Warning:
                context.DrawLine(mark, new Point(centre.X, centre.Y - arm), new Point(centre.X, centre.Y + (arm * 0.25)));
                context.DrawEllipse(Brushes.White, null, new Point(centre.X, centre.Y + arm), mark.Thickness * 0.6, mark.Thickness * 0.6);
                break;
        }
    }

    private bool IsSelected(string nodeId) => nodeId == SelectedNodeId || SelectedNodeIds?.Contains(nodeId) == true;

    private static Rect Cover(Bitmap image, Rect box)
    {
        var ratio = Math.Max(box.Width / image.Size.Width, box.Height / image.Size.Height);
        var size = new Size(image.Size.Width * ratio, image.Size.Height * ratio);
        return new Rect(box.X + ((box.Width - size.Width) / 2), box.Y + ((box.Height - size.Height) / 2), size.Width, size.Height);
    }

    private static void DrawDatabase(DrawingContext context, IBrush? fill, IPen? pen, Rect body)
    {
        const double cap = 6;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(body.Left, body.Top + cap), isFilled: true);
            g.ArcTo(new Point(body.Right, body.Top + cap), new Size(body.Width / 2, cap), 0, false, SweepDirection.Clockwise);
            g.LineTo(new Point(body.Right, body.Bottom - cap));
            g.ArcTo(new Point(body.Left, body.Bottom - cap), new Size(body.Width / 2, cap), 0, false, SweepDirection.Clockwise);
            g.EndFigure(isClosed: true);
        }

        context.DrawGeometry(fill, pen, geometry);
        context.DrawEllipse(fill, pen, new Point(body.X + (body.Width / 2), body.Top + cap), body.Width / 2, cap);
    }

    private static Geometry Polygon(Point centre, double radius, int sides, double startDegrees) =>
        Closed(Enumerable.Range(0, sides)
            .Select(i => (startDegrees + (360.0 / sides * i)) * Math.PI / 180)
            .Select(a => new Point(centre.X + (radius * Math.Cos(a)), centre.Y + (radius * Math.Sin(a))))
            .ToList());

    private static Geometry Star(Point centre, double radius) =>
        Closed(Enumerable.Range(0, 10)
            .Select(i => (Angle: (-90 + (36.0 * i)) * Math.PI / 180, R: i % 2 == 0 ? radius : radius * 0.45))
            .Select(p => new Point(centre.X + (p.R * Math.Cos(p.Angle)), centre.Y + (p.R * Math.Sin(p.Angle))))
            .ToList());

    private static Geometry Closed(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], isFilled: true);
            foreach (var point in points.Skip(1))
            {
                g.LineTo(point);
            }

            g.EndFigure(isClosed: true);
        }

        return geometry;
    }

    private static Rect Fit(Bitmap image, Rect box)
    {
        var ratio = Math.Min(box.Width / image.Size.Width, box.Height / image.Size.Height);
        var size = new Size(image.Size.Width * ratio, image.Size.Height * ratio);
        return new Rect(box.X + ((box.Width - size.Width) / 2), box.Y + ((box.Height - size.Height) / 2), size.Width, size.Height);
    }

    /// <summary>
    /// A link as LibreNMS draws it: two halves with a little gap between them
    /// (the map's edge separation), each coloured by one direction's traffic,
    /// with its own label. They run through any bends (#757) and meet at the
    /// midpoint, or halfway along a link with bends. Arrows point in to where
    /// they meet, out to the ends, or are left off.
    /// </summary>
    private void DrawEdge(DrawingContext context, CustomMapDocument map, CustomMapEdge edge, (CustomMapNode Node, NodeShape Shape) end1, (CustomMapNode Node, NodeShape Shape) end2)
    {
        var visual = Visuals.Edges.GetValueOrDefault(edge.Id) ?? new CustomMapEdgeVisual("#7D8590", "#7D8590", 1.5, 1.5, edge.Label, string.Empty);
        var (a, b) = (end1.Node, end2.Node);

        // While either end is still jiggling (#207) the bends lag further
        // than the ends, so the link bows like a rubber band.
        var offsetA = _jiggle.Offset(a);
        var offsetB = _jiggle.Offset(b);
        var route = CustomMapRoutes.Build(edge, new(a.X + offsetA.X, a.Y + offsetA.Y), new(b.X + offsetB.X, b.Y + offsetB.Y), Spot((offsetA + offsetB) * 0.85));

        // Each end stops at its node's edge rather than its centre (#784), so
        // an arrowhead pointing out to the node isn't hidden behind it.
        var from = FromNodeEdge(route.FromNode1, a, end1.Shape);
        var to = FromNodeEdge(route.FromNode2, b, end2.Shape);
        var selected = edge.Id == SelectedEdgeId;

        if (selected)
        {
            var glow = new Pen(Resource("AccentBrush", Brushes.DodgerBlue), Math.Max(visual.WidthFrom, visual.WidthTo) + (6 / _scale), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            using (context.PushOpacity(0.45))
            {
                context.DrawGeometry(null, glow, Line([.. from, .. Enumerable.Reverse(to).Skip(1)]));
            }
        }

        var arrows = map.ArrowsOf(edge);
        DrawHalf(context, map, edge, arrows, from, visual.ColourFrom, visual.WidthFrom, visual.LabelFrom);
        DrawHalf(context, map, edge, arrows, to, visual.ColourTo, visual.WidthTo, visual.LabelTo);

        if (IsEditing)
        {
            DrawHandles(context, map, edge, selected);
        }
    }

    /// <summary>
    /// The round handles that shape a link. One with only a midpoint always
    /// shows it; bends show once their link is selected, with a smaller, faint
    /// one between each pair to pull a new bend from, so a dense map isn't
    /// covered in them.
    /// </summary>
    private void DrawHandles(DrawingContext context, CustomMapDocument map, CustomMapEdge edge, bool selected)
    {
        var accent = Resource("AccentBrush", Brushes.DodgerBlue);
        var surface = Resource("SurfaceBrush", Brushes.Black);
        if (edge.Waypoints.Count == 0)
        {
            context.DrawEllipse(surface, new Pen(accent, 1.5 / _scale), new Point(edge.MidX, edge.MidY), 5 / _scale, 5 / _scale);
            return;
        }

        if (!selected)
        {
            return;
        }

        using (context.PushOpacity(0.7))
        {
            foreach (var spot in CustomMapRoutes.NewBendSpots(map, edge))
            {
                context.DrawEllipse(surface, new Pen(accent, 1 / _scale), new Point(spot.X, spot.Y), 3.5 / _scale, 3.5 / _scale);
            }
        }

        for (var i = 0; i < edge.Waypoints.Count; i++)
        {
            // The one the keys act on is filled and larger, so it doesn't rely on colour.
            var picked = i == SelectedBend;
            var radius = (picked ? 7 : 5) / _scale;
            context.DrawEllipse(picked ? accent : surface, new Pen(picked ? surface : accent, 1.5 / _scale), new Point(edge.Waypoints[i].X, edge.Waypoints[i].Y), radius, radius);
        }
    }

    private static MapSpot Spot(Vector vector) => new(vector.X, vector.Y);

    /// <summary>One half of a route as points to draw, starting at the edge of its node.</summary>
    private static List<Point> FromNodeEdge(IReadOnlyList<MapSpot> half, CustomMapNode node, NodeShape shape)
    {
        var points = half.Select(p => new Point(p.X, p.Y)).ToList();

        // A bend dropped on the node itself: the line shows from where it finally leaves, or an
        // arrow pointing out to the node would be hidden behind it.
        var centre = points[0]; // as drawn, which trails the node itself while it wobbles
        var hidden = false;
        while (points.Count > 2 && IsOnNode(points[1], centre, node, shape))
        {
            points.RemoveAt(0);
            hidden = true;
        }

        if (hidden && !IsOnNode(points[1], centre, node, shape))
        {
            points[0] = WhereItLeaves(points[0], points[1], centre, node, shape);
        }
        else if (points.Count > 1)
        {
            points[0] = ClipToNode(points[0], points[1], node, shape);
        }

        return points;
    }

    private static Geometry Line(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        g.BeginFigure(points[0], isFilled: false);
        foreach (var point in points.Skip(1))
        {
            g.LineTo(point);
        }

        g.EndFigure(isClosed: false);
        return geometry;
    }

    private void DrawHalf(DrawingContext context, CustomMapDocument map, CustomMapEdge edge, CustomMapArrows arrows, List<Point> points, string colour, double width, string label)
    {
        // A midpoint dropped on a node, or two bends in one place, leaves nothing to draw between them.
        for (var i = points.Count - 1; i > 0; i--)
        {
            if (Point.Distance(points[i], points[i - 1]) < 1)
            {
                points.RemoveAt(i == points.Count - 1 ? i - 1 : i);
            }
        }

        if (points.Count < 2)
        {
            return;
        }

        Vector last = points[^1] - points[^2];
        var towardsMeeting = last.Normalize();
        points[^1] -= towardsMeeting * Math.Min(map.EdgeSeparation / 2.0, last.Length / 2);

        var brush = BrushFor(colour);
        var pen = new Pen(brush, Math.Max(0.5, width), edge.LineStyle switch
        {
            CustomMapLineStyle.Dashed => new DashStyle([4.0, 3.0], 0),
            CustomMapLineStyle.Dotted => new DashStyle([1.0, 2.0], 0),
            _ => null,
        }, lineJoin: PenLineJoin.Round);
        context.DrawGeometry(null, pen, Line(points));

        if (arrows == CustomMapArrows.Inwards)
        {
            DrawArrow(context, brush, points[^1], towardsMeeting, Math.Max(6, width * 3));
        }
        else if (arrows == CustomMapArrows.Outwards)
        {
            Vector first = points[1] - points[0];
            var direction = first.Normalize();
            DrawArrow(context, brush, points[0] + (direction * Math.Min(18, first.Length / 3)), -direction, Math.Max(6, width * 3));
        }

        if (!string.IsNullOrWhiteSpace(label) && edge.TextSize * _scale >= MinReadableText)
        {
            var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFor(edge.TextFace)),
                Math.Max(1, edge.TextSize), BrushFor(edge.TextColour));
            var (spot, runs) = CustomMapRoutes.LabelSpot(points.Select(p => new MapSpot(p.X, p.Y)).ToList());
            var at = new Point(spot.X, spot.Y);

            // Along the line (#166): turned to the link, kept the right way
            // up, then lifted above it, left on it or dropped below it.
            DrawingContext.PushedState? turned = null;
            var shift = 0.0;
            if (edge.TextAlign != CustomMapTextAlign.Horizontal)
            {
                var degrees = Math.Atan2(runs.Y, runs.X) * 180 / Math.PI;
                if (degrees > 90) degrees -= 180;
                if (degrees < -90) degrees += 180;
                turned = context.PushTransform(Matrix.CreateTranslation(-at.X, -at.Y) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(at.X, at.Y));
                shift = edge.TextAlign switch
                {
                    CustomMapTextAlign.Top => -((text.Height / 2) + (width / 2) + 2),
                    CustomMapTextAlign.Bottom => (text.Height / 2) + (width / 2) + 2,
                    _ => 0,
                };
            }

            var plate = new Rect(at.X - (text.Width / 2) - 3, at.Y + shift - (text.Height / 2) - 1, text.Width + 6, text.Height + 2);

            // The plate keeps a label readable over any line or background colour,
            // with the label's own text colour, in either app theme (#783).
            using (context.PushOpacity(0.85))
            {
                context.DrawRectangle(Brushes.White, null, plate, 3, 3);
            }

            context.DrawText(text, new Point(plate.X + 3, plate.Y + 1));
            turned?.Dispose();
        }
    }

    /// <summary>
    /// Where the line from <paramref name="centre"/> towards <paramref name="toward"/>
    /// leaves the node's body: its circle for round shapes, its box otherwise.
    /// A label below the shape isn't part of it, so links meet the shape itself.
    /// </summary>
    private static Point ClipToNode(Point centre, Point toward, CustomMapNode node, NodeShape shape)
    {
        Vector direction = toward - centre;
        var length = direction.Length;
        if (length < 1 || node.Style == CustomMapNodeStyles.Text)
        {
            return centre;
        }

        direction /= length;
        var halfW = shape.Body.Width / 2;
        var halfH = shape.Body.Height / 2;
        double reach;
        if (IsRound(node))
        {
            // An ellipse's radius in this direction.
            reach = 1 / Math.Sqrt(Math.Pow(direction.X / halfW, 2) + Math.Pow(direction.Y / halfH, 2));
        }
        else
        {
            var tx = Math.Abs(direction.X) < 1e-9 ? double.MaxValue : halfW / Math.Abs(direction.X);
            var ty = Math.Abs(direction.Y) < 1e-9 ? double.MaxValue : halfH / Math.Abs(direction.Y);
            reach = Math.Min(tx, ty);
        }

        // Never past the midpoint, however big the node.
        return centre + (direction * Math.Min(reach, length - 1));
    }

    /// <summary>Whether a point is on the node's body - by its circle or its box, as <see cref="ClipToNode"/> has it.</summary>
    private static bool IsOnNode(Point point, Point centre, CustomMapNode node, NodeShape shape)
    {
        if (node.Style == CustomMapNodeStyles.Text)
        {
            return false;
        }

        var x = Math.Abs(point.X - centre.X) / (shape.Body.Width / 2);
        var y = Math.Abs(point.Y - centre.Y) / (shape.Body.Height / 2);
        return IsRound(node) ? (x * x) + (y * y) < 1 : x < 1 && y < 1;
    }

    private static bool IsRound(CustomMapNode node) => node.Style is CustomMapNodeStyles.Circle or CustomMapNodeStyles.Dot or CustomMapNodeStyles.Ellipse
        or CustomMapNodeStyles.DeviceImageCircle or CustomMapNodeStyles.ImageCircle;

    /// <summary>Where a line from a point on the node to one off it crosses the edge, to well under a pixel.</summary>
    private static Point WhereItLeaves(Point on, Point off, Point centre, CustomMapNode node, NodeShape shape)
    {
        for (var i = 0; i < 16; i++)
        {
            var middle = (on + off) / 2;
            if (IsOnNode(middle, centre, node, shape))
            {
                on = middle;
            }
            else
            {
                off = middle;
            }
        }

        return off;
    }

    private static void DrawArrow(DrawingContext context, IBrush brush, Point tip, Vector direction, double size)
    {
        var normal = new Vector(-direction.Y, direction.X);
        var back = tip - (direction * size);
        context.DrawGeometry(brush, null, Closed([tip, back + (normal * size * 0.5), back - (normal * size * 0.5)]));
    }

    /// <summary>
    /// The link-utilisation key: what a link's colour means, as a small
    /// themed card at a fixed size on screen, anchored where the map puts
    /// its legend (LibreNMS's legend_x/y) and kept inside the view. It's only
    /// drawn when a link has a port to colour, or while editing, so it can be
    /// placed. Fixed legend colours show as steps; the default as a gradient.
    /// </summary>
    private void DrawLegend(DrawingContext context, CustomMapDocument map)
    {
        const double padding = 10, barWidth = 200, barHeight = 8, fontSize = 12;
        var legend = map.Legend;
        var secondary = Resource("TextSecondaryBrush", Brushes.Gray);
        var typeface = new Typeface(FontFor(string.Empty));
        FormattedText Text(string text, IBrush brush, FontWeight weight = FontWeight.Normal) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(typeface.FontFamily, FontStyle.Normal, weight), fontSize, brush);

        var title = Text("Link use, % of speed", Resource("TextPrimaryBrush", Brushes.White), FontWeight.SemiBold);
        var unknown = legend.HideInvalid ? null : Text("No data", secondary);
        var rows = LinkUtilisation.LegendRows(legend).Where(r => r.Label != "Unknown").ToList();
        var top = legend.HideOverspeed ? 100 : 150;

        // An imported map can have only Unknown or Down colours, which leaves no steps to show.
        var stepped = legend.Colours is { Count: > 0 } && rows.Count > 0;
        var ticks = stepped
            ? new[] { rows.First().Label.Trim(), rows.Last().Label.Trim() }
            : (legend.HideOverspeed ? new[] { "0%", "50%", "100%" } : new[] { "0%", "50%", "100%", "150%" });
        var tickTexts = ticks.Select(t => Text(t, secondary)).ToList();

        var unknownRow = unknown is null ? 0 : unknown.Height + 4;
        var size = new Size(barWidth + (padding * 2), padding + title.Height + 6 + barHeight + 4 + tickTexts[0].Height + unknownRow + padding);
        var anchor = new Point((legend.X * _scale) + _offset.X, (legend.Y * _scale) + _offset.Y);
        var origin = new Point(
            Math.Clamp(anchor.X, 4, Math.Max(4, Bounds.Width - size.Width - 4)),
            Math.Clamp(anchor.Y, 4, Math.Max(4, Bounds.Height - size.Height - 4)));
        var card = new Rect(origin, size);

        using (context.PushOpacity(0.94))
        {
            context.DrawRectangle(Resource("SurfaceBrush", Brushes.Black), new Pen(Resource("BorderBrush", Brushes.Gray), 1), card, 6, 6);
        }

        var x = card.X + padding;
        var y = card.Y + padding;
        context.DrawText(title, new Point(x, y));

        y += title.Height + 6;
        var bar = new Rect(x, y, barWidth, barHeight);
        if (stepped)
        {
            var step = barWidth / rows.Count;
            for (var i = 0; i < rows.Count; i++)
            {
                context.DrawRectangle(BrushFor(rows[i].Colour), null, new Rect(bar.X + (step * i), bar.Y, step, barHeight));
            }
        }
        else
        {
            var gradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            };
            for (var percent = 0; percent <= top; percent += 10)
            {
                gradient.GradientStops.Add(new GradientStop(Color.Parse(LinkUtilisation.GradientColour(percent)), percent / (double)top));
            }

            context.DrawRectangle(gradient, null, bar, barHeight / 2, barHeight / 2);
        }

        y += barHeight + 4;
        for (var i = 0; i < tickTexts.Count; i++)
        {
            var at = bar.X + (barWidth * i / Math.Max(1, tickTexts.Count - 1));
            var left = Math.Clamp(at - (tickTexts[i].Width / 2), bar.X, bar.Right - tickTexts[i].Width);
            context.DrawText(tickTexts[i], new Point(left, y));
        }

        if (unknown is not null)
        {
            // "No data" under the scale, with a short line in the colour such a link takes.
            y += tickTexts[0].Height + 4;
            var unknownColour = legend.Colours?.GetValueOrDefault("-1") ?? LinkUtilisation.UnknownColour;
            var mid = y + (unknown.Height / 2);
            context.DrawLine(new Pen(BrushFor(unknownColour), 3) { LineCap = PenLineCap.Round }, new Point(x + 1, mid), new Point(x + 17, mid));
            context.DrawLine(new Pen(secondary, 1), new Point(x + 1, mid + 2.5), new Point(x + 17, mid + 2.5));
            context.DrawText(unknown, new Point(x + 24, y));
        }

        // Back in map coordinates, so the editor can still drag it.
        _legendBounds = new Rect(ToMap(card.TopLeft), ToMap(card.BottomRight));
    }

    // --------------------------------------------------------------- helpers

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private FontFamily MonoFont => this.TryFindResource("MonoFont", ActualThemeVariant, out var font) && font is FontFamily family ? family : new FontFamily("Consolas");

    /// <summary>A node or link's own font, or the app's body font when it has none.</summary>
    private FontFamily FontFor(string face) =>
        !string.IsNullOrWhiteSpace(face) ? new FontFamily(face)
        : this.TryFindResource("BodyFont", ActualThemeVariant, out var font) && font is FontFamily family ? family
        : FontFamily.Default;

    /// <summary>A brush for a "#RRGGBB" (or named) colour, cached - maps reuse a handful of colours many times.</summary>
    private IBrush BrushFor(string? colour)
    {
        var key = string.IsNullOrWhiteSpace(colour) ? "#000000" : colour;
        if (!_brushes.TryGetValue(key, out var brush))
        {
            brush = Color.TryParse(key, out var parsed) ? new ImmutableSolidColorBrush(parsed) : Brushes.Gray;
            _brushes[key] = brush;
        }

        return brush;
    }

    /// <summary>A node's symbol in one colour (#785), kept - a map draws the same few many times.</summary>
    private IImage SymbolFor(string? icon, string colour)
    {
        var key = (CustomMapIcons.Resolve(icon), colour);
        if (!_symbols.TryGetValue(key, out var symbol))
        {
            symbol = CustomMapSymbols.Create(icon, BrushFor(colour));
            _symbols[key] = symbol;
        }

        return symbol;
    }

    /// <summary>Decodes (once) an image embedded in the map.</summary>
    private Bitmap? ImageFor(CustomMapDocument map, string? id)
    {
        if (id is null || !map.Images.TryGetValue(id, out var embedded))
        {
            return null;
        }

        if (_images.TryGetValue(id, out var cached))
        {
            return cached;
        }

        Bitmap? image = null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(embedded.Data));
            image = new Bitmap(stream);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException or ArgumentException or InvalidOperationException)
        {
            // A broken embedded image just isn't drawn.
        }

        _images[id] = image;
        return image;
    }

    /// <summary>The nodes linked to <paramref name="node"/>, which wobble a little in sympathy when it's dragged.</summary>
    private static IEnumerable<CustomMapNode> LinkedTo(CustomMapDocument map, CustomMapNode node)
    {
        var ids = map.Edges
            .Where(e => e.Node1Id == node.Id || e.Node2Id == node.Id)
            .Select(e => e.Node1Id == node.Id ? e.Node2Id : e.Node1Id)
            .ToHashSet();
        return map.Nodes.Where(n => ids.Contains(n.Id));
    }

    private Point ToMap(Point screen) => new((screen.X - _offset.X) / _scale, (screen.Y - _offset.Y) / _scale);

    private CustomMapNode? HitNode(Point map)
    {
        if (Map is null)
        {
            return null;
        }

        // Topmost (last drawn) first.
        for (var i = Map.Nodes.Count - 1; i >= 0; i--)
        {
            var node = Map.Nodes[i];
            if (_nodeBounds.TryGetValue(node.Id, out var bounds) && bounds.Inflate(3 / _scale).Contains(map))
            {
                return node;
            }
        }

        return null;
    }

    private CustomMapEdge? HitMidpoint(Point map) =>
        Map?.Edges.FirstOrDefault(e => e.Waypoints.Count == 0 && Point.Distance(new Point(e.MidX, e.MidY), map) <= 8 / _scale);

    /// <summary>The selected link's bend at this place (#757), or where a new one can be pulled out: its index, and whether it's new.</summary>
    private (CustomMapEdge Edge, int Bend, bool IsNew)? HitBend(Point map)
    {
        if (Map is null || SelectedEdgeId is null || Map.Edges.FirstOrDefault(e => e.Id == SelectedEdgeId) is not { Waypoints.Count: > 0 } edge)
        {
            return null;
        }

        var reach = 8 / _scale;
        for (var i = 0; i < edge.Waypoints.Count; i++)
        {
            if (Point.Distance(new Point(edge.Waypoints[i].X, edge.Waypoints[i].Y), map) <= reach)
            {
                return (edge, i, false);
            }
        }

        var spots = CustomMapRoutes.NewBendSpots(Map, edge);
        for (var i = 0; i < spots.Count; i++)
        {
            if (Point.Distance(new Point(spots[i].X, spots[i].Y), map) <= reach)
            {
                return (edge, i, true);
            }
        }

        return null;
    }

    private CustomMapEdge? HitEdge(Point map)
    {
        if (Map is null)
        {
            return null;
        }

        var nodes = Map.Nodes.ToDictionary(n => n.Id);
        var reach = 6 / _scale;

        return Map.Edges.FirstOrDefault(e =>
            nodes.TryGetValue(e.Node1Id, out var a) && nodes.TryGetValue(e.Node2Id, out var b)
            && CustomMapRoutes.Build(e, new(a.X, a.Y), new(b.X, b.Y)) is var route
            && (IsOn(route.FromNode1) || IsOn(route.FromNode2)));

        bool IsOn(IReadOnlyList<MapSpot> half) => half.Zip(half.Skip(1))
            .Any(leg => DistanceToSegment(map, new Point(leg.First.X, leg.First.Y), new Point(leg.Second.X, leg.Second.Y)) <= reach);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        var lengthSq = ab.SquaredLength;
        if (lengthSq < 1e-9)
        {
            return Point.Distance(p, a);
        }

        var t = Math.Clamp(Vector.Dot(p - a, ab) / lengthSq, 0, 1);
        return Point.Distance(p, a + (ab * t));
    }

    // ------------------------------------------------------------------- pointer

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            Focus();
            CloseHover();
            _hovered = default;
            var at = ToMap(e.GetPosition(this));
            var hitNode = HitNode(at);
            MenuRequested?.Invoke(this, new CustomMapHit(hitNode?.Id, hitNode is null ? HitEdge(at)?.Id : null));
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        CloseHover();
        _hovered = default;

        var screen = e.GetPosition(this);
        var map = ToMap(screen);
        _pressScreen = screen;
        _lastScreen = screen;
        _moved = false;
        _drag = DragKind.Pan;

        _clickOnRelease = null;

        var node = HitNode(map);
        var bend = IsEditing ? HitBend(map) : null;

        if (e.ClickCount == 2)
        {
            _drag = DragKind.None;
            e.Handled = true;
            if (bend is { IsNew: false } removed)
            {
                BendRemoved?.Invoke(this, (removed.Edge.Id, removed.Bend));
            }
            else if (node is not null)
            {
                NodeActivated?.Invoke(this, node.Id);
            }
            else if (!IsEditing && HitEdge(map) is { } activated)
            {
                EdgeActivated?.Invoke(this, activated.Id);
            }
            else if (!IsEditing)
            {
                // Double-click the background to see the whole map (#784).
                FitToView();
            }

            return;
        }

        if (IsEditing)
        {
            if (bend is { } picked)
            {
                // A new bend only joins the link once it's pulled, so a click leaves the line as it was.
                _drag = picked.IsNew ? DragKind.NewBend : DragKind.Bend;
                _dragEdge = picked.Edge;
                _dragBend = picked.Bend;
                BendClicked?.Invoke(this, (picked.Edge.Id, picked.IsNew ? -1 : picked.Bend));
            }
            else if (HitMidpoint(map) is { } midEdge)
            {
                _drag = DragKind.Midpoint;
                _dragEdge = midEdge;
                EdgeClicked?.Invoke(this, midEdge.Id);
            }
            else if (node is not null && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                _drag = DragKind.None;
                NodeToggled?.Invoke(this, node.Id);
            }
            else if (node is not null)
            {
                _drag = DragKind.Node;
                _dragNode = node;
                _grabOffset = new Point(node.X, node.Y) - map;
                if (SelectedNodeIds is { Count: > 1 } several && several.Contains(node.Id))
                {
                    _clickOnRelease = node.Id;
                }
                else
                {
                    NodeClicked?.Invoke(this, node.Id);
                }
            }
            else if (_legendBounds is { } legend && legend.Contains(map))
            {
                _drag = DragKind.Legend;
                // From where the key is drawn, which is kept inside the view, not its stored corner.
                _grabOffset = legend.TopLeft - map;
            }
            else if (HitEdge(map) is { } edge)
            {
                _drag = DragKind.None;
                EdgeClicked?.Invoke(this, edge.Id);
            }
        }
        else if (node is not null)
        {
            _drag = DragKind.None;
            NodeClicked?.Invoke(this, node.Id);
        }
        else if (HitEdge(map) is { PortId: not null } viewed)
        {
            // Viewing: a port-linked link opens in the details panel (#784).
            _drag = DragKind.None;
            EdgeClicked?.Invoke(this, viewed.Id);
        }

        if (_drag != DragKind.None)
        {
            e.Pointer.Capture(this);
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var screen = e.GetPosition(this);

        if (_drag == DragKind.None || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var at = ToMap(screen);
            var overNode = Map is null ? null : HitNode(at);
            var overEdge = Map is null || overNode is not null || IsEditing ? null : HitEdge(at);
            var overSomething = overNode is not null || overEdge?.PortId is not null || (IsEditing && Map is not null && (HitMidpoint(at) is not null || HitBend(at) is not null));
            Cursor = overSomething ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            Hover(IsEditing ? default : new CustomMapHit(overNode?.Id, overEdge?.Id));
            return;
        }

        if (!_moved && Point.Distance(screen, _pressScreen) < DragThreshold)
        {
            return;
        }

        _moved = true;
        var map = ToMap(screen);

        switch (_drag)
        {
            case DragKind.Pan:
                _offset += screen - _lastScreen;
                break;

            case DragKind.Node when _dragNode is not null && Map is not null:
                var target = map + _grabOffset;
                var (x, y) = SnapToGrid(Map, target.X, target.Y);
                var delta = new Vector(x - _dragNode.X, y - _dragNode.Y);

                // Dragging one of several selected nodes takes them all, keeping their arrangement (#786).
                IReadOnlySet<string> moving = SelectedNodeIds is { Count: > 1 } together && together.Contains(_dragNode.Id)
                    ? together
                    : new HashSet<string> { _dragNode.Id };
                CustomMapRoutes.MoveNodes(Map, moving, delta.X, delta.Y);
                _jiggle.Moved(_dragNode, delta, LinkedTo(Map, _dragNode).Where(n => !moving.Contains(n.Id)));
                break;

            case DragKind.NewBend when _dragEdge is not null && Map is not null:
                _dragEdge.Waypoints.Insert(_dragBend, BendAt(Map, map));
                _drag = DragKind.Bend;
                BendClicked?.Invoke(this, (_dragEdge.Id, _dragBend));
                break;

            case DragKind.Bend when _dragEdge is not null && Map is not null && _dragBend < _dragEdge.Waypoints.Count:
                _dragEdge.Waypoints[_dragBend] = BendAt(Map, map);
                break;

            case DragKind.Midpoint when _dragEdge is not null:
                _dragEdge.MidX = map.X;
                _dragEdge.MidY = map.Y;
                break;

            case DragKind.Legend when Map is not null:
                var legend = map + _grabOffset;
                Map.Legend.X = Math.Max(0, (int)legend.X);
                Map.Legend.Y = Math.Max(0, (int)legend.Y);
                break;
        }

        _lastScreen = screen;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (_drag == DragKind.Pan && !_moved)
        {
            BackgroundClicked?.Invoke(this, ToMap(e.GetPosition(this)));
        }
        else if (_moved && IsDragging)
        {
            Moved?.Invoke(this, EventArgs.Empty);
        }
        else if (_clickOnRelease is { } clicked)
        {
            NodeClicked?.Invoke(this, clicked);
        }

        _clickOnRelease = null;

        _drag = DragKind.None;
        _dragNode = null;
        _dragEdge = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        CloseHover();
        _hovered = default;
        ZoomAbout(e.GetPosition(this), _scale * Math.Pow(1.15, e.Delta.Y));
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        CloseHover();
        _hovered = default;
    }

    /// <summary>
    /// Viewer keys (#784): + and - zoom, F or 0 fits the map, 1 shows it at
    /// actual size, and the Menu key or Shift+F10 opens the selected node's
    /// menu. Tab, Enter, arrows and Esc are left to the host.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomBy(1.25);
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomBy(0.8);
                break;
            case Key.F or Key.D0 or Key.NumPad0 when e.KeyModifiers == KeyModifiers.None:
                FitToView();
                break;
            case Key.D1 or Key.NumPad1 when e.KeyModifiers == KeyModifiers.None:
                ActualSize();
                break;
            case Key.Apps:
            case Key.F10 when e.KeyModifiers == KeyModifiers.Shift:
                MenuRequested?.Invoke(this, new CustomMapHit(SelectedNodeId, SelectedNodeId is null ? SelectedEdgeId : null));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private CustomMapHit _hovered;

    /// <summary>Shows the tooltip for what the pointer rests on, as a short title and detail line (#784).</summary>
    private void Hover(CustomMapHit hit)
    {
        if (hit == _hovered)
        {
            return;
        }

        _hovered = hit;
        CloseHover();
        if (hit.IsEmpty || Describe?.Invoke(hit) is not { } text)
        {
            return;
        }

        var tip = new StackPanel { MaxWidth = 320 };
        tip.Children.Add(new TextBlock { Text = text.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        tip.Children.Add(new TextBlock { Text = text.Detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        ToolTip.SetPlacement(this, PlacementMode.Pointer);
        ToolTip.SetTip(this, tip);
        ToolTip.SetIsOpen(this, true);
    }

    private void CloseHover()
    {
        if (ToolTip.GetTip(this) is not null)
        {
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, null);
        }
    }

    private static CustomMapPoint BendAt(CustomMapDocument map, Point at)
    {
        var (x, y) = SnapToGrid(map, at.X, at.Y);
        return new CustomMapPoint(x, y);
    }

    private static (double X, double Y) SnapToGrid(CustomMapDocument map, double x, double y)
    {
        var grid = map.NodeAlign;
        return grid > 0 ? (Math.Round(x / grid) * grid, Math.Round(y / grid) * grid) : (x, y);
    }
}
