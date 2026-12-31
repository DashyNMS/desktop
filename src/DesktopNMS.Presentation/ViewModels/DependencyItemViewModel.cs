using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;

namespace DesktopNMS.ViewModels;

/// <summary>A device named as another's parent or dependent, to click through to.</summary>
/// <param name="IsLast">No comma follows it.</param>
public sealed record DependencyLink(int DeviceId, string Name, DeviceState State, bool IsUnreachable, bool IsMissing, bool IsLast)
{
    public string TextInList => IsLast ? Name : Name + ",";

    public string AccessibleName => IsMissing ? $"{Name}, no longer in LibreNMS" : $"Show {Name}";
}

/// <summary>
/// One device on the Dependencies page and map (desktop#306, desktop#308).
/// Kept for as long as the device is there and brought up to date in place, so
/// a refresh doesn't lose what's selected.
/// </summary>
public sealed class DependencyItemViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _hasStatus;

    public DependencyItemViewModel(int deviceId) => DeviceId = deviceId;

    public int DeviceId { get; }

    public string Name { get; private set; } = string.Empty;

    public string Ip { get; private set; } = string.Empty;

    public string Location { get; private set; } = string.Empty;

    public DeviceState State { get; private set; }

    /// <summary>Down only because what it depends on is: shown as its own state, not as another fault.</summary>
    public bool IsUnreachable { get; private set; }

    public bool IsUp => State == DeviceState.Up;

    public bool IsDown => State == DeviceState.Down && !IsUnreachable;

    public bool IsMaintenance => State == DeviceState.Maintenance;

    public string StateText => IsUnreachable ? "Unreachable" : State.ToDisplayString();

    public string? StateToolTip => IsUnreachable ? "LibreNMS can't reach it, and everything it depends on is down" : null;

    /// <summary>Down first, then unreachable, for sorting the State column.</summary>
    public int StateOrder => IsDown ? 0 : IsUnreachable ? 1 : State switch
    {
        DeviceState.Maintenance => 2,
        DeviceState.Up => 3,
        _ => 4,
    };

    /// <summary>The last change of status, for the map to show happening.</summary>
    public DeviceStateChange? StateChange { get; private set; }

    public IReadOnlyList<DependencyLink> Parents { get; private set; } = [];

    public DependencyGaps Gaps { get; private set; }

    public bool HasParents => Parents.Count > 0;

    /// <summary>Others depend on it and it depends on nothing: where a tree starts, not something left undone.</summary>
    public bool IsRoot => !HasParents && BehindCount > 0;

    public bool HasNoParent => Gaps.HasFlag(DependencyGaps.NoParent);

    public bool IsInLoop => Gaps.HasFlag(DependencyGaps.InLoop);

    public bool HasBrokenParent => (Gaps & (DependencyGaps.DisabledParent | DependencyGaps.MissingParent)) != 0;

    /// <summary>Everything that depends on it, directly or through others.</summary>
    public int BehindCount { get; private set; }

    public string BehindText => BehindCount == 0 ? "–" : BehindCount.ToString("N0");

    /// <summary>The second line where it's drawn: what's wrong with it if anything is, otherwise what depends on it.</summary>
    public string CardText => IsUp && BehindCount > 0 ? $"{BehindCount:N0} behind it" : StateText;

    /// <summary>"dist-sw-01, up, 4 behind it".</summary>
    public string CardAccessibleName => $"{Name}, {StateText.ToLowerInvariant()}" + (BehindCount > 0 ? $", {BehindCount:N0} behind it" : string.Empty);

    /// <summary>"core-sw-01, core-sw-02", "Root" or "No parent": the column's text, and how it sorts and exports.</summary>
    public string ParentsText => HasParents ? string.Join(", ", Parents.Select(p => p.Name)) : IsRoot ? "Root" : "No parent";

    /// <summary>What's wrong with how it's set up, in the table's own column, or null.</summary>
    public string? ProblemText =>
        IsInLoop ? "In a loop"
        : Gaps.HasFlag(DependencyGaps.MissingParent) ? "Parent missing"
        : Gaps.HasFlag(DependencyGaps.DisabledParent) ? "Parent disabled"
        : null;

    public bool HasProblem => ProblemText is not null;

    /// <summary>What that means for its alerts.</summary>
    public string? ProblemHint =>
        IsInLoop ? "It depends on itself through other devices, so LibreNMS can't tell which one is at fault. Remove one of the parents to break the loop."
        : Gaps.HasFlag(DependencyGaps.MissingParent) ? "One of its parents is no longer in LibreNMS, or this account can't see it. Edit its parents to remove it."
        : Gaps.HasFlag(DependencyGaps.DisabledParent) ? "One of its parents is disabled. LibreNMS never counts a disabled device as down, so this device's alerts are always sent."
        : null;

    /// <summary>Ticked for a bulk change.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string SelectionAccessibleName => $"Select {Name}";

    public string OpenAccessibleName => $"Open {Name}";

    /// <summary>Everything a search box should match against, parents included.</summary>
    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Ip.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Parents.Any(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase));

    /// <returns>Whether anything shown changed.</returns>
    internal bool Refresh(IDependencies dependencies)
    {
        var device = dependencies.Find(DeviceId);
        var tree = dependencies.Tree;
        var before = (Name, Ip, Location, State, IsUnreachable, Gaps, BehindCount);
        var oldParents = Parents;

        Name = dependencies.NameOf(DeviceId);
        Ip = device?.Ip ?? string.Empty;
        Location = device?.Location ?? string.Empty;
        var state = dependencies.StateOf(DeviceId);
        StateChange = DeviceStateChange.Between(State, state, _hasStatus, StateChange);
        _hasStatus = true;
        State = state;
        IsUnreachable = dependencies.IsUnreachable(DeviceId);
        Gaps = tree.GapsOf(DeviceId);
        BehindCount = tree.DependentsOf(DeviceId).Count;
        Parents = Links(dependencies, tree.ParentsOf(DeviceId));

        var changed = before != (Name, Ip, Location, State, IsUnreachable, Gaps, BehindCount) || !oldParents.SequenceEqual(Parents);
        if (changed)
        {
            OnPropertyChanged(string.Empty);
        }

        return changed;
    }

    internal static IReadOnlyList<DependencyLink> Links(IDependencies dependencies, IEnumerable<int> deviceIds)
    {
        var named = deviceIds.Select(id => (Id: id, Name: dependencies.NameOf(id))).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return named.Select((d, i) => new DependencyLink(d.Id, d.Name, dependencies.StateOf(d.Id), dependencies.IsUnreachable(d.Id), dependencies.Find(d.Id) is null, i == named.Count - 1)).ToList();
    }

    /// <summary>
    /// Brings one screen's rows in line with the devices there are now.
    /// </summary>
    /// <returns>Whether any row was added, removed or changed.</returns>
    internal static bool Sync(Dictionary<int, DependencyItemViewModel> items, IDependencies dependencies)
    {
        var changed = false;
        foreach (var gone in items.Keys.Where(id => dependencies.Find(id) is null).ToList())
        {
            items.Remove(gone);
            changed = true;
        }

        foreach (var device in dependencies.Devices)
        {
            if (!items.TryGetValue(device.DeviceId, out var item))
            {
                items[device.DeviceId] = item = new DependencyItemViewModel(device.DeviceId);
                changed = true;
            }

            changed |= item.Refresh(dependencies);
        }

        return changed;
    }
}

/// <summary>How the dependency screens word what they share.</summary>
internal static class DependencyText
{
    public static string Devices(int count) => count == 1 ? "1 device" : $"{count:N0} devices";

    /// <summary>"4 devices behind it".</summary>
    public static string Behind(int count, string name = "it") => count == 0 ? $"Nothing behind {name}" : $"{Devices(count)} behind {name}";

    /// <summary>What wasn't saved and why, naming the first few devices.</summary>
    public static string Failures(IDependencies dependencies, ParentChangeResult result)
    {
        const int named = 3;
        var reasons = result.Failures.GroupBy(f => f.Message).Select(g =>
        {
            var names = g.Take(named).Select(f => dependencies.NameOf(f.DeviceId)).ToList();
            var others = g.Count() - names.Count;
            return string.Join(", ", names) + (others > 0 ? $" and {others:N0} more" : string.Empty) + ": " + g.Key;
        });
        var saved = result.Saved.Count > 0 ? $"Saved {result.Saved.Count:N0} of {result.Saved.Count + result.Failures.Count:N0}. " : string.Empty;
        return saved + string.Join(" ", reasons);
    }
}
