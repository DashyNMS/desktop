using System.Diagnostics;

namespace DesktopNMS.Infrastructure;

/// <summary>
/// A change of state LibreNMS has reported, for a view to show happening
/// (#833, #834). It belongs to the alert or device rather than to the control
/// drawing it: a list hands its rows to other items as it scrolls and
/// refreshes, so a change kept on the row would play on the wrong item, or
/// again each time the item came back.
/// </summary>
public abstract class StateChange(string fromText)
{
    /// <summary>The most one frame moves it on, so a late frame slows the change instead of skipping it.</summary>
    private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(34);

    /// <summary>How long it goes unseen before it's over: it isn't saved up, whole or half played, for when they come back.</summary>
    private static readonly TimeSpan LongestUnseen = TimeSpan.FromSeconds(1);

    private long _lastSeen = Stopwatch.GetTimestamp();
    private TimeSpan? _lastFrame;

    /// <summary>What the state read before, for the label to fade from.</summary>
    public string FromText { get; } = fromText;

    /// <summary>How far through it is. Everything showing this item shares it, so they all move together.</summary>
    public TimeSpan Elapsed { get; private set; }

    /// <summary>Nobody has seen it for too long to start it, or carry it on, now.</summary>
    public bool IsMissed => Stopwatch.GetElapsedTime(_lastSeen) > LongestUnseen;

    /// <summary>Moves it on to a frame's time. Several controls may pass the same frame; it counts once.</summary>
    public TimeSpan Advance(TimeSpan now)
    {
        if (_lastFrame is { } last && now > last)
        {
            var step = now - last;
            Elapsed += step < LongestStep ? step : LongestStep;
        }

        if (_lastFrame is null || now > _lastFrame)
        {
            _lastFrame = now;
            _lastSeen = Stopwatch.GetTimestamp();
        }

        return Elapsed;
    }
}
