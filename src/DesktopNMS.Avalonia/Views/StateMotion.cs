using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.ViewModels;
using FluentIcons.Avalonia;

namespace DesktopNMS.Views;

/// <summary>
/// Shows an alert or device changing state (#833, #834). Bind
/// <see cref="ChangeProperty"/> to the item's change on each part that shows
/// the state, and it eases from how the old state looked: a tag's fill, with an
/// outline that fades; a dot's colour; an icon; or a dimmed cell's opacity.
/// </summary>
/// <remarks>
/// It lays animated values over the bound ones, which are already the new
/// state's, so when it ends, for whatever reason, the truth is what's left.
/// </remarks>
public static class StateMotion
{
    public static readonly AttachedProperty<StateChange?> ChangeProperty =
        AvaloniaProperty.RegisterAttached<Control, StateChange?>("Change", typeof(StateMotion));

    /// <summary>The colour of the state it's leaving. A state tag finds its own.</summary>
    public static readonly AttachedProperty<IBrush?> FromBrushProperty =
        AvaloniaProperty.RegisterAttached<Control, IBrush?>("FromBrush", typeof(StateMotion));

    /// <summary>The opacity of the state it's leaving, for a cell an acknowledgement dims.</summary>
    public static readonly AttachedProperty<double> FromOpacityProperty =
        AvaloniaProperty.RegisterAttached<Control, double>("FromOpacity", typeof(StateMotion), 1);

    private static readonly AttachedProperty<Player?> PlayerProperty =
        AvaloniaProperty.RegisterAttached<Control, Player?>("Player", typeof(StateMotion));

    static StateMotion() => ChangeProperty.Changed.AddClassHandler<Control>((control, _) => Play(control));

    public static StateChange? GetChange(Control control) => control.GetValue(ChangeProperty);

    public static void SetChange(Control control, StateChange? value) => control.SetValue(ChangeProperty, value);

    public static IBrush? GetFromBrush(Control control) => control.GetValue(FromBrushProperty);

    public static void SetFromBrush(Control control, IBrush? value) => control.SetValue(FromBrushProperty, value);

    public static double GetFromOpacity(Control control) => control.GetValue(FromOpacityProperty);

    public static void SetFromOpacity(Control control, double value) => control.SetValue(FromOpacityProperty, value);

    private static void Play(Control control)
    {
        // The row may have been handed to another item, whose change this isn't.
        control.GetValue(PlayerProperty)?.Stop();
        if (GetChange(control) is not { IsMissed: false } change || change.Elapsed >= Motion.Tint)
        {
            return;
        }

        if (!control.IsAttachedToVisualTree())
        {
            // A row built for this refresh gets its bindings before it's on the page, and has no size yet once it is.
            control.AttachedToVisualTree += PlayOnceAttached;
        }
        else if (Motion.CanMove(control) && (control.Bounds.Size == default || Motion.IsOnScreen(control)))
        {
            var player = new Player(control, change);
            control.SetValue(PlayerProperty, player);
            player.Start();
        }
    }

