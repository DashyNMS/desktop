using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DesktopNMS.Core.Models;
using DesktopNMS.ViewModels;
using DesktopNMS.Views.Intelligence;

namespace DesktopNMS.Views.Maps;

/// <summary>Where a pin's name goes, or that it's hidden so it doesn't cover another.</summary>
internal enum GeoPinLabel
{
    Hidden,
    Below,
    Above,
}

/// <summary>
/// One pin on the <see cref="GeoMapCanvas"/>: a donut of its devices' states
/// around the device count, with its name beside it. A real button, not just
/// drawing (#689), so screen readers announce it and the keyboard reaches it.
/// It may stand for several locations too close together to draw apart.
/// </summary>
internal sealed class GeoMapPin : Button, IIntelligenceTargetSource
{
    /// <summary>Room around the donut for the selection and focus rings.</summary>
    private const double RingRoom = 9;

    private const double LabelGap = 7;

    private const double LabelPadding = 7;

    /// <summary>Longer names end in an ellipsis, with the full one in the tooltip, so a fitted map never cuts one off at its edge.</summary>
    internal const double MaxLabelWidth = 160;

    private IReadOnlyList<GeoPin> _pins = [];
    private IReadOnlyList<GeoPin> _selected = [];
    private GeoPinLabel _label;

    // Its own style key: the app's button chrome would draw a box round it.
    protected override Type StyleKeyOverride => typeof(GeoMapPin);

    public GeoMapPin()
    {
        Cursor = new Cursor(StandardCursorType.Hand);

        // The name is drawn beyond the button's own bounds, which buttons clip to by default.
        ClipToBounds = false;
    }

    /// <summary>A merged pin was double-clicked: zoom in until its locations separate.</summary>
    public event EventHandler? ZoomRequested;

    /// <summary>The pointer or focus arrived or left, which changes which names take priority.</summary>
    public event EventHandler? EmphasisChanged;

    public IReadOnlyList<GeoPin> Pins => _pins;

    /// <summary>One place, or nothing for a cluster of several (#331).</summary>
    object? IIntelligenceTargetSource.IntelligenceTarget(Point? at) => _pins is [var pin] ? pin : null;

    public int DeviceCount { get; private set; }

    /// <summary>Bigger pins for bigger sites, within limits; the smallest still holds a 12 px count.</summary>
    public double Radius { get; private set; }

    public bool IsSelected => _selected.Count > 0;

    public bool IsEmphasised => IsSelected || IsPointerOver || IsKeyboardFocused;

    public bool HasDevicesDown => _pins.Any(p => p.DownCount > 0);

    private bool IsKeyboardFocused => Classes.Contains(":focus-visible");

    public GeoPinLabel Label
    {
        get => _label;
        set
        {
            if (_label != value)
            {
                _label = value;
                InvalidateVisual();
            }
        }
    }

    /// <summary>The visible name. A merged pin says so, naming the selected location when only one of them is.</summary>
    public string LabelText =>
        _pins.Count == 1 ? _pins[0].Name :
        _selected.Count == 1 ? $"{_selected[0].Name} + {_pins.Count - 1} more" :
        $"{_pins.Count} locations";

    public void Update(IReadOnlyList<GeoPin> pins, IReadOnlyList<GeoPin> selected)
    {
        var selectedHere = pins.Where(selected.Contains).ToList();
        if (pins.SequenceEqual(_pins) && selectedHere.SequenceEqual(_selected))
        {
            return;
        }

        _pins = pins;
        _selected = selectedHere;
        DeviceCount = pins.Sum(p => p.DeviceCount);
        Radius = Math.Clamp(14 + (Math.Log2(Math.Max(DeviceCount, 1)) * 1.2), 15, 22);
        Width = Height = (Radius + RingRoom) * 2;

        AutomationProperties.SetName(this, GeoPin.Describe(pins));
        AutomationProperties.SetItemStatus(this, IsSelected ? "Selected" : string.Empty);
        ToolTip.SetTip(this, pins.Count > 1 ? $"{string.Join("\n", pins.Select(p => p.Name))}\nDouble-click to zoom in" : pins[0].Name);
        InvalidateVisual();
    }

