using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using DesktopNMS.Core.Topology;
using DesktopNMS.Services;
using DesktopNMS.ViewModels;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// The Geographical map (#250, from the WPF app's GeoMapCanvas): web map tiles
/// (see <see cref="IMapTileService"/>) with a <see cref="GeoMapPin"/> per
/// location on top, like LibreNMS's own Leaflet world map. It keeps every pin
/// in view until the user moves it (#689). Wheel to zoom around the cursor,
/// drag to pan, click a pin to select it, double-click a merged pin to zoom
/// into it. Pins that would overlap on screen draw as one, their counts added.
/// </summary>
public sealed class GeoMapCanvas : Control
{
    public static readonly StyledProperty<IReadOnlyList<GeoPin>?> PinsProperty =
        AvaloniaProperty.Register<GeoMapCanvas, IReadOnlyList<GeoPin>?>(nameof(Pins));

    public static readonly StyledProperty<IReadOnlyList<GeoPin>?> SelectedPinsProperty =
        AvaloniaProperty.Register<GeoMapCanvas, IReadOnlyList<GeoPin>?>(nameof(SelectedPins), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> TileTemplateProperty =
        AvaloniaProperty.Register<GeoMapCanvas, string>(nameof(TileTemplate), TileUrlTemplate.Default);

    public static readonly StyledProperty<IMapTiles?> TilesProperty =
        AvaloniaProperty.Register<GeoMapCanvas, IMapTiles?>(nameof(Tiles));

    private const double MaxZoom = 18;
    private const int MaxTileZoom = 19;

    /// <summary>Pins closer together than this on screen are drawn as one - LibreNMS's own leaflet.group_radius idea.</summary>
    private const double ClusterRadius = 44;

    private const double DragThreshold = 3;

    /// <summary>How much of the theme's surface colour is laid over the tiles, so their labels and colours don't compete with the pins (#689).</summary>
    private const double TileWash = 0.62;

    /// <summary>Kept clear around the pins when fitting: half a <see cref="GeoMapPin.MaxLabelWidth"/> at the sides, plus the zoom buttons' card on the right and the legend's at the bottom.</summary>
    private static readonly Thickness FitPadding = new(80, 64, 140, 104);

    private readonly List<GeoMapPin> _markers = [];

    private double _zoom = 2;
    private MapPoint _centre = new(128, 128);

    /// <summary>The view is following the pins: refit when they or the window change. Off once the user pans or zooms.</summary>
    private bool _isFitted = true;

    /// <summary>
    /// How far, in pixels, the window may go past each edge of the world:
    /// nothing, unless a fit or a reveal needed it to show a pin clearly.
    /// </summary>
    private Thickness _overrun;

    private Point _pressPoint;
    private Point _lastPoint;
    private bool _isPanning;
    private bool _moved;

    static GeoMapCanvas()
    {
        AffectsRender<GeoMapCanvas>(TileTemplateProperty);

        // One Tab stop for all the pins; the arrow keys move between them.
        KeyboardNavigation.TabNavigationProperty.OverrideDefaultValue<GeoMapCanvas>(KeyboardNavigationMode.Once);
    }

    public GeoMapCanvas()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) =>
        {
            InvalidateVisual();
            foreach (var marker in _markers)
            {
                marker.InvalidateVisual();
            }
        };
    }

    public IReadOnlyList<GeoPin>? Pins { get => GetValue(PinsProperty); set => SetValue(PinsProperty, value); }

    public IReadOnlyList<GeoPin>? SelectedPins { get => GetValue(SelectedPinsProperty); set => SetValue(SelectedPinsProperty, value); }

    public string TileTemplate { get => GetValue(TileTemplateProperty); set => SetValue(TileTemplateProperty, value); }

    public IMapTiles? Tiles { get => GetValue(TilesProperty); set => SetValue(TilesProperty, value); }

    private double Scale => Math.Pow(2, _zoom);

    /// <summary>The pins as drawn, merged ones included.</summary>
    internal IReadOnlyList<GeoMapPin> Markers => _markers;

    /// <summary>
    /// The furthest out the map can go: the zoom at which the world (256
    /// world pixels, times 2^zoom) just covers the whole window in both
    /// directions, apart from the <see cref="_overrun"/> - any further and more
    /// of the blank canvas behind it would show.
    /// </summary>
    private double MinZoomForView
    {
        get
        {
            var covered = Math.Max(
                Bounds.Width - _overrun.Left - _overrun.Right,
                Bounds.Height - _overrun.Top - _overrun.Bottom);
            return Math.Log2(Math.Max(covered / WebMercator.TileSize, 1));
        }
    }

    /// <summary>Zooms and pans so every pin is in view, and keeps them there until the user moves the map.</summary>
    public void FitToView()
    {
        _isFitted = true;
        if (Pins is not { Count: > 0 } pins || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var left = pins.Min(p => p.World.X);
        var right = pins.Max(p => p.World.X);
        var top = pins.Min(p => p.World.Y);
        var bottom = pins.Max(p => p.World.Y);
        var width = right - left;
        var height = bottom - top;

        var padLeft = Math.Min(FitPadding.Left, Bounds.Width / 4);
        var padRight = Math.Min(FitPadding.Right, Bounds.Width / 4);
        var padTop = Math.Min(FitPadding.Top, Bounds.Height / 4);
        var padBottom = Math.Min(FitPadding.Bottom, Bounds.Height / 4);

        // A single site (or several at one spot) gets a street-level view;
        // otherwise the tightest zoom that fits them all.
        _zoom = width < 1e-9 && height < 1e-9
            ? 14
            : Math.Clamp(Math.Log2(Math.Min(
                (Bounds.Width - padLeft - padRight) / Math.Max(width, 1e-9),
                (Bounds.Height - padTop - padBottom) / Math.Max(height, 1e-9))), 0, 16);
        _centre = new MapPoint(
            ((left + right) / 2) + ((padRight - padLeft) / 2 / Scale),
            ((top + bottom) / 2) + ((padBottom - padTop) / 2 / Scale));

        // Staying within the world mustn't push a pin near its edge (a site in
        // Fiji, say) out of view: go past the edge by as little as that takes.
        _overrun = default;
        ClampCentre();
        _centre = new MapPoint(
            Math.Min(Math.Max(_centre.X, right - (((Bounds.Width / 2) - padRight) / Scale)), left + (((Bounds.Width / 2) - padLeft) / Scale)),
            Math.Min(Math.Max(_centre.Y, bottom - (((Bounds.Height / 2) - padBottom) / Scale)), top + (((Bounds.Height / 2) - padTop) / Scale)));

        _overrun = CurrentOverrun();
        Redraw();
    }

    /// <summary>Pans just enough to show a location's pin, if it isn't in view already.</summary>
    public void Reveal(GeoPin pin)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var point = ToScreen(pin.World);
        var padX = Math.Min(40, Bounds.Width / 4);
        var padY = Math.Min(40, Bounds.Height / 4);
        var x = Math.Clamp(point.X, padX, Bounds.Width - padX);
        var y = Math.Clamp(point.Y, padY, Bounds.Height - padY);
        if (x == point.X && y == point.Y)
        {
            return;
        }

        MovedByUser();
        _centre = new MapPoint(_centre.X + ((point.X - x) / Scale), _centre.Y + ((point.Y - y) / Scale));

        // A pin by the edge of the world needs room past it to show in full.
        var needed = CurrentOverrun();
        _overrun = new Thickness(
            Math.Max(_overrun.Left, needed.Left),
            Math.Max(_overrun.Top, needed.Top),
            Math.Max(_overrun.Right, needed.Right),
            Math.Max(_overrun.Bottom, needed.Bottom));
        ViewChanged();
    }

    public void ZoomIn() => ZoomAround(new Point(Bounds.Width / 2, Bounds.Height / 2), 1);

    public void ZoomOut() => ZoomAround(new Point(Bounds.Width / 2, Bounds.Height / 2), -1);

    /// <summary>Zooms, keeping the point on screen fixed.</summary>
    private void ZoomAround(Point point, double levels)
    {
        MovedByUser();
        var before = ToWorld(point);
        _zoom = Math.Clamp(_zoom + levels, MinZoomForView, MaxZoom);
        var after = ToWorld(point);
        _centre = new MapPoint(_centre.X + before.X - after.X, _centre.Y + before.Y - after.Y);
        ViewChanged();
    }

    private void MovedByUser() => _isFitted = false;

    /// <summary>After any change to the pins, the zoom, the centre or the size, other than a fit.</summary>
    private void ViewChanged()
    {
        ClampView();
        Redraw();
    }

    private void Redraw()
    {
        UpdateMarkers();
        InvalidateArrange();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TilesProperty)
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
        else if (change.Property == BoundsProperty || change.Property == PinsProperty)
        {
            if (_isFitted && Pins is { Count: > 0 })
            {
                FitToView();
                return;
            }

            // A bigger window may now show past the world's edge at the
            // current zoom - zoom in or pan back just enough that it doesn't.
            ViewChanged();
        }
        else if (change.Property == SelectedPinsProperty)
        {
            UpdateMarkers();
        }
    }

    private void OnTileLoaded(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Resource("SurfaceAltBrush", Brushes.DimGray), new Rect(Bounds.Size));
        DrawTiles(context);
        using (context.PushOpacity(TileWash))
        {
            context.FillRectangle(Resource("SurfaceBrush", Brushes.Black), new Rect(Bounds.Size));
        }
    }

    private void DrawTiles(DrawingContext context)
    {
        if (Tiles is not IMapTileService tiles || Bounds.Width <= 0)
        {
            return;
        }

        // Tiles from the zoom level nearest the current (fractional) zoom,
        // stretched by whatever's left over.
        var level = (int)Math.Clamp(Math.Round(_zoom), 0, MaxTileZoom);
        var tileCount = 1 << level;
        var tileSize = WebMercator.TileSize * Math.Pow(2, _zoom - level);

        var topLeft = ToWorld(default);
        var bottomRight = ToWorld(new Point(Bounds.Width, Bounds.Height));
        var toTile = tileCount / (double)WebMercator.TileSize;

        var x0 = Math.Max(0, (int)Math.Floor(topLeft.X * toTile));
        var x1 = Math.Min(tileCount - 1, (int)Math.Floor(bottomRight.X * toTile));
        var y0 = Math.Max(0, (int)Math.Floor(topLeft.Y * toTile));
        var y1 = Math.Min(tileCount - 1, (int)Math.Floor(bottomRight.Y * toTile));

        var template = TileTemplate;

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var origin = ToScreen(new MapPoint(x / toTile, y / toTile));
                var rect = new Rect(origin.X, origin.Y, tileSize + 0.5, tileSize + 0.5);

                if (tiles.GetTile(template, level, x, y) is { } image)
                {
                    context.DrawImage(image, rect);
                }
                else
                {
                    DrawFallbackTile(context, tiles, template, level, x, y, rect);
                }
            }
        }
    }

    /// <summary>
    /// While a tile downloads, stand in a stretched piece of an already-loaded
    /// tile from a few levels up - so zooming in shows a blurry map that
    /// sharpens, rather than blank squares.
    /// </summary>
    private static void DrawFallbackTile(DrawingContext context, IMapTileService tiles, string template, int level, int x, int y, Rect rect)
    {
        for (var up = 1; up <= 4 && level - up >= 0; up++)
        {
            if (tiles.PeekTile(template, level - up, x >> up, y >> up) is not { } parent)
            {
                continue;
            }

            var span = 1 << up;
            var parentRect = new Rect(
                rect.X - ((x % span) * (rect.Width - 0.5)),
                rect.Y - ((y % span) * (rect.Height - 0.5)),
                ((rect.Width - 0.5) * span) + 0.5,
                ((rect.Height - 0.5) * span) + 0.5);

            using (context.PushClip(rect))
            {
                context.DrawImage(parent, parentRect);
            }

            return;
        }
    }

    /// <summary>
    /// Merges pins too close together, and matches the buttons to the result.
    /// A button whose locations haven't changed is kept, so a poll or a pan
    /// doesn't drop the keyboard focus or interrupt a click.
    /// </summary>
    private void UpdateMarkers()
    {
        var pins = Pins ?? [];
        var selected = SelectedPins ?? [];
        var clusters = PinClustering.Cluster(pins, p => new MapPoint(p.World.X * Scale, p.World.Y * Scale), ClusterRadius);
        var spare = _markers.ToDictionary(m => LocationsKey(m.Pins));
        var focused = _markers.FirstOrDefault(m => m.IsFocused)?.Pins[0].Location.LocationId;

        _markers.Clear();
        foreach (var cluster in clusters)
        {
            if (!spare.Remove(LocationsKey(cluster), out var marker))
            {
                marker = new GeoMapPin();
                marker.Click += OnMarkerClick;
                marker.ZoomRequested += OnMarkerZoomRequested;
                marker.EmphasisChanged += OnMarkerEmphasisChanged;
                marker.GotFocus += OnMarkerGotFocus;
                LogicalChildren.Add(marker);
                VisualChildren.Add(marker);
            }

            marker.Update(cluster, selected);
            _markers.Add(marker);
        }

        // Zooming merged or split the focused pin: move on to its replacement.
        if (spare.Values.Any(m => m.IsFocused))
        {
            _markers.FirstOrDefault(m => m.Pins.Any(p => p.Location.LocationId == focused))?.Focus(NavigationMethod.Directional);
        }

        foreach (var marker in spare.Values)
        {
            VisualChildren.Remove(marker);
            LogicalChildren.Remove(marker);
        }

        UpdateLabels();
        InvalidateMeasure();
    }

    private static string LocationsKey(IReadOnlyList<GeoPin> pins) => string.Join(',', pins.Select(p => p.Location.LocationId));

    /// <summary>
    /// Names every pin that has room for it: below, else above, else not at
    /// all (#689). The one being pointed at, focused or selected always has
    /// its name; after that, locations with devices down go first.
    /// </summary>
    private void UpdateLabels()
    {
        var taken = new List<Rect>();
        foreach (var marker in _markers.OrderBy(m => m.IsEmphasised ? 0 : m.HasDevicesDown ? 1 : 2).ThenByDescending(m => m.DeviceCount))
        {
            var centre = Centre(marker);
            marker.Label = GeoPinLabel.Hidden;
            foreach (var position in new[] { GeoPinLabel.Below, GeoPinLabel.Above })
            {
                var bounds = marker.LabelBounds(position).Translate(centre);
                if (!taken.Any(bounds.Intersects) && !_markers.Any(other => other != marker && bounds.Intersects(PinBounds(other))))
                {
                    marker.Label = position;
                    break;
                }
            }

            if (marker.Label == GeoPinLabel.Hidden && marker.IsEmphasised)
            {
                marker.Label = GeoPinLabel.Below;
            }

            if (marker.Label != GeoPinLabel.Hidden)
            {
                taken.Add(marker.LabelBounds(marker.Label).Translate(centre));
            }

            marker.ZIndex = marker.IsEmphasised ? 1 : 0;
        }
    }

    private Rect PinBounds(GeoMapPin marker)
    {
        var centre = Centre(marker);
        return new Rect(centre.X - marker.Radius, centre.Y - marker.Radius, marker.Radius * 2, marker.Radius * 2);
    }

    private Point Centre(GeoMapPin marker) => ToScreen(new MapPoint(
        marker.Pins.Average(p => p.World.X),
        marker.Pins.Average(p => p.World.Y)));

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var marker in _markers)
        {
            marker.Measure(Size.Infinity);
        }

        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var marker in _markers)
        {
            var centre = Centre(marker);
            marker.Arrange(new Rect(centre.X - (marker.Width / 2), centre.Y - (marker.Height / 2), marker.Width, marker.Height));
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MapPeer(this);

    private void OnMarkerClick(object? sender, EventArgs e) => SelectedPins = ((GeoMapPin)sender!).Pins;

    private void OnMarkerZoomRequested(object? sender, EventArgs e) => ZoomAround(Centre((GeoMapPin)sender!), 2);

    private void OnMarkerEmphasisChanged(object? sender, EventArgs e) => UpdateLabels();

    private void OnMarkerGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            Reveal(((GeoMapPin)sender!).Pins[0]);
        }
    }

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private Point ToScreen(MapPoint world) => new(
        ((world.X - _centre.X) * Scale) + (Bounds.Width / 2),
        ((world.Y - _centre.Y) * Scale) + (Bounds.Height / 2));

    private MapPoint ToWorld(Point screen) => new(
        ((screen.X - (Bounds.Width / 2)) / Scale) + _centre.X,
        ((screen.Y - (Bounds.Height / 2)) / Scale) + _centre.Y);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var point = e.GetPosition(this);
        _pressPoint = point;
        _lastPoint = point;
        _moved = false;
        _isPanning = true;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);

        if (!_isPanning || (!_moved && Point.Distance(point, _pressPoint) < DragThreshold))
        {
            return;
        }

        _moved = true;
        MovedByUser();
        _centre = new MapPoint(_centre.X - ((point.X - _lastPoint.X) / Scale), _centre.Y - ((point.Y - _lastPoint.Y) / Scale));
        _lastPoint = point;
        ViewChanged();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (_isPanning && !_moved)
        {
            SelectedPins = Array.Empty<GeoPin>();
        }

        _isPanning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomAround(e.GetPosition(this), e.Delta.Y * 0.5);
        e.Handled = true;
    }

    /// <summary>While a pin has the focus: arrows and Page Up/Down move between pins, and the network map's zoom and fit keys work here too.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            return;
        }

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down:
                Nearest(e.Key)?.Focus(NavigationMethod.Directional);
                break;
            case Key.PageDown or Key.PageUp when _markers.Count > 0:
                // In order, so every pin is reachable wherever it sits.
                var step = e.Key == Key.PageDown ? 1 : _markers.Count - 1;
                _markers[(_markers.FindIndex(m => m.IsFocused) + step) % _markers.Count].Focus(NavigationMethod.Directional);
                break;
            case Key.Add or Key.OemPlus:
                ZoomIn();
                break;
            case Key.Subtract or Key.OemMinus:
                ZoomOut();
                break;
            case Key.D0 or Key.NumPad0:
                FitToView();
                break;
            case Key.Escape when SelectedPins is { Count: > 0 }:
                SelectedPins = [];
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    /// <summary>The closest pin in an arrow's direction, preferring those straight ahead.</summary>
    private GeoMapPin? Nearest(Key arrow)
    {
        if (_markers.FirstOrDefault(m => m.IsFocused) is not { } from)
        {
            return null;
        }

        var origin = Centre(from);
        return _markers
            .Where(m => m != from)
            .Select(m =>
            {
                var offset = Centre(m) - origin;
                var (ahead, aside) = arrow switch
                {
                    Key.Left => (-offset.X, offset.Y),
                    Key.Right => (offset.X, offset.Y),
                    Key.Up => (-offset.Y, offset.X),
                    _ => (offset.Y, offset.X),
                };
                return (Marker: m, Ahead: ahead, Distance: ahead + (Math.Abs(aside) * 2));
            })
            .Where(m => m.Ahead > 0)
            .OrderBy(m => m.Distance)
            .FirstOrDefault().Marker;
    }

    /// <summary>
    /// Keeps the window over the map, give or take the <see cref="_overrun"/>:
    /// zoom no further out than <see cref="MinZoomForView"/>, and the centre
    /// far enough from each edge of the world.
    /// </summary>
    private void ClampView()
    {
        _zoom = Math.Clamp(_zoom, MinZoomForView, MaxZoom);
        ClampCentre();
    }

    private void ClampCentre()
    {
        _centre = new MapPoint(
            Clamp(_centre.X, Bounds.Width / 2, _overrun.Left, _overrun.Right),
            Clamp(_centre.Y, Bounds.Height / 2, _overrun.Top, _overrun.Bottom));

        double Clamp(double centre, double half, double overrunStart, double overrunEnd)
        {
            var low = (half - overrunStart) / Scale;
            var high = WebMercator.TileSize - ((half - overrunEnd) / Scale);

            // They cross while fitting, if the world is smaller than the window.
            return low < high ? Math.Clamp(centre, low, high) : (low + high) / 2;
        }
    }

    /// <summary>How far, in pixels, the window is past each edge of the world now.</summary>
    private Thickness CurrentOverrun()
    {
        var start = ToScreen(new MapPoint(0, 0));
        var end = ToScreen(new MapPoint(WebMercator.TileSize, WebMercator.TileSize));
        return new Thickness(
            Math.Max(0, start.X),
            Math.Max(0, start.Y),
            Math.Max(0, Bounds.Width - end.X),
            Math.Max(0, Bounds.Height - end.Y));
    }

    /// <summary>Groups the pins for screen readers under the map's own name.</summary>
    private sealed class MapPeer(GeoMapCanvas owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
    }
}
