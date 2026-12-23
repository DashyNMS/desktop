using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views;

/// <summary>
/// Slides its content open and closed (#719), pushing what's beside it along:
/// a section's sub-pages in the navigation rail, or the dashboard's widget
/// picker (#726). Only the height, or the width when horizontal, is animated,
/// so whatever opened it has already happened. Changing direction part-way
/// carries on from where it is, and with reduced motion, or while it can't be
/// seen, it changes at once.
/// </summary>
/// <remarks>
/// Stepped frame by frame rather than with a transition: the page being opened
/// can hold up the first frame for longer than the whole slide lasts, and a
/// transition, going by the clock, would be over before any of it was drawn.
/// </remarks>
public sealed class SlidingPanel : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<SlidingPanel, bool>(nameof(IsOpen));

    /// <summary>Vertical uncovers the content downwards; horizontal brings it in from the right.</summary>
    public static readonly StyledProperty<Orientation> OrientationProperty = AvaloniaProperty.Register<SlidingPanel, Orientation>(nameof(Orientation), Orientation.Vertical);

    public static readonly StyledProperty<TimeSpan> DurationProperty = AvaloniaProperty.Register<SlidingPanel, TimeSpan>(nameof(Duration), TimeSpan.FromMilliseconds(150));

    /// <summary>
    /// Whether content on its way out is disabled, not only deaf to clicks.
    /// Turned off where nothing in it can act once closed, so a large panel
    /// doesn't grey out as it leaves.
    /// </summary>
    public static readonly StyledProperty<bool> DisablesWhileClosingProperty = AvaloniaProperty.Register<SlidingPanel, bool>(nameof(DisablesWhileClosing), true);

    /// <summary>The most one frame moves it on, so a late frame slows the slide instead of skipping it.</summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(34);

    private static readonly CubicEaseOut Easing = new();

    /// <summary>How much of the content shows, from 0 to 1.</summary>
    private double _openness;
    private double _from;
    private double _progress = 1;
    private TimeSpan? _lastFrame;
    private bool _awaitingFrame;

    static SlidingPanel() => ClipToBoundsProperty.OverrideDefaultValue<SlidingPanel>(true);

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public bool DisablesWhileClosing
    {
        get => GetValue(DisablesWhileClosingProperty);
        set => SetValue(DisablesWhileClosingProperty, value);
    }

    private bool IsHorizontal => Orientation == Orientation.Horizontal;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsOpenProperty)
        {
            _from = _openness;
            _progress = 0;
            _lastFrame = null;
            if (CanSlide)
            {
                UpdateContent();
                RequestFrame();
            }
            else
            {
                Finish();
            }
        }
        else if (change.Property == IsVisibleProperty && !IsVisible)
        {
            // Shown again before the next frame, it must be where it was going, not part-way.
            Finish();
        }
        else if (change.Property == ChildProperty)
        {
            UpdateContent();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Finish();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child)
        {
            return default;
        }

        child.Measure(IsHorizontal ? availableSize.WithWidth(double.PositiveInfinity) : availableSize.WithHeight(double.PositiveInfinity));
        return IsHorizontal
            ? child.DesiredSize.WithWidth(child.DesiredSize.Width * _openness)
            : child.DesiredSize.WithHeight(child.DesiredSize.Height * _openness);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // At its full size, so the content is uncovered rather than squashed.
        if (Child is { } child)
        {
            child.Arrange(new Rect(IsHorizontal ? finalSize.WithWidth(child.DesiredSize.Width) : finalSize.WithHeight(child.DesiredSize.Height)));
        }

        return finalSize;
    }

    private bool CanSlide => IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null && !ReducedMotion.IsOn;

    private void RequestFrame()
    {
        if (!_awaitingFrame && TopLevel.GetTopLevel(this) is { } window)
        {
            _awaitingFrame = true;
            window.RequestAnimationFrame(OnFrame);
        }
    }

    private void OnFrame(TimeSpan now)
    {
        _awaitingFrame = false;
        if (_progress >= 1)
        {
            return;
        }

        if (!CanSlide)
        {
            Finish();
            return;
        }

        if (_lastFrame is { } last)
        {
            var step = now - last;
            _progress += (step < LongestStep ? step : LongestStep) / Duration;
        }

        _lastFrame = now;
        if (_progress >= 1)
        {
            Finish();
            return;
        }

        var target = IsOpen ? 1 : 0;
        Show(_from + ((target - _from) * Easing.Ease(_progress)));
        RequestFrame();
    }

    private void Finish()
    {
        _progress = 1;
        Show(IsOpen ? 1 : 0);
    }

    private void Show(double openness)
    {
        _openness = openness;
        UpdateContent();
        InvalidateMeasure();
    }

    /// <summary>
    /// Closed content is gone for the keyboard and screen readers. On its way
    /// out it is normally disabled, so nothing in it can be picked by any means:
    /// a click, a key press where the focus was, or an accessibility tool.
    /// </summary>
    private void UpdateContent()
    {
        if (Child is not { } child)
        {
            return;
        }

        child.IsVisible = IsOpen || _openness > 0;
        IsHitTestVisible = IsOpen;
        IsEnabled = IsOpen || !DisablesWhileClosing;
    }
}
