using System.Globalization;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Which devices Poller Performance lists.</summary>
public enum DevicePollFilter
{
    All,

    /// <summary>LibreNMS counts them as unpolled: nothing for a fifth over its polling interval.</summary>
    Overdue,

    OnTime,

    /// <summary>LibreNMS leaves these out of its overdue list, so they'd otherwise pass for on time.</summary>
    NeverPolled,
}

/// <summary>
/// Server → Poller Performance (#49): when each device was last polled and how
/// long it took, so a slow device or one that's being missed stands out.
/// </summary>
public sealed class PollerPerformanceViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _devices;
    private readonly IWindowService _windows;

    private string _searchText = string.Empty;
    private DevicePollFilter _filter;
    private HashSet<int>? _groupIds;
    private string? _groupsText;

    public PollerPerformanceViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings,
        IDeviceCache devices, IWindowService windows, ILogger<PollerPerformanceViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _devices = devices;
        _windows = windows;

        DevicesView = new FilteredView(Devices)
        {
            Filter = Matches,
            Sort = FilteredView.ThenBy(
                FilteredView.By<DevicePollItemViewModel, int>(d => d.SortOrder),
                FilteredView.By<DevicePollItemViewModel, double>(d => d.TimeTakenSeconds ?? -1, descending: true),
                FilteredView.By<DevicePollItemViewModel, string>(d => d.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearGroupsCommand = new RelayCommand(() => SetGroups(null, null));
        Csv = new CsvExport("poller-performance", ["Polling", "Device", "Hostname", "Poller group", "Last polled", "Time taken (s)"],
            () => DevicesView.OfItems<DevicePollItemViewModel>().Select(d => CsvExport.Row(d.StatusText, d.Name, d.Hostname, d.PollerGroup,
                d.LastPolled?.ToString("yyyy-MM-dd HH:mm:ss"), d.TimeTakenSeconds?.ToString("0.###", CultureInfo.InvariantCulture))));
    }

    public BatchObservableCollection<DevicePollItemViewModel> Devices { get; } = new();

    /// <summary>Overdue and never-polled devices first, then the slowest.</summary>
    public FilteredView DevicesView { get; }

    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand ClearGroupsCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public DevicePollFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                OnPropertyChanged(nameof(ShowsAll));
                OnPropertyChanged(nameof(ShowsOverdue));
                OnPropertyChanged(nameof(ShowsOnTime));
                OnPropertyChanged(nameof(ShowsNeverPolled));
                OnPropertyChanged(nameof(HasNeverPolled));
                ApplyFilter();
            }
        }
    }

    public bool ShowsAll => _filter == DevicePollFilter.All;

    public bool ShowsOverdue => _filter == DevicePollFilter.Overdue;

    public bool ShowsOnTime => _filter == DevicePollFilter.OnTime;

    public bool ShowsNeverPolled => _filter == DevicePollFilter.NeverPolled;

    /// <summary>The poller groups the list is narrowed to, from a poller's link on Poller Status; null for every group.</summary>
    public string? GroupsText => _groupsText;

    public bool HasGroups => _groupIds is not null;

    public bool HasAnyFilterApplied => _filter != DevicePollFilter.All || HasGroups || !string.IsNullOrWhiteSpace(_searchText);

    // The chips count within the chosen groups, so each says how many rows it would show.
    public int AllCount => InGroups.Count();

    public int OverdueCount => InGroups.Count(d => d.State == DevicePollFilter.Overdue);

    public int OnTimeCount => InGroups.Count(d => d.State == DevicePollFilter.OnTime);

    public int NeverPolledCount => InGroups.Count(d => d.State == DevicePollFilter.NeverPolled);

    /// <summary>The chip is only there when it has something to show, or is the one in use.</summary>
    public bool HasNeverPolled => NeverPolledCount > 0 || ShowsNeverPolled;

    /// <summary>"23 devices · 4 overdue a poll · slowest took 48.2 s" - always the whole network, whatever the filters.</summary>
    public string SummaryText
    {
        get
        {
            if (Devices.Count == 0)
            {
                return "When each device was last polled, and how long it took";
            }

            var parts = new List<string> { Devices.Count == 1 ? "1 device" : $"{Devices.Count} devices" };
            var overdue = Devices.Count(d => d.State == DevicePollFilter.Overdue);
            parts.Add(overdue == 0 ? "none overdue a poll" : $"{overdue} overdue a poll");
            var never = Devices.Count(d => d.State == DevicePollFilter.NeverPolled);
            if (never > 0)
            {
                parts.Add($"{never} never polled");
            }

            if (Devices.Max(d => d.TimeTakenSeconds) is { } slowest)
            {
                parts.Add($"slowest took {PollerListItemViewModel.FormatDuration(slowest)}");
            }

            return string.Join(" · ", parts);
        }
    }

    protected override bool HasRows => Devices.Count > 0;

    /// <summary>LibreNMS has only listed this for other apps since 26.4.</summary>
    protected override PageProblem NotFoundProblem => PageProblem.ServerTooOld;

    private IEnumerable<DevicePollItemViewModel> InGroups => _groupIds is { } ids ? Devices.Where(d => ids.Contains(d.PollerGroupId)) : Devices;

    /// <summary>Narrows the list to a poller's overdue devices, from Poller Status.</summary>
    public void ShowOverdueIn(IReadOnlyCollection<int> groupIds, string groupsText)
    {
        // Poller Status may have refreshed since this page last did, and the two must agree.
        Invalidate();
        SearchText = string.Empty;
        SetGroups(groupIds, groupsText);
        Filter = DevicePollFilter.Overdue;
    }

    protected override async Task<Action> FetchAsync()
    {
        var log = _client.Pollers.ListDevicePollsAsync();
        var overdue = _client.Pollers.ListDevicePollsAsync(overdueOnly: true);

        // The log names devices by hostname alone; the device list is what
        // gives them the name style chosen in Settings and a page to open.
        var cache = _devices.EnsureCurrentAsync([]);
        await Task.WhenAll(log, overdue, cache).ConfigureAwait(true);

        var overdueHosts = overdue.Result.Select(d => d.Hostname).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = _devices.All
            .Where(d => !string.IsNullOrEmpty(d.Hostname))
            .GroupBy(d => d.Hostname!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var utc = Settings.Current.ServerTimestampsAreUtc;
        var style = Settings.Current.DeviceNameStyle;

        var items = log.Result
            .Select(poll => new DevicePollItemViewModel(poll, known.GetValueOrDefault(poll.Hostname), style,
                overdueHosts.Contains(poll.Hostname), utc, id => _windows.ShowDeviceDetail(id)))
            .ToList();

        return () =>
        {
            using (Devices.BeginBatch())
            {
                Devices.Clear();
                foreach (var item in items)
                {
                    Devices.Add(item);
                }
            }
        };
    }

    /// <summary>The filters go too: a poller group's id means another group on another server.</summary>
    protected override void Clear()
    {
        Devices.Clear();
        ClearFilters();
    }

    protected override void CompleteLoadState() => LoadState.CompleteLoad(Devices.Count, DevicesView.Count);

    protected override void RaiseCounts()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(OverdueCount));
        OnPropertyChanged(nameof(OnTimeCount));
        OnPropertyChanged(nameof(NeverPolledCount));
        OnPropertyChanged(nameof(HasNeverPolled));
    }

    private void ClearFilters()
    {
        SearchText = string.Empty;
        SetGroups(null, null);
        Filter = DevicePollFilter.All;
    }

    private void SetGroups(IReadOnlyCollection<int>? ids, string? text)
    {
        _groupIds = ids?.ToHashSet();
        _groupsText = text;
        OnPropertyChanged(nameof(GroupsText));
        OnPropertyChanged(nameof(HasGroups));
        RaiseCounts();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        DevicesView.Refresh();
        OnPropertyChanged(nameof(HasAnyFilterApplied));

        // Before the first load finishes the table is still loading, not empty.
        if (HasRows)
        {
            LoadState.UpdateVisibleCount(DevicesView.Count);
        }
    }

    private bool Matches(object item)
    {
        if (item is not DevicePollItemViewModel device
            || (_filter != DevicePollFilter.All && device.State != _filter)
            || (_groupIds is { } ids && !ids.Contains(device.PollerGroupId)))
        {
            return false;
        }

        var search = _searchText.Trim();
        return search.Length == 0
            || device.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || device.Hostname.Contains(search, StringComparison.OrdinalIgnoreCase)
            || device.PollerGroup.Contains(search, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>One device's last poll, as it was when the list loaded.</summary>
public sealed class DevicePollItemViewModel
{
    /// <param name="device">The device in the app's own list, or null when it isn't in it yet.</param>
    public DevicePollItemViewModel(DevicePoll poll, Device? device, DeviceNameStyle style, bool isOverdue, bool serverTimestampsAreUtc, Action<int> open)
    {
        Hostname = poll.Hostname;
        Name = device is not null ? style.Resolve(device, poll.Hostname) : string.IsNullOrWhiteSpace(poll.DisplayName) ? poll.Hostname : poll.DisplayName;
        PollerGroup = string.IsNullOrWhiteSpace(poll.PollerGroup) ? "General" : poll.PollerGroup;
        PollerGroupId = poll.PollerGroupId;
        State = poll.LastPolled is null ? DevicePollFilter.NeverPolled : isOverdue ? DevicePollFilter.Overdue : DevicePollFilter.OnTime;
        LastPolled = ServerTime.ToLocal(poll.LastPolled, serverTimestampsAreUtc);
        LastPolledText = poll.LastPolled is { } last ? TrayStatus.FormatAgo(ServerTime.Age(last, serverTimestampsAreUtc)) : "Never";

        // LibreNMS sends 0 for a device it has never polled; it didn't take no time.
        TimeTakenSeconds = poll.LastPolled is null ? null : poll.TimeTakenSeconds;
        OpenCommand = new RelayCommand(() => open(device!.DeviceId), () => device is not null);
    }

    public string Hostname { get; }

    public string Name { get; }

    public string PollerGroup { get; }

    public int PollerGroupId { get; }

    public DevicePollFilter State { get; }

    public bool IsOnTime => State == DevicePollFilter.OnTime;

    public bool IsOverdue => State == DevicePollFilter.Overdue;

    public bool IsNeverPolled => State == DevicePollFilter.NeverPolled;

    public string StatusText => State switch
    {
        DevicePollFilter.Overdue => "Overdue",
        DevicePollFilter.NeverPolled => "Never polled",
        _ => "On time",
    };

    /// <summary>Overdue, then never polled, then on time: also how the Polling column sorts.</summary>
    public int SortOrder => State switch
    {
        DevicePollFilter.Overdue => 0,
        DevicePollFilter.NeverPolled => 1,
        _ => 2,
    };

    public DateTime? LastPolled { get; }

    public string LastPolledText { get; }

    public string LastPolledToolTip => LastPolled is { } at ? at.ToString("f", CultureInfo.CurrentCulture) : "LibreNMS has never polled this device";

    public double? TimeTakenSeconds { get; }

    public string TimeTakenText => TimeTakenSeconds is { } seconds ? PollerListItemViewModel.FormatDuration(seconds) : "–";

    public RelayCommand OpenCommand { get; }

    public string OpenName => $"Open {Name}";
}
