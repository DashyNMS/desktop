using System.Collections.ObjectModel;
using System.Globalization;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;

namespace DesktopNMS.ViewModels;

/// <summary>How a poller group is doing (#882), worst first: the order its card is listed in.</summary>
public enum PollerGroupState
{
    /// <summary>Every poller that serves it has stopped reporting, so nothing polls its devices.</summary>
    Off,

    SomeSilent,

    /// <summary>None of its pollers is silent, but devices are overdue. That includes a group no poller says it serves.</summary>
    Overdue,

    /// <summary>No poller says it serves the group and no device is overdue, so there's nothing to judge it by.</summary>
    Unknown,

    Reporting,
}

/// <summary>A poller in a group's card. It stays through a refresh and takes the new figures, so its button keeps the keyboard focus.</summary>
public sealed class PollerGroupRowViewModel(PollerListItemViewModel item) : ObservableObject
{
    private PollerListItemViewModel _item = item;
    private bool _isSelected;

    public PollerListItemViewModel Item
    {
        get => _item;
        internal set
        {
            if (SetProperty(ref _item, value))
            {
                OnPropertyChanged(nameof(DevicesText));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string DevicesText => _item.Devices is { } count ? PollerGroupViewModel.Count(count, "device", "devices") : string.Empty;

    /// <summary>It's the one whose details the side pane shows, in every group it serves.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    /// <summary>For a screen reader, which has only this to tell the chosen row by.</summary>
    public string AccessibleName => IsSelected ? $"{_item.AccessibleName}, selected" : _item.AccessibleName;
}

/// <summary>An overdue device in a group's card, which stays through a refresh as a poller's row does.</summary>
public sealed class PollerGroupDeviceViewModel(DevicePollItemViewModel item) : ObservableObject
{
    private DevicePollItemViewModel _item = item;

    public DevicePollItemViewModel Item
    {
        get => _item;
        internal set
        {
            if (SetProperty(ref _item, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string AccessibleName => $"{_item.OpenName}, {_item.StatusText.ToLower(CultureInfo.CurrentCulture)}, last polled {_item.LastPolledText}";
}

/// <summary>
/// One card on Poller Status grouped by poller group (#882): the group's
/// pollers and overdue devices and, when every poller in it is off, putting
/// its devices into maintenance (#881). Works like Alerts'
/// <see cref="AlertRuleGroupViewModel"/>.
/// </summary>
public sealed class PollerGroupViewModel : ObservableObject
{
    private readonly PollerGroupMaintenance _maintenance;
    private PollerGroupMaintenanceRun? _run;
    private bool _isExpanded;
    private int _reporting;
    private int? _overdue;

    /// <param name="start">Asks how to put the group's devices into maintenance.</param>
    /// <param name="refresh">Reads alerts and devices again, after something here changed them.</param>
    internal PollerGroupViewModel(int id, PollerGroupMaintenance maintenance, Action<PollerGroupViewModel> start, Action refresh)
    {
        Id = id;
        _maintenance = maintenance;
        ToggleExpandedCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        StartMaintenanceCommand = new RelayCommand(() => start(this), () => CanStartMaintenance);
        StopAcknowledgingCommand = new RelayCommand(() => maintenance.StopAcknowledging(id));
        RetryCommand = new AsyncRelayCommand(async () =>
        {
            await _maintenance.RetryAsync(id).ConfigureAwait(true);
            refresh();
        });
    }

    public int Id { get; }

    public string Title { get; private set; } = string.Empty;

    public PollerGroupState State { get; private set; }

    /// <summary>"All pollers off", in words as well as a colour. Empty when no poller serves the group.</summary>
    public string StateText => State switch
    {
        PollerGroupState.Off => "All pollers off",
        PollerGroupState.SomeSilent => $"{Rows.Count - _reporting} not reporting",
        PollerGroupState.Overdue => "Devices overdue",
        PollerGroupState.Reporting => "All reporting",
        _ => string.Empty,
    };

    public bool HasState => StateText.Length > 0;

    public bool IsOff => State == PollerGroupState.Off;

    public bool IsWarning => State is PollerGroupState.SomeSilent or PollerGroupState.Overdue;

    public bool IsUp => State == PollerGroupState.Reporting;

    /// <summary>"0 of 1 poller reporting · 2 devices overdue". The overdue part is left out when the poller log can't be read.</summary>
    public string SummaryText
    {
        get
        {
            var pollers = Rows.Count == 0 ? "No poller says it serves this group" : $"{_reporting} of {Count(Rows.Count, "poller", "pollers")} reporting";
            return _overdue switch
            {
                null => pollers,
                0 => $"{pollers} · no devices overdue",
                { } count => $"{pollers} · {Count(count, "device", "devices")} overdue",
            };
        }
    }

    public ObservableCollection<PollerGroupRowViewModel> Rows { get; } = [];

    public ObservableCollection<PollerGroupDeviceViewModel> OverdueDevices { get; } = [];

    public bool HasOverdueDevices => OverdueDevices.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnPropertyChanged(nameof(ExpandAccessibleName));
            }
        }
    }

    public string ExpandAccessibleName => string.Join(", ",
        new[] { $"{(IsExpanded ? "Collapse" : "Expand")} {Title}", StateText, SummaryText, MaintenanceTitle }.Where(t => t.Length > 0));

    public RelayCommand ToggleExpandedCommand { get; }

    /// <summary>Only while every poller in the group is off, and not twice.</summary>
    public bool CanStartMaintenance => IsOff && _run is null;

    public RelayCommand StartMaintenanceCommand { get; }

    public string StartMaintenanceName => $"Put {Title}'s devices into maintenance";

    public bool IsInMaintenance => _run is not null;

    /// <summary>"In maintenance until 20:21", with the day when it isn't today.</summary>
    public string MaintenanceTitle
    {
        get
        {
            if (_run is not { } run)
            {
                return string.Empty;
            }

            var end = run.EndsAt.LocalDateTime;
            return $"In maintenance until {end.ToString(end.Date == DateTime.Today ? "t" : "ddd d MMM, HH:mm", CultureInfo.CurrentCulture)}";
        }
    }

    /// <summary>"2 of 2 devices · 2 alerts acknowledged · acknowledging new ones while DashyNMS is open".</summary>
    public string MaintenanceText
    {
        get
        {
            if (_run is not { } run)
            {
                return string.Empty;
            }

            var parts = new List<string> { $"{run.DeviceIds.Count - run.Failed.Count} of {Count(run.DeviceIds.Count, "device", "devices")}" };
            if (run.IsAcknowledging || run.Acknowledged.Count > 0)
            {
                parts.Add($"{Count(run.Acknowledged.Count, "alert", "alerts")} acknowledged");
                parts.Add(run.IsAcknowledging ? "acknowledging new ones while DashyNMS is open" : "not acknowledging new ones");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>What the last attempt to acknowledge ran into. It's tried again by itself.</summary>
    public string MaintenanceProblem => _run?.Problem is { } problem ? $"Some alerts couldn't be acknowledged: {problem}" : string.Empty;

    public bool HasMaintenanceProblem => MaintenanceProblem.Length > 0;

    public bool IsAcknowledging => _run?.IsAcknowledging == true;

    public RelayCommand StopAcknowledgingCommand { get; }

    public string StopAcknowledgingName => $"Stop acknowledging {Title}'s new alerts";

    /// <summary>"Not in maintenance: bristol-sw-01 (No answer)", naming only the first few of many.</summary>
    public string FailedText
    {
        get
        {
            const int Named = 5;
            if (_run is not { Failed: { Count: > 0 } failed })
            {
                return string.Empty;
            }

            var more = failed.Count > Named ? $", and {failed.Count - Named} more" : string.Empty;
            return "Not in maintenance: " + string.Join(", ", failed.Take(Named).Select(f => $"{f.Name} ({f.Reason.TrimEnd('.')})")) + more;
        }
    }

    public bool HasFailed => FailedText.Length > 0;

    public AsyncRelayCommand RetryCommand { get; }

    public string RetryName => $"Try {Title}'s devices that failed again";

    /// <summary>Brings the card in line with a refresh. It stays the same one, as do the rows still in it.</summary>
    internal void Update(string title, IReadOnlyList<PollerListItemViewModel> pollers, IReadOnlyList<DevicePollItemViewModel>? overdue, bool isOff)
    {
        var isNew = Title.Length == 0;
        Title = title;
        _reporting = pollers.Count(p => p.IsReporting);
        _overdue = overdue?.Count;

        var rows = Rows.ToDictionary(r => r.Item.Id);
        Rows.SyncTo(pollers.Select(p => Keep(rows.GetValueOrDefault(p.Id), r => r.Item = p) ?? new PollerGroupRowViewModel(p)).ToList());
        var devices = OverdueDevices.ToDictionary(d => d.Item.Hostname, StringComparer.OrdinalIgnoreCase);
        OverdueDevices.SyncTo((overdue ?? []).DistinctBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .Select(d => Keep(devices.GetValueOrDefault(d.Hostname), r => r.Item = d) ?? new PollerGroupDeviceViewModel(d)).ToList());

        State = isOff ? PollerGroupState.Off
            : _reporting < pollers.Count ? PollerGroupState.SomeSilent
            : _overdue > 0 ? PollerGroupState.Overdue
            : pollers.Count == 0 ? PollerGroupState.Unknown
            : PollerGroupState.Reporting;

        // Open when it first appears with something wrong; after that it's the reader's to open and close.
        if (isNew)
        {
            _isExpanded = State < PollerGroupState.Unknown;
        }

        UpdateMaintenance();
    }

    /// <summary>Shows the group's maintenance as it is now.</summary>
    internal void UpdateMaintenance()
    {
        _run = _maintenance.Find(Id);

        // Everything about a card hangs together, so all of it is raised.
        OnPropertyChanged(string.Empty);
        StartMaintenanceCommand.RaiseCanExecuteChanged();
    }

    internal static string Count(int count, string one, string many) => $"{count.ToString("N0", CultureInfo.CurrentCulture)} {(count == 1 ? one : many)}";

    private static T? Keep<T>(T? row, Action<T> update) where T : class
    {
        if (row is not null)
        {
            update(row);
        }

        return row;
    }
}