    /// <summary>Where the name would be drawn, relative to the pin's centre.</summary>
    public Rect LabelBounds(GeoPinLabel position)
    {
        var text = LabelFormat();
        var width = text.Width + (LabelPadding * 2);
        var height = text.Height + 4;
        var top = position == GeoPinLabel.Above ? -Radius - LabelGap - height : Radius + LabelGap;
        return new Rect(-width / 2, top, width, height);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.ClickCount == 2 && _pins.Count > 1 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ZoomRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty || change.Property == IsFocusedProperty)
        {
            EmphasisChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var surface = Resource("SurfaceBrush", Brushes.Black);

        // A gap of the page's own colour lifts the ring off the map in both themes.
        context.DrawEllipse(Resource("BackgroundBrush", Brushes.Black), null, centre, Radius + 2, Radius + 2);
        if (IsSelected)
        {
            context.DrawEllipse(null, new Pen(Resource("AccentBrush", Brushes.DodgerBlue), 3), centre, Radius + 3.5, Radius + 3.5);
        }

        if (IsKeyboardFocused)
        {
            context.DrawEllipse(null, new Pen(Resource("TextPrimaryBrush", Brushes.White), 2), centre, Radius + 7, Radius + 7);
        }

        context.DrawEllipse(surface, null, centre, Radius, Radius);
        DrawStateRing(context, centre);

        var count = Text(DeviceCount.ToString(CultureInfo.CurrentCulture), FontWeight.SemiBold);
        context.DrawText(count, new Point(centre.X - (count.Width / 2), centre.Y - (count.Height / 2)));

        if (_label != GeoPinLabel.Hidden)
        {
            var bounds = LabelBounds(_label).Translate(centre);
            context.DrawRectangle(surface, new Pen(Resource("BorderBrush", Brushes.Gray), 1), bounds, 4, 4);
            context.DrawText(LabelFormat(), new Point(bounds.X + LabelPadding, bounds.Y + 2));
        }
    }

    /// <summary>
    /// The ring, split by device state in proportion to how many devices are
    /// in each - a mostly-green ring with a thin red slice reads as "a couple
    /// down", not "site down". Starts at twelve o'clock, down first.
    /// </summary>
    private void DrawStateRing(DrawingContext context, Point centre)
    {
        if (DeviceCount == 0)
        {
            return;
        }

        const double thickness = 5;
        var radius = Radius - (thickness / 2);
        var start = -90.0;

        foreach (var (count, state) in new[]
        {
            (_pins.Sum(p => p.DownCount), DeviceState.Down),
            (_pins.Sum(p => p.MaintenanceCount), DeviceState.Maintenance),
            (_pins.Sum(p => p.InactiveCount), DeviceState.Disabled),
            (_pins.Sum(p => p.UpCount), DeviceState.Up),
        })
        {
            if (count == 0)
            {
                continue;
            }

            var sweep = 360.0 * count / DeviceCount;
            var pen = new Pen(Converters.StateBrush(state), thickness);

            if (sweep >= 359.99)
            {
                context.DrawEllipse(null, pen, centre, radius, radius);
            }
            else
            {
                context.DrawGeometry(null, pen, Arc(centre, radius, start, sweep));
            }

            start += sweep;
        }
    }

    private static StreamGeometry Arc(Point centre, double radius, double startDegrees, double sweepDegrees)
    {
        static Point On(Point c, double r, double degrees)
        {
            var radians = degrees * Math.PI / 180;
            return new Point(c.X + (r * Math.Cos(radians)), c.Y + (r * Math.Sin(radians)));
        }

        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(On(centre, radius, startDegrees), isFilled: false);
            figure.ArcTo(On(centre, radius, startDegrees + sweepDegrees), new Size(radius, radius), 0, isLargeArc: sweepDegrees > 180, SweepDirection.Clockwise);
            figure.EndFigure(isClosed: false);
        }

        return geometry;
    }

    private FormattedText LabelFormat()
    {
        var text = Text(LabelText, FontWeight.Normal);
        text.MaxTextWidth = MaxLabelWidth - (LabelPadding * 2);
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    private FormattedText Text(string text, FontWeight weight)
    {
        var font = this.TryFindResource("BodyFont", ActualThemeVariant, out var value) && value is FontFamily family ? family : FontFamily.Default;
        return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyle.Normal, weight), 12, Resource("TextPrimaryBrush", Brushes.White));
    }

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;
}
