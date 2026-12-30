namespace DesktopNMS.Infrastructure;

/// <summary>What a row's tint says about it: the status colour it is drawn in.</summary>
public enum MotionTone
{
    Neutral,
    Ok,
    Warning,
    Critical,
    Maintenance,
}

/// <summary>What one refresh did to a list, by item.</summary>
public sealed class ListChange
{
    /// <summary>Items that weren't in the list before.</summary>
    public required IReadOnlySet<object> Added { get; init; }

    /// <summary>Items that have left it.</summary>
    public required IReadOnlySet<object> Removed { get; init; }

    /// <summary>Items that changed place among the others, as few as explain the new order.</summary>
    public required IReadOnlySet<object> Moved { get; init; }

    /// <summary>The rows to tint, and in what colour.</summary>
    public required IReadOnlyDictionary<object, MotionTone> Tints { get; init; }

    /// <summary>The colour for a moved row that has to be tinted because it couldn't slide.</summary>
    public required Func<object, MotionTone> ToneOf { get; init; }

    /// <summary>Whether rows open, close and slide, or stay where they are and are only tinted (the Devices list).</summary>
    public required bool MovesRows { get; init; }

    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Moved.Count == 0 && Tints.Count == 0;
}

/// <summary>
/// Tells a list's view what a refresh did to it (#832), which the collection's
/// own events can't: they look the same for new alerts, a search and a sort.
/// The view model brackets a change that came from LibreNMS in <see cref="Begin"/>,
/// so only those are animated.
/// </summary>
public sealed class ListMotion(Func<IEnumerable<object>> rows, Func<object, MotionTone> toneOf, bool movesRows = true)
{
    /// <summary>The list is about to change: the view remembers where its rows are.</summary>
    public event Action? Changing;

    /// <summary>The list has changed.</summary>
    public event Action<ListChange>? Changed;

    /// <summary>The person filtered, searched or sorted: whatever is moving stops where it was going.</summary>
    public event Action? Interrupted;

    public void Interrupt() => Interrupted?.Invoke();

    /// <summary>
    /// Brackets a change to the list; dispose it once the list has changed.
    /// <paramref name="live"/> is false for a first load, which isn't news.
    /// </summary>
    /// <param name="tints">Which rows to tint, given the items added; null tints those.</param>
    public IDisposable? Begin(bool live, Func<IReadOnlySet<object>, IReadOnlyDictionary<object, MotionTone>>? tints = null)
    {
        if (!live || Changed is null)
        {
            Interrupt();
            return null;
        }

        var before = rows().ToList();
        Changing?.Invoke();
        return new Scope(() => Finish(before, tints));
    }

    private void Finish(List<object> before, Func<IReadOnlySet<object>, IReadOnlyDictionary<object, MotionTone>>? tints)
    {
        var after = rows().ToList();
        var was = before.ToHashSet(ReferenceEqualityComparer.Instance);
        var added = after.Where(item => !was.Contains(item)).ToHashSet(ReferenceEqualityComparer.Instance);
        var removed = was;
        removed.ExceptWith(after);

        Changed?.Invoke(new ListChange
        {
            Added = added,
            Removed = removed,
            Moved = Moved(before, after),
            Tints = tints is null
                ? added.ToDictionary(item => item, toneOf, (IEqualityComparer<object>)ReferenceEqualityComparer.Instance)
                : tints(added),
            ToneOf = toneOf,
            MovesRows = movesRows,
        });
    }

    /// <summary>
    /// The items left over once the longest run still in its old order is set
    /// aside: one alert going to the top is one move, not everything else moving down.
    /// </summary>
    internal static IReadOnlySet<object> Moved(IReadOnlyList<object> before, IReadOnlyList<object> after)
    {
        var moved = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var places = new Dictionary<object, int>(before.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < before.Count; i++)
        {
            places[before[i]] = i;
        }

        var kept = after.Where(places.ContainsKey).ToList();
        var old = kept.ConvertAll(item => places[item]);
        if (old.Zip(old.Skip(1)).All(pair => pair.First < pair.Second))
        {
            return moved;
        }

        // Longest increasing subsequence: ends[k] is the smallest last place of a run of k + 1.
        var ends = new List<int>();
        var previous = new int[old.Count];
        for (var i = 0; i < old.Count; i++)
        {
            int low = 0, high = ends.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (old[ends[middle]] < old[i])
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            previous[i] = low > 0 ? ends[low - 1] : -1;
            if (low == ends.Count)
            {
                ends.Add(i);
            }
            else
            {
                ends[low] = i;
            }
        }

        moved.UnionWith(kept);
        for (var i = ends[^1]; i >= 0; i = previous[i])
        {
            moved.Remove(kept[i]);
        }

        return moved;
    }

    private sealed class Scope(Action finish) : IDisposable
    {
        private Action? _finish = finish;

        public void Dispose()
        {
            var pending = _finish;
            _finish = null;
            pending?.Invoke();
        }
    }
}
