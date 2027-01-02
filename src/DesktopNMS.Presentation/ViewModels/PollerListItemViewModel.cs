using System.Globalization;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Models;

namespace DesktopNMS.ViewModels;

/// <summary>
/// One poller on Server → Poller Status (#49), as it was when the list loaded:
/// its state and its "19m ago" are worked out once, together, so a row never
/// says Reporting beside an age that says otherwise. What this kind of poller
/// doesn't report is an en dash, never a zero.
/// </summary>
public sealed class PollerListItemViewModel
{
    private const string Unknown = "–";

    /// <param name="groupNames">Poller group names by id; a group that isn't in it is shown by its id.</param>
    /// <param name="overdue">Overdue devices in its groups, or null when that isn't known.</param>
    public PollerListItemViewModel(Poller poller, IReadOnlyDictionary<int, string> groupNames, int? overdue, bool serverTimestampsAreUtc)
    {
        Id = poller.Id;
        Name = poller.Name;
        IsPrimary = poller.IsMaster;
        IsClusterNode = poller.IsClusterNode;
        IsReporting = poller.IsReporting(serverTimestampsAreUtc);
        GroupIds = poller.GroupIds;
        Overdue = overdue;

        LastContact = ServerTime.ToLocal(poller.LastContact, serverTimestampsAreUtc);
        Age = poller.LastContact is { } last ? ServerTime.Age(last, serverTimestampsAreUtc) : null;
        Interval = poller.Interval;

        GroupsText = GroupIds.Count == 0 ? Unknown : string.Join(", ", GroupIds.Select(id => GroupName(id, groupNames)));
        VersionText = string.IsNullOrWhiteSpace(poller.Version) ? Unknown : poller.Version;

        var polling = poller.PollingJob;
        Devices = polling?.Devices ?? poller.Devices;
        Pending = polling?.Pending;
        Load = polling?.Load;
        TimeTakenText = poller.TimeTakenSeconds is { } taken ? FormatDuration(taken) : Unknown;
        Jobs = (poller.Jobs ?? []).Select(job => new PollerJobItemViewModel(job)).ToList();
    }

    public int Id { get; }

    public string Name { get; }

    /// <summary>The node that hands out the cluster's maintenance work.</summary>
    public bool IsPrimary { get; }

    public bool IsClusterNode { get; }

    public bool IsPlainPoller => !IsClusterNode;

    public bool IsReporting { get; }

    public string StatusText => IsReporting ? "Reporting" : "Not reporting";

    public IReadOnlyList<int> GroupIds { get; }

    public string GroupsText { get; }

    public string VersionText { get; }

    public DateTime? LastContact { get; }

    public TimeSpan? Age { get; }

    public TimeSpan Interval { get; }

    public string LastContactText => Age is { } age ? TrayStatus.FormatAgo(age) : "Never";

    public string LastContactToolTip => LastContact is { } at
        ? $"Last heard from {at.ToString("f", CultureInfo.CurrentCulture)}"
        : "LibreNMS has never heard from this poller";

    /// <summary>Devices it polled in its last run or interval.</summary>
    public int? Devices { get; }

    public string DevicesText => Devices?.ToString(CultureInfo.CurrentCulture) ?? Unknown;

    /// <summary>Devices still waiting to be polled when it last reported.</summary>
    public int? Pending { get; }

    public string PendingText => Pending?.ToString(CultureInfo.CurrentCulture) ?? Unknown;

    public double? Load { get; }

    public string LoadText => FormatLoad(Load);

    public string TimeTakenText { get; }

    public IReadOnlyList<PollerJobItemViewModel> Jobs { get; }

    public bool HasJobs => Jobs.Count > 0;

    /// <summary>A queue worker: it shares the cluster's queues, so LibreNMS has no figures for it alone.</summary>
    public bool HasNoFigures => IsClusterNode && !HasJobs;

    /// <summary>What's wrong and what it means, or null when nothing is.</summary>
    public string? Notice
    {
        get
        {
            if (!IsReporting)
            {
                var silence = Age is { } age
                    ? $"Not heard from for {FormatMinutes(age)}. It should report every {FormatMinutes(Interval)}."
                    : "LibreNMS has never heard from this poller.";
                return IsClusterNode && GroupIds.Count > 0
                    ? $"{silence} Unless another poller serves {GroupsText}, devices there aren't being polled."
                    : silence;
            }

            return Load is >= 1
                ? "Polling needs more time than its workers have in an interval, so devices will be polled late. Give it more workers, or move devices to another poller."
                : null;
        }
    }

    public bool HasNotice => Notice is not null;

    public int? Overdue { get; }

    /// <summary>Only a cluster node says which groups it serves, so only for one can the overdue devices be its own.</summary>
    public bool ShowOverdue => IsClusterNode && Overdue > 0;

    public string OverdueText => Overdue == 1 ? "Show its 1 overdue device" : $"Show its {Overdue} overdue devices";

    public string AccessibleName => $"{Name}, {StatusText}, last contact {LastContactText}";

    internal static string GroupName(int id, IReadOnlyDictionary<int, string> names)
        => names.TryGetValue(id, out var name) ? name : id == 0 ? "General" : $"Group {id}";

    /// <summary>"48.2 s", or "2 min 5 s" from a minute up.</summary>
    internal static string FormatDuration(double seconds)
    {
        if (seconds < 59.95)
        {
            return seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";
        }

        var whole = TimeSpan.FromSeconds(Math.Round(seconds));
        return whole.TotalHours >= 1
            ? $"{(int)whole.TotalHours} h {whole.Minutes} min"
            : $"{whole.Minutes} min {whole.Seconds} s";
    }

    internal static string FormatLoad(double? load)
        => load is { } share ? Math.Round(share * 100).ToString("0", CultureInfo.CurrentCulture) + "%" : Unknown;

    /// <summary>"19 minutes", "3 hours", "2 days" - whole units, for a sentence.</summary>
    private static string FormatMinutes(TimeSpan span)
    {
        var (value, unit) = span switch
        {
            { TotalMinutes: < 1 } => ((int)span.TotalSeconds, "second"),
            { TotalHours: < 1 } => ((int)span.TotalMinutes, "minute"),
            { TotalDays: < 2 } => ((int)span.TotalHours, "hour"),
            _ => ((int)span.TotalDays, "day"),
        };
        return value == 1 ? $"1 {unit}" : $"{value} {unit}s";
    }
}

/// <summary>One kind of work a poller did in its last interval.</summary>
public sealed class PollerJobItemViewModel(PollerJob job)
{
    /// <summary>LibreNMS's own name for the job, in words where we know it.</summary>
    public string Name { get; } = job.Type.ToLowerInvariant() switch
    {
        "poller" => "Polling",
        "discovery" => "Discovery",
        "services" => "Services",
        "alerting" => "Alerting",
        "billing" => "Billing",
        "ping" => "Ping",
        _ => job.Type,
    };

    public string DevicesText { get; } = job.Devices.ToString(CultureInfo.CurrentCulture);

    public string PendingText { get; } = job.Pending.ToString(CultureInfo.CurrentCulture);

    public string WorkersText { get; } = job.Workers.ToString(CultureInfo.CurrentCulture);

    public string LoadText { get; } = PollerListItemViewModel.FormatLoad(job.Load);
}