    private static void PlayOnceAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        var control = (Control)sender!;
        control.AttachedToVisualTree -= PlayOnceAttached;
        Play(control);
    }

    /// <summary>A tag's fill or text colour for a device state, as Styles.axaml gives it.</summary>
    internal static IBrush? TagBrush(Control control, DeviceState state, bool isText)
    {
        var key = state switch
        {
            DeviceState.Up => isText ? "OkTagForegroundBrush" : "OkSoftBrush",
            DeviceState.Down => isText ? "CriticalTagForegroundBrush" : "CriticalSoftBrush",
            DeviceState.Maintenance => isText ? "MaintenanceTagForegroundBrush" : "MaintenanceSoftBrush",
            _ => isText ? "TextSecondaryBrush" : "SurfaceAltBrush",
        };
        return control.TryFindResource(key, control.ActualThemeVariant, out var brush) ? brush as IBrush : null;
    }

    private sealed class Player
    {
        private readonly Control _control;
        private readonly StateChange _change;
        private readonly FrameLoop _loop;
        private readonly Dictionary<AvaloniaProperty, IDisposable> _shown = new();

        public Player(Control control, StateChange change)
        {
            _control = control;
            _change = change;
            _loop = new FrameLoop(control, (_, now) =>
            {
                Show(_change.Advance(now));
                return _change.Elapsed < Motion.Tint;
            }, Clear);
        }

        public void Start()
        {
            Show(_change.Elapsed);
            _loop.Start();
        }

        public void Stop() => _loop.Stop();

        private void Show(TimeSpan elapsed)
        {
            var progress = Motion.Progress(elapsed, Motion.Change);
            switch (_control)
            {
                case CrossFadeText text:
                    text.Fade(_change.FromText, FromBrush(isText: true), progress);
                    break;
                case Border border:
                    Ease(Border.BackgroundProperty, FromBrush(isText: false), progress);
                    var ring = Outline(border);
                    Set(Border.BoxShadowProperty, new BoxShadows(new BoxShadow
                    {
                        Spread = 1.5,
                        Color = new Color((byte)(ring.A * (1 - Motion.Progress(elapsed, Motion.Tint))), ring.R, ring.G, ring.B),
                    }));
                    break;
                case Shape:
                    Ease(Shape.FillProperty, FromBrush(isText: false), progress);
                    break;
                case SymbolIcon:
                    Set(Visual.OpacityProperty, progress);
                    break;
                default:
                    var from = GetFromOpacity(_control);
                    Set(Visual.OpacityProperty, from + ((Final(Visual.OpacityProperty) - from) * progress));
                    break;
            }
        }

        private IBrush? FromBrush(bool isText) =>
            GetFromBrush(_control) ?? (_change is DeviceStateChange device ? TagBrush(_control, device.From, isText) : null);

        /// <summary>The new state's own colour for a device; a quiet grey for an acknowledgement, which has none.</summary>
        private Color Outline(Border border)
        {
            var brush = _change is DeviceStateChange device ? TagBrush(border, device.To, isText: true) : TagBrush(border, DeviceState.Disabled, isText: true);
            return (brush as ISolidColorBrush)?.Color ?? Colors.Transparent;
        }

        private void Ease(StyledProperty<IBrush?> property, IBrush? from, double progress)
        {
            if (from is ISolidColorBrush start && Final(property) is ISolidColorBrush end && start.Color != end.Color)
            {
                Set(property, new SolidColorBrush(Motion.Mix(start.Color, end.Color, progress)));
            }
        }

        /// <summary>Where it's going, read afresh: a recycled row's other bindings may not have caught up when the change arrived.</summary>
        private T Final<T>(StyledProperty<T> property) => _control.GetBaseValue(property) is { HasValue: true } value ? value.Value : property.GetDefaultValue(_control);

        private void Set<T>(StyledProperty<T> property, T value)
        {
            _shown.Remove(property, out var previous);
            if (_control.SetValue(property, value, BindingPriority.Animation) is { } shown)
            {
                _shown[property] = shown;
            }

            previous?.Dispose();
        }

        private void Clear()
        {
            foreach (var shown in _shown.Values)
            {
                shown.Dispose();
            }

            _shown.Clear();
            (_control as CrossFadeText)?.Fade(null, null, 1);
        }
    }
}

/// <summary>A state's label, which fades from the old word to the new (#833). Its text, and so what's read out, is only ever the new one.</summary>
public sealed class CrossFadeText : TextBlock
{
    /// <summary>The tag is already the new word's width, so a longer old one fades out along it rather than being cut mid-letter.</summary>
    private static readonly IBrush RunsOut = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Colors.Black, 0.2), new GradientStop(Colors.Transparent, 1) },
    }.ToImmutable();

    private string? _fromText;
    private IBrush? _fromBrush;
    private double _progress = 1;

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>How far the new word has faded in.</summary>
    internal double Progress => _progress;

    internal void Fade(string? fromText, IBrush? fromBrush, double progress)
    {
        (_fromText, _fromBrush, _progress) = (fromText, fromBrush, progress);
        InvalidateVisual();
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        if (_fromText is null || _progress >= 1)
        {
            base.RenderTextLayout(context, origin);
            return;
        }

        using (var layout = new TextLayout(_fromText, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, _fromBrush ?? Foreground))
        using (context.PushClip(new Rect(Bounds.Size)))
        using (context.PushOpacity(1 - _progress))
        using (layout.Width > Bounds.Width ? context.PushOpacityMask(RunsOut, new Rect(Bounds.Size)) : default(DrawingContext.PushedState?))
        {
            layout.Draw(context, origin);
        }

        using (context.PushOpacity(_progress))
        {
            base.RenderTextLayout(context, origin);
        }
    }
}
