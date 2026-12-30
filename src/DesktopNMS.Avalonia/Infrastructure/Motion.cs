using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// The app's one vocabulary for showing that something in LibreNMS changed
/// (#832 to #835): how long, how fast it settles, and when to keep still.
/// DESIGN.md's Motion section describes it.
/// </summary>
public static class Motion
{
    /// <summary>Rows opening, closing and sliding, counts, rings, and one state easing into another.</summary>
    public static readonly TimeSpan Change = TimeSpan.FromMilliseconds(240);

    /// <summary>The tint sweeping across a row that has news, and the outline fading from a changed state.</summary>
    public static readonly TimeSpan Tint = TimeSpan.FromMilliseconds(900);

    /// <summary>A device swelling once on a map as it goes down.</summary>
    public static readonly TimeSpan Swell = TimeSpan.FromMilliseconds(500);

    /// <summary>How long the still tint stays in place of any movement.</summary>
    public static readonly TimeSpan StillTint = TimeSpan.FromSeconds(4);

    /// <summary>The gap between rows arriving together, and the most that a burst of any size adds up to.</summary>
    public static readonly TimeSpan Stagger = TimeSpan.FromMilliseconds(30);
    public static readonly TimeSpan LongestStagger = TimeSpan.FromMilliseconds(120);

    private static readonly CubicEaseOut Easing = new();

    /// <summary>Set on a view that has its own switch for holding still, such as the dashboard's Pause animation.</summary>
    public static readonly AttachedProperty<bool> IsPausedProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsPaused", typeof(Motion), inherits: true);

    /// <summary>Whether values beneath are changing because LibreNMS changed, not loading or being filtered.</summary>
    public static readonly AttachedProperty<bool> IsLiveProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsLive", typeof(Motion), inherits: true);

    /// <summary>A number that goes up each time the control should give one small bump.</summary>
    public static readonly AttachedProperty<int> BumpsProperty =
        AvaloniaProperty.RegisterAttached<Control, int>("Bumps", typeof(Motion));

    static Motion() => BumpsProperty.Changed.AddClassHandler<Control>((control, change) =>
    {
        if (change.GetNewValue<int>() > change.GetOldValue<int>())
        {
            Bump(control);
        }
    });

    public static bool GetIsPaused(Control control) => control.GetValue(IsPausedProperty);

    public static void SetIsPaused(Control control, bool value) => control.SetValue(IsPausedProperty, value);

    public static bool GetIsLive(Control control) => control.GetValue(IsLiveProperty);

    public static void SetIsLive(Control control, bool value) => control.SetValue(IsLiveProperty, value);

    public static int GetBumps(Control control) => control.GetValue(BumpsProperty);

    public static void SetBumps(Control control, int value) => control.SetValue(BumpsProperty, value);

    /// <summary>Somebody could be looking at it: it's on a page that's showing, in a window that isn't minimised.</summary>
    internal static bool CanBeSeen(Control control) =>
        control.IsEffectivelyVisible
        && TopLevel.GetTopLevel(control) is { } top
        && top is not Window { WindowState: WindowState.Minimized };

    /// <summary>Whether it may move now. Asked again each frame, so turning motion off stops what is moving.</summary>
    internal static bool CanMove(Control control) => CanBeSeen(control) && !ReducedMotion.IsOn && !GetIsPaused(control);

    /// <summary>Whether any of it is scrolled into view.</summary>
    internal static bool IsOnScreen(Control control)
    {
        foreach (var viewport in control.GetVisualAncestors().OfType<ScrollContentPresenter>())
        {
            if (control.TransformToVisual(viewport) is not { } toViewport
                || !new Rect(control.Bounds.Size).TransformToAABB(toViewport).Intersects(new Rect(viewport.Bounds.Size)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether something already moving may go on. One without a size yet has only just been added, so it isn't scrolled away.</summary>
    internal static bool CanCarryOn(Control control) => CanMove(control) && (control.Bounds.Size == default || IsOnScreen(control));

    /// <summary>How far something has got, eased, from 0 to 1.</summary>
    internal static double Progress(TimeSpan elapsed, TimeSpan duration) => Easing.Ease(Math.Clamp(elapsed / duration, 0, 1));

    /// <summary>Out and back once: 0, up to 1 about a third of the way in, and 0 again.</summary>
    internal static double Pulse(TimeSpan elapsed, TimeSpan duration)
    {
        const double peak = 0.35;
        var at = Math.Clamp(elapsed / duration, 0, 1);
        return at < peak ? Easing.Ease(at / peak) : 1 - Easing.Ease((at - peak) / (1 - peak));
    }

    internal static Color Mix(Color from, Color to, double progress) => new(
        Mix(from.A, to.A, progress),
        Mix(from.R, to.R, progress),
        Mix(from.G, to.G, progress),
        Mix(from.B, to.B, progress));

    private static byte Mix(byte from, byte to, double progress) => (byte)Math.Round(from + ((to - from) * progress));

    private static void Bump(Control control)
    {
        if (!CanMove(control))
        {
            return;
        }

        var scale = new ScaleTransform();
        control.RenderTransform = scale;
        var elapsed = TimeSpan.Zero;
        new FrameLoop(
            control,
            (step, _) =>
            {
                elapsed += step;
                scale.ScaleX = scale.ScaleY = 1 + (0.25 * Pulse(elapsed, Change));
                return elapsed < Change;
            },
            () =>
            {
                // A second bump may have taken over.
                if (ReferenceEquals(control.RenderTransform, scale))
                {
                    control.RenderTransform = null;
                }
            }).Start();
    }
}

/// <summary>
/// Steps an animation frame by frame rather than by the clock, as
/// <see cref="Views.SlidingPanel"/> does: a refresh can hold up the first
/// frame for longer than the whole movement lasts. It ends at once when its
/// control can no longer be seen, is scrolled away, or motion is turned off.
/// </summary>
/// <param name="step">Given the time to move on by and the frame's own time; returns whether there's more to come.</param>
/// <param name="finished">Puts everything where it was going, however it ended.</param>
internal sealed class FrameLoop(Control owner, Func<TimeSpan, TimeSpan, bool> step, Action finished)
{
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(34);

    /// <summary>A gap this long means nobody saw the frames between: a hidden app draws none, and shouldn't resume on return.</summary>
    private static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(1);

    private TimeSpan? _lastFrame;
    private long _requested;
    private bool _awaitingFrame;

    public bool IsRunning { get; private set; }

    public void Start()
    {
        IsRunning = true;
        RequestFrame();
    }

    public void Stop()
    {
        if (IsRunning)
        {
            IsRunning = false;
            _lastFrame = null;
            finished();
        }
    }

    private void RequestFrame()
    {
        if (_awaitingFrame)
        {
            return;
        }

        if (TopLevel.GetTopLevel(owner) is not { } window)
        {
            Stop();
            return;
        }

        _awaitingFrame = true;
        _requested = Stopwatch.GetTimestamp();
        window.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan now)
    {
        _awaitingFrame = false;
        if (!IsRunning)
        {
            return;
        }

        var gap = _lastFrame is { } last ? now - last : TimeSpan.Zero;
        _lastFrame = now;
        if (gap > LongestGap || Stopwatch.GetElapsedTime(_requested) > LongestGap || !Motion.CanCarryOn(owner) || !step(gap < LongestStep ? gap : LongestStep, now))
        {
            Stop();
            return;
        }

        RequestFrame();
    }
}
