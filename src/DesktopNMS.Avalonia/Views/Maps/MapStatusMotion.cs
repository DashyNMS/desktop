using Avalonia.Controls;
using Avalonia.Media;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.Views.Maps;

/// <summary>
/// Eases a map's nodes from one status colour to the next, and swells one that
/// goes down, once (#834). A map draws all its nodes itself, so they share one
/// loop however many change together, and it only runs while one is changing.
/// </summary>
internal sealed class MapStatusMotion
{
    private readonly Control _map;
    private readonly FrameLoop _loop;
    private HashSet<StateChange> _changes = new();

    public MapStatusMotion(Control map)
    {
        _map = map;
        _loop = new FrameLoop(
            map,
            (_, now) =>
            {
                foreach (var change in _changes)
                {
                    change.Advance(now);
                }

                map.InvalidateVisual();
                return _changes.Any(c => c.Elapsed < Motion.Swell);
            },
            () =>
            {
                _changes.Clear();
                map.InvalidateVisual();
            });
    }

    public bool IsRunning => _loop.IsRunning;

    /// <summary>Call when the nodes have been brought up to date.</summary>
    public void Play(IEnumerable<StateChange?> changes)
    {
        var fresh = changes.OfType<StateChange>().Where(c => !c.IsMissed && c.Elapsed < Motion.Swell).ToHashSet();
        if (fresh.Count > 0 && Motion.CanMove(_map) && Motion.IsOnScreen(_map))
        {
            _changes = fresh;
            _loop.Start();
        }
        else
        {
            _loop.Stop();
        }
    }

    /// <summary>A node's colour part-way between its two states, or the new one when it isn't changing.</summary>
    public IBrush Colour(StateChange? change, IBrush from, IBrush to) =>
        change is not null && _changes.Contains(change) && from is ISolidColorBrush start && to is ISolidColorBrush end
            ? new SolidColorBrush(Motion.Mix(start.Color, end.Color, Motion.Progress(change.Elapsed, Motion.Change)))
            : to;

    /// <summary>How much larger a node that has just gone down is drawn: up to 1.7 times, though a big one grows by less.</summary>
    public double Scale(StateChange? change, bool isDown, double size) =>
        change is not null && isDown && _changes.Contains(change)
            ? 1 + (Math.Min(0.7, 20 / Math.Max(size, 1)) * Motion.Pulse(change.Elapsed, Motion.Swell))
            : 1;
}
