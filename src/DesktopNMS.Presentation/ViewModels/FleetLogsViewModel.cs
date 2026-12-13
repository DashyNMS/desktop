using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DesktopNMS.Core;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Logs;
using DesktopNMS.Core.Models;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>A choice in the Logs tab's Device filter: one device, or (null) every device.</summary>
public sealed record LogDeviceOption(int? DeviceId, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A choice in the Logs tab's Time filter. LibreNMS can't ask by time, so it narrows what's loaded.</summary>
public sealed record LogRangeOption(string Label, TimeSpan? Span)
{
    public override string ToString() => Label;
}

/// <summary>A choice in the alert log's State filter: one state, or (null) every state.</summary>
public sealed record LogStateOption(AlertState? State, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One event log row on the Logs tab.</summary>
public sealed class FleetEventRow
{
    public FleetEventRow(EventLogEntry entry, string device, DateTime? local)
    {
        Entry = entry;
        DeviceName = device;
        Local = local;
    }

    public EventLogEntry Entry { get; }

    public DateTime? Local { get; }

    public string TimeText => Local?.ToString("dd MMM HH:mm:ss", CultureInfo.CurrentCulture) ?? "-";

    public string DeviceName { get; }

    public string TypeText => string.IsNullOrWhiteSpace(Entry.Type) ? "-" : Entry.Type!;

    public string Message => string.IsNullOrWhiteSpace(Entry.Message) ? "-" : Entry.Message!;

    public string Username => string.IsNullOrWhiteSpace(Entry.Username) ? "-" : Entry.Username!;
}

/// <summary>One alert log row on the Logs tab.</summary>
public sealed class FleetAlertRow : ObservableObject
{
    private static readonly HashSet<string> NoisyExactFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id",
        "oid",
        "index",
        "device_id",
        "port_id",
        "ifindex",
        "entphysicalindex",
        "sensor_id",
        "processor_id",
        "mempool_id",
        "storage_id",
        "component_id",
        "bill_id",
        "bgppeer_id",
        "service_id",
        "application_id",
        "alert_id",
        "rule_id",
        "hostname",
        "sysname",
        "os",
        "type",
        "status_reason",
        "ignore",
        "disabled",
        "deleted",
    };

    private static readonly string[] NoisyFieldSuffixes =
    {
        "_id",
        "_oid",
        "_oid_num",
        "_index",
        "_ifindex",
        "_prev",
        "_prev_time",
        "_polled",
        "_descr",
        "_desc",
        "_name",
        "_type",
        "_class",
        "_precision",
        "_divisor",
        "_multiplier",
        "_limit",
        "_limit_low",
        "_limit_warn",
        "_limit_low_warn",
        "_custom",
        "_alias",
    };

    private static readonly string[] PreferredKeyTokens =
    {
        "usage",
        "perc",
        "current",
        "status",
        "state",
        "rate",
        "error",
        "temp",
        "value",
        "avail",
        "free",
        "used",
        "loss",
        "latency",
        "uptime",
        "load",
    };

    private readonly AlertDetail _detail;
    private readonly Action<int, bool>? _onExpandedChanged;
    private bool _isExpanded;
    private RelayCommand? _toggleExpandedCommand;

    public FleetAlertRow(
        AlertLogEntry entry,
        string device,
        DateTime? local,
        AlertRule? rule,
        IReadOnlySet<string>? conditionFields = null,
        bool isExpanded = false,
        Action<int, bool>? onExpandedChanged = null)
    {
        Entry = entry;
        DeviceName = device;
        Local = local;
        RuleName = rule?.Name ?? $"Rule {entry.RuleId}";
        Severity = rule?.Severity ?? AlertSeverity.Unknown;
        _detail = AlertFaultParser.Parse(entry, conditionFields);
        _isExpanded = isExpanded && _detail.HasFaults;
        _onExpandedChanged = onExpandedChanged;
        DetailText = FormatSummary(_detail);
    }

    public AlertLogEntry Entry { get; }

    public DateTime? Local { get; }

    public string TimeText => Local?.ToString("dd MMM HH:mm:ss", CultureInfo.CurrentCulture) ?? "-";

    public string DeviceName { get; }

    public string RuleName { get; }

    public AlertSeverity Severity { get; }

    public string SeverityText => Severity == AlertSeverity.Unknown ? "-" : Severity.ToDisplayString();

    /// <summary>Full rule name and severity for the Rule cell tooltip (#677).</summary>
    public string RuleTooltip => Severity == AlertSeverity.Unknown ? RuleName : $"{RuleName} ({SeverityText})";

    public AlertState State => Entry.State;

    public string StateText => State == AlertState.Active ? "Alerted" : State.ToDisplayString();

    /// <summary>Semantic tag flags for the State pill (#677).</summary>
    public bool IsAlertedState => State is AlertState.Active or AlertState.Worse;

    public bool IsRecoveredState => State is AlertState.Recovered or AlertState.Better;

    public bool IsAcknowledgedState => State == AlertState.Acknowledged;

    /// <summary>Compact key-value summary for the Detail column (e.g. "Eth1/12 · ifInErrors_rate = 18"); raw fields show on expand (#677).</summary>
    public string DetailText { get; }

    /// <summary>Display text for the Detail cell, showing an en-dash when LibreNMS recorded no fault detail.</summary>
    public string DetailDisplayText => string.IsNullOrEmpty(DetailText) ? "–" : DetailText;

    /// <summary>Tooltip for the Detail cell; null when empty so blank rows do not show an empty tooltip.</summary>
    public string? DetailTooltip => string.IsNullOrEmpty(DetailText) ? null : DetailText;

    public bool HasDetail => _detail.HasFaults;

    public bool RuleConditionKnown => _detail.RuleConditionKnown;

    /// <summary>True when the expanded raw view shows all recorded fields because the rule condition could not be read.</summary>
    public bool ShowUnknownConditionNote => HasDetail && !RuleConditionKnown;

    public IReadOnlyList<AlertFault> Faults => _detail.Faults;

    /// <summary>Whether this row's raw detail drawer is currently expanded (#677).</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            var next = value && HasDetail;
            if (SetProperty(ref _isExpanded, next))
            {
                OnPropertyChanged(nameof(ExpandAccessibleName));
                OnPropertyChanged(nameof(ExpandToolTip));
                _onExpandedChanged?.Invoke(Entry.Id, next);
            }
        }
    }

    public RelayCommand ToggleExpandedCommand =>
        _toggleExpandedCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded, () => HasDetail);

    public string ExpandAccessibleName => IsExpanded
        ? $"Hide raw detail for {RuleName} on {DeviceName}"
        : $"Show raw detail for {RuleName} on {DeviceName}";

    public string ExpandToolTip => IsExpanded ? "Hide raw detail" : "Show raw detail";

    /// <summary>Matches against the device, rule, summary, and any raw fault field name or value.</summary>
    public bool MatchesSearch(string search)
    {
        if (DeviceName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || RuleName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || DetailText.Contains(search, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var fault in _detail.Faults)
        {
            if (fault.Title.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var field in fault.Fields)
            {
                if (field.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || field.Value.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static string FormatSummary(AlertDetail detail)
    {
        if (!detail.HasFaults)
        {
            return string.Empty;
        }

        var fault = detail.Faults[0];
        var keyFields = SelectSummaryFields(detail, fault);
        var parts = new List<string>(3);

        if (!string.IsNullOrWhiteSpace(fault.Title))
        {
            parts.Add(fault.Title);
        }

        foreach (var field in keyFields)
        {
            if (!string.IsNullOrWhiteSpace(fault.Title)
                && string.Equals(field.Value, fault.Title, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            parts.Add($"{field.Name} = {field.Value}");
        }

        if (parts.Count == 0 && fault.Fields.Count > 0)
        {
            // Never leak a raw ID/OID/index into the one-line summary; point to the inline drawer instead.
            parts.Add("Expand for raw detail");
        }

        var summary = string.Join(" · ", parts);
        if (detail.Faults.Count > 1)
        {
            summary += $" (+{detail.Faults.Count - 1} more)";
        }

        return summary;
    }

    private static IReadOnlyList<AlertFaultField> SelectSummaryFields(AlertDetail detail, AlertFault fault)
    {
        // AlertFaultParser puts every field into PrimaryFields when RuleConditionKnown is false,
        // so only trust PrimaryFields directly when the rule's condition columns were known (#677).
        if (detail.RuleConditionKnown && fault.PrimaryFields.Count > 0)
        {
            var cleanTriggers = fault.PrimaryFields
                .Where(f => !IsNoisyRawField(f))
                .Take(2)
                .ToList();
            if (cleanTriggers.Count > 0)
            {
                return cleanTriggers;
            }
        }

        var candidates = fault.Fields
            .Where(f => !IsNoisyRawField(f))
            .ToList();

        if (candidates.Count == 0)
        {
            return Array.Empty<AlertFaultField>();
        }

        var preferred = candidates
            .Where(f => IsPreferredKeyField(f.Name))
            .Take(2)
            .ToList();

        return preferred.Count > 0 ? preferred : candidates.Take(2).ToList();
    }

    private static bool IsNoisyRawField(AlertFaultField field)
    {
        if (string.IsNullOrWhiteSpace(field.Name))
        {
            return true;
        }

        if (NoisyExactFieldNames.Contains(field.Name))
        {
            return true;
        }

        foreach (var suffix in NoisyFieldSuffixes)
        {
            if (field.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return LooksLikeOid(field.Value);
    }

    private static bool IsPreferredKeyField(string name)
    {
        var segments = name.Split(new[] { '_', '-', ' ', '.' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            foreach (var token in PreferredKeyTokens)
            {
                if (string.Equals(segment, token, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, token + "s", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool LooksLikeOid(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.StartsWith(".1.3.6.1.", StringComparison.Ordinal)
            || trimmed.StartsWith("1.3.6.1.", StringComparison.Ordinal);
    }
}

/// <summary>
/// The Logs tab's Event log and Alert log (#287): LibreNMS's logs for every
/// device, as DashyNMS Mobile's Logs page has them. The API filters by device
/// but not by type, state, text or time, so the Device filter asks the server
/// and the rest narrow what's loaded - a type or a search fetches a bigger
/// page first (Core's <see cref="EventLogFeed"/>), so a rare type isn't lost.
/// "Load more" asks for a bigger page, as the endpoints have no offset.
/// </summary>
public sealed class FleetLogsViewModel : ObservableObject
{
    internal const int PageSize = 100;
    internal const int MaxEntries = 1000;

    private const string AnyType = "Any type";

    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _devices;
    private readonly ISettingsStore _settings;
    private readonly IWindowService _windows;
    private readonly ILogger _logger;
    private readonly IAlertRuleCache? _ruleCache;
    private readonly IUiTimer _autoUpdateTimer;
    private readonly Dictionary<int, IReadOnlySet<string>> _ruleConditionFields = new();
    private readonly HashSet<int> _expandedAlertIds = new();
    private bool _isActive;
    private bool _autoUpdate = true;
    private bool _isUpdating;
    private GraylogIntervalOption _selectedAutoUpdateInterval = GraylogIntervalOption.All[1];
    private DateTimeOffset? _eventsUpdated;
    private DateTimeOffset? _alertsUpdated;
    private string? _updateError;

    private IReadOnlyList<EventLogEntry> _events = Array.Empty<EventLogEntry>();
    private IReadOnlyList<AlertLogEntry> _alerts = Array.Empty<AlertLogEntry>();
    private IReadOnlyDictionary<int, AlertRule> _rules = new Dictionary<int, AlertRule>();
    private CancellationTokenSource? _loadCts;
    private bool _showingEventLog = true;
    private int _eventLimit = PageSize;
    private int _alertLimit = PageSize;
    private bool _eventsLoaded;
    private bool _alertsLoaded;
    private bool _eventsExhausted;
    private bool _alertsExhausted;
    private bool _isLoading;
    private bool _isLoadingMore;
    private string? _errorMessage;
    private string _searchText = string.Empty;
    private LogDeviceOption _selectedDevice;
    private string _selectedType = AnyType;
    private LogStateOption _selectedState;
    private LogRangeOption _selectedRange;
    private FleetEventRow? _selectedEvent;
    private FleetAlertRow? _selectedAlert;

    public FleetLogsViewModel(
        ILibreNmsClient client,
        IDeviceCache devices,
        ISettingsStore settings,
        IWindowService windows,
        ILogger logger,
        IAlertRuleCache? ruleCache = null)
        : this(client, devices, settings, windows, logger, UiThread.CreateTimer(TimeSpan.FromSeconds(30)), ruleCache)
    {
    }

    internal FleetLogsViewModel(
        ILibreNmsClient client,
        IDeviceCache devices,
        ISettingsStore settings,
        IWindowService windows,
        ILogger logger,
        IUiTimer autoUpdateTimer,
        IAlertRuleCache? ruleCache = null)
    {
        _client = client;
        _devices = devices;
        _settings = settings;
        _windows = windows;
        _logger = logger;
        _ruleCache = ruleCache;
        _autoUpdateTimer = autoUpdateTimer;
        _autoUpdateTimer.Tick += OnAutoUpdateTick;

        _selectedDevice = AllDevices;
        DeviceOptions.Add(AllDevices);
        TypeOptions.Add(AnyType);
        _selectedState = StateOptions[0];
        _selectedRange = RangeOptions[0];

        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(reset: false), () => !IsLoading);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync, () => CanLoadMore);
        ClearFiltersCommand = new RelayCommand(ClearFilters, () => HasActiveFilters);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty, () => HasSearchFilter);
        ClearDeviceFilterCommand = new RelayCommand(() => SelectedDevice = AllDevices, () => HasDeviceFilter);
        ClearTypeFilterCommand = new RelayCommand(() => SelectedType = AnyType, () => HasTypeFilter);
        ClearStateFilterCommand = new RelayCommand(() => SelectedState = StateOptions[0], () => HasStateFilter);
        ClearRangeFilterCommand = new RelayCommand(() => SelectedRange = RangeOptions[0], () => HasRangeFilter);
        SelectAutoUpdateIntervalCommand = new RelayCommand(p =>
        {
            if (p is GraylogIntervalOption option)
            {
                SelectedAutoUpdateInterval = option;
            }
        });
        OpenSelectedCommand = new RelayCommand(OpenSelected);
        ShowEventLogCommand = new RelayCommand(() => ShowingEventLog = true);
        ShowAlertLogCommand = new RelayCommand(() => ShowingEventLog = false);

        EventsCsv = new CsvExport(
            "event-log",
            new[] { "Time", "Device", "Type", "Message", "User" },
            () => Events.Select(e => CsvExport.Row(e.TimeText, e.DeviceName, e.TypeText, e.Message, e.Username)));
        AlertsCsv = new CsvExport(
            "alert-log",
            new[] { "Time", "Device", "Rule", "Severity", "State", "Detail" },
            () => Alerts.Select(a => CsvExport.Row(a.TimeText, a.DeviceName, a.RuleName, a.SeverityText, a.StateText, a.DetailText)));
    }

    private static LogDeviceOption AllDevices { get; } = new(null, "All devices");

    public static IReadOnlyList<LogRangeOption> RangeOptions { get; } = new[]
    {
        new LogRangeOption("Any time", null),
        new LogRangeOption("Last hour", TimeSpan.FromHours(1)),
        new LogRangeOption("Last 24 hours", TimeSpan.FromDays(1)),
        new LogRangeOption("Last 7 days", TimeSpan.FromDays(7)),
    };

    /// <summary>Worst first, as mobile's State chip.</summary>
    public static IReadOnlyList<LogStateOption> StateOptions { get; } = new[]
    {
        new LogStateOption(null, "Any state"),
        new LogStateOption(AlertState.Active, "Alerted"),
        new LogStateOption(AlertState.Worse, AlertState.Worse.ToDisplayString()),
        new LogStateOption(AlertState.Better, AlertState.Better.ToDisplayString()),
        new LogStateOption(AlertState.Acknowledged, AlertState.Acknowledged.ToDisplayString()),
        new LogStateOption(AlertState.Recovered, AlertState.Recovered.ToDisplayString()),
    };

    public ObservableCollection<FleetEventRow> Events { get; } = new();

    public ObservableCollection<FleetAlertRow> Alerts { get; } = new();

    public ObservableCollection<LogDeviceOption> DeviceOptions { get; } = new();

    /// <summary>"Any type", then every type in what's loaded.</summary>
    public ObservableCollection<string> TypeOptions { get; } = new();

    public CsvExport EventsCsv { get; }

    public CsvExport AlertsCsv { get; }

    /// <summary>The CSV export for whichever log is currently visible.</summary>
    public CsvExport CurrentCsv => ShowingEventLog ? EventsCsv : AlertsCsv;

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Shared by the two LibreNMS logs; preferences last for this session.</summary>
    public bool AutoUpdate
    {
        get => _autoUpdate;
        set
        {
            if (SetProperty(ref _autoUpdate, value))
            {
                OnPropertyChanged(nameof(IsPaused));
                OnPropertyChanged(nameof(AutoUpdateIntervalAccessibleName));
                UpdateTimer();
                if (value && _isActive) _ = LoadAsync(reset: false, silent: true);
            }
        }
    }

    /// <summary>Inverse of <see cref="AutoUpdate"/> for the Live / Paused segmented control (#676).</summary>
    public bool IsPaused
    {
        get => !_autoUpdate;
        set => AutoUpdate = !value;
    }

    public IReadOnlyList<GraylogIntervalOption> AutoUpdateIntervalOptions => GraylogIntervalOption.All;

    public GraylogIntervalOption SelectedAutoUpdateInterval
    {
        get => _selectedAutoUpdateInterval;
        set
        {
            if (value is not null && AutoUpdateIntervalOptions.Contains(value)
                && SetProperty(ref _selectedAutoUpdateInterval, value))
            {
                _autoUpdateTimer.Interval = TimeSpan.FromSeconds(value.Seconds);
                OnPropertyChanged(nameof(AutoUpdateIntervalShortText));
                OnPropertyChanged(nameof(AutoUpdateIntervalAccessibleName));
            }
        }
    }

    /// <summary>Compact cadence label beside the Live / Paused control (e.g. "every 30 s").</summary>
    public string AutoUpdateIntervalShortText => FormatShortInterval(_selectedAutoUpdateInterval.Seconds);

    /// <summary>Screen-reader name for the cadence picker button.</summary>
    public string AutoUpdateIntervalAccessibleName => $"Auto-update interval, {_selectedAutoUpdateInterval.Label}";

    public RelayCommand SelectAutoUpdateIntervalCommand { get; }

    private static string FormatShortInterval(int seconds) => seconds switch
    {
        < 60 => $"every {seconds} s",
        60 => "every 1 min",
        _ => $"every {seconds / 60} min",
    };

    /// <summary>Failures leave the last good rows visible and say when they were read.</summary>
    public string LastUpdatedText
    {
        get
        {
            var updated = ShowingEventLog ? _eventsUpdated : _alertsUpdated;
            var time = updated?.ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
            return _updateError is not null
                ? $"{_updateError} - showing entries from {time ?? "the last refresh"}."
                : time is null ? string.Empty : $"Updated {time}";
        }
    }

    public AsyncRelayCommand LoadMoreCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand ClearSearchCommand { get; }

    public RelayCommand ClearDeviceFilterCommand { get; }

    public RelayCommand ClearTypeFilterCommand { get; }

    public RelayCommand ClearStateFilterCommand { get; }

    public RelayCommand ClearRangeFilterCommand { get; }

    /// <summary>A row double-clicked: that device's event log or alert history in Device Details.</summary>
    public RelayCommand OpenSelectedCommand { get; }

    public RelayCommand ShowEventLogCommand { get; }

    public RelayCommand ShowAlertLogCommand { get; }

    public bool ShowingEventLog
    {
        get => _showingEventLog;
        set
        {
            if (SetProperty(ref _showingEventLog, value))
            {
                OnPropertyChanged(nameof(ShowingAlertLog));
                OnPropertyChanged(nameof(CurrentCsv));
                OnPropertyChanged(nameof(SearchPlaceholder));
                OnPropertyChanged(nameof(CanLoadMore));
                OnPropertyChanged(nameof(EmptyText));
                OnPropertyChanged(nameof(ShowsEmpty));
                OnPropertyChanged(nameof(CountText));
                RaiseFilterStateChanged();
                _updateError = null;
                OnPropertyChanged(nameof(LastUpdatedText));
                LoadMoreCommand.RaiseCanExecuteChanged();
                if (!(value ? _eventsLoaded : _alertsLoaded))
                {
                    _ = LoadAsync(reset: false);
                }
            }
        }
    }

    public bool ShowingAlertLog
    {
        get => !_showingEventLog;
        set => ShowingEventLog = !value;
    }

    /// <summary>Placeholder for the shared search box, tailored to the active log.</summary>
    public string SearchPlaceholder => ShowingEventLog ? "Search messages" : "Search alerts";

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                FiltersChanged(refetchEvents: true);
            }
        }
    }

    public LogDeviceOption SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (value is not null && SetProperty(ref _selectedDevice, value))
            {
                RaiseFilterStateChanged();
                _ = LoadAsync(reset: true);
            }
        }
    }

    public string SelectedType
    {
        get => _selectedType;
        set
        {
            if (value is not null && SetProperty(ref _selectedType, value))
            {
                FiltersChanged(refetchEvents: true);
            }
        }
    }

    public LogStateOption SelectedState
    {
        get => _selectedState;
        set
        {
            if (value is not null && SetProperty(ref _selectedState, value))
            {
                FiltersChanged(refetchEvents: false);
            }
        }
    }

    public LogRangeOption SelectedRange
    {
        get => _selectedRange;
        set
        {
            if (value is not null && SetProperty(ref _selectedRange, value))
            {
                FiltersChanged(refetchEvents: false);
            }
        }
    }

    public FleetEventRow? SelectedEvent
    {
        get => _selectedEvent;
        set => SetProperty(ref _selectedEvent, value);
    }

    public FleetAlertRow? SelectedAlert
    {
        get => _selectedAlert;
        set => SetProperty(ref _selectedAlert, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RefreshCommand.RaiseCanExecuteChanged();
                LoadMoreCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanLoadMore));
                OnPropertyChanged(nameof(ShowsEmpty));
                OnPropertyChanged(nameof(ShowInitialLoading));
            }
        }
    }

    /// <summary>True while fetching an older page so existing rows stay visible instead of showing a full-table overlay (#676).</summary>
    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set
        {
            if (SetProperty(ref _isLoadingMore, value))
            {
                OnPropertyChanged(nameof(ShowInitialLoading));
            }
        }
    }

    /// <summary>Full-table loading overlay shown only for initial loads or filter resets, not Load older.</summary>
    public bool ShowInitialLoading => IsLoading && !IsLoadingMore;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => _errorMessage is not null;

    public bool HasSearchFilter => !string.IsNullOrWhiteSpace(_searchText);

    public bool HasDeviceFilter => _selectedDevice.DeviceId is not null;

    public bool HasTypeFilter => ShowingEventLog && _selectedType != AnyType;

    public bool HasStateFilter => ShowingAlertLog && _selectedState.State is not null;

    public bool HasRangeFilter => _selectedRange.Span is not null;

    /// <summary>Number of filters currently narrowing the visible log (#676).</summary>
    public int ActiveFilterCount =>
        (HasSearchFilter ? 1 : 0)
        + (HasDeviceFilter ? 1 : 0)
        + (HasTypeFilter ? 1 : 0)
        + (HasStateFilter ? 1 : 0)
        + (HasRangeFilter ? 1 : 0);

    public bool HasActiveFilters => ActiveFilterCount > 0;

    /// <summary>Screen-reader summary for the active-filter count badge.</summary>
    public string ActiveFiltersSummary => ActiveFilterCount == 1 ? "1 active filter" : $"{ActiveFilterCount} active filters";

    public bool CanLoadMore => !IsLoading && (ShowingEventLog
        ? _eventsLoaded && !_eventsExhausted && _eventLimit < MaxEntries
        : _alertsLoaded && !_alertsExhausted && _alertLimit < MaxEntries);

    public bool ShowsEmpty => !IsLoading && !HasError && (ShowingEventLog ? Events.Count == 0 && _eventsLoaded : Alerts.Count == 0 && _alertsLoaded);

    public string EmptyText => HasActiveFilters
        ? "Nothing matches these filters."
        : ShowingEventLog ? "No events logged." : "No alerts logged.";

    /// <summary>"Showing 100 events", for the footer.</summary>
    public string CountText => ShowingEventLog
        ? $"{Events.Count} event{(Events.Count == 1 ? string.Empty : "s")}"
        : $"{Alerts.Count} alert log entr{(Alerts.Count == 1 ? "y" : "ies")}";

    /// <summary>The tab has been shown: load once, then catch up if its data is stale.</summary>
    public void Activate()
    {
        _isActive = true;
        if (!(ShowingEventLog ? _eventsLoaded : _alertsLoaded))
        {
            _ = LoadAsync(reset: false);
        }
        else if (AutoUpdate && (ShowingEventLog ? _eventsUpdated : _alertsUpdated) is { } updated
                 && DateTimeOffset.Now - updated >= _autoUpdateTimer.Interval)
        {
            _ = LoadAsync(reset: false, silent: true);
        }

        UpdateTimer();
    }

    /// <summary>Hidden logs don't poll, including while Graylog is selected.</summary>
    public void Deactivate()
    {
        _isActive = false;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (_isActive && AutoUpdate) _autoUpdateTimer.Start();
        else _autoUpdateTimer.Stop();
    }

    private void OnAutoUpdateTick(object? sender, EventArgs e)
    {
        if (_isActive && AutoUpdate) _ = LoadAsync(reset: false, silent: true);
    }

    /// <summary>The device list changed: refresh the Device filter, keeping the choice.</summary>
    public void SetDevices(IReadOnlyList<Device> devices)
    {
        var chosen = _selectedDevice.DeviceId;
        var options = devices
            .Select(d => new LogDeviceOption(d.DeviceId, d.BestName))
            .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .Prepend(AllDevices)
            .ToList();

        MatchInPlace(DeviceOptions, options);

        _selectedDevice = DeviceOptions.FirstOrDefault(o => o.DeviceId == chosen) ?? AllDevices;
        OnPropertyChanged(nameof(SelectedDevice));
        if (_selectedDevice.DeviceId != chosen)
        {
            RaiseFilterStateChanged();
        }
    }

    private void RaiseFilterStateChanged()
    {
        OnPropertyChanged(nameof(HasSearchFilter));
        OnPropertyChanged(nameof(HasDeviceFilter));
        OnPropertyChanged(nameof(HasTypeFilter));
        OnPropertyChanged(nameof(HasStateFilter));
        OnPropertyChanged(nameof(HasRangeFilter));
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ActiveFiltersSummary));
        OnPropertyChanged(nameof(EmptyText));
        ClearFiltersCommand.RaiseCanExecuteChanged();
        ClearSearchCommand.RaiseCanExecuteChanged();
        ClearDeviceFilterCommand.RaiseCanExecuteChanged();
        ClearTypeFilterCommand.RaiseCanExecuteChanged();
        ClearStateFilterCommand.RaiseCanExecuteChanged();
        ClearRangeFilterCommand.RaiseCanExecuteChanged();
    }

    private void FiltersChanged(bool refetchEvents)
    {
        RaiseFilterStateChanged();

        // A type or a search needs a deeper page to find anything rare.
        if (refetchEvents && ShowingEventLog && _eventsLoaded
            && EventLogFeed.FetchLimit(_eventLimit, TypeFilter, SearchFilter) > _events.Count && !_eventsExhausted)
        {
            _ = LoadAsync(reset: false);
            return;
        }

        Rebuild();
    }

    private void ClearFilters()
    {
        _searchText = string.Empty;
        _selectedType = AnyType;
        _selectedState = StateOptions[0];
        _selectedRange = RangeOptions[0];
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(SelectedType));
        OnPropertyChanged(nameof(SelectedState));
        OnPropertyChanged(nameof(SelectedRange));

        if (_selectedDevice.DeviceId is not null)
        {
            SelectedDevice = AllDevices;
        }
        else
        {
            FiltersChanged(refetchEvents: false);
        }
    }

    private string? TypeFilter => _selectedType == AnyType ? null : _selectedType;

    private string? SearchFilter => string.IsNullOrWhiteSpace(_searchText) ? null : _searchText.Trim();

    private async Task LoadMoreAsync()
    {
        if (ShowingEventLog)
        {
            _eventLimit = Math.Min(MaxEntries, _eventLimit + PageSize);
        }
        else
        {
            _alertLimit = Math.Min(MaxEntries, _alertLimit + PageSize);
        }

        await LoadAsync(reset: false, loadingMore: true).ConfigureAwait(true);
    }

    /// <param name="reset">The device changed: start again from one page, for both logs.</param>
    private async Task LoadAsync(bool reset, bool silent = false, bool loadingMore = false)
    {
        // A timer never interrupts or overlaps a user request or an earlier tick.
        if (silent && (IsLoading || _isUpdating)) return;
        if (reset)
        {
            _eventLimit = _alertLimit = PageSize;
            _eventsLoaded = _alertsLoaded = false;
            _expandedAlertIds.Clear();
        }

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var token = cts.Token;
        var events = ShowingEventLog;
        var deviceId = _selectedDevice.DeviceId;

        _isUpdating = silent;
        if (!silent)
        {
            IsLoadingMore = loadingMore;
            IsLoading = true;
            ErrorMessage = null;
        }

        try
        {
            if (events)
            {
                var limit = EventLogFeed.FetchLimit(_eventLimit, TypeFilter, SearchFilter);
                var entries = await _client.Logs.ListEventLogAsync(deviceId, limit, token).ConfigureAwait(true);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _events = entries;
                _eventsExhausted = entries.Count < limit;
                _eventsLoaded = true;
                RefreshTypes();
            }
            else
            {
                if (_rules.Count == 0)
                {
                    _rules = await LoadRulesAsync(token).ConfigureAwait(true);
                }

                var entries = await _client.Logs.ListAlertLogAsync(deviceId, _alertLimit, token).ConfigureAwait(true);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                await LoadRuleConditionFieldsAsync(entries, token).ConfigureAwait(true);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _alerts = entries;
                _alertsExhausted = entries.Count < _alertLimit;
                _alertsLoaded = true;
            }

            Rebuild();
            if (events) _eventsUpdated = DateTimeOffset.Now;
            else _alertsUpdated = DateTimeOffset.Now;
            _updateError = null;
            ErrorMessage = null;
        }
        catch (OperationCanceledException)
        {
            // A newer load replaced this one.
        }
        catch (LibreNmsApiException ex) when (!token.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not load the {Log} for the Logs tab", events ? "event log" : "alert log");
            if (silent) _updateError = ex.ToUserMessage();
            else ErrorMessage = ex.ToUserMessage();
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                IsLoadingMore = false;
                IsLoading = false;
                _isUpdating = false;
                OnPropertyChanged(nameof(LastUpdatedText));
            }

            cts.Dispose();
        }
    }

    /// <summary>Rule names and severities, best effort - a token that can't read rules gets "Rule 12".</summary>
    private async Task<IReadOnlyDictionary<int, AlertRule>> LoadRulesAsync(CancellationToken token)
    {
        try
        {
            var rules = await _client.Rules.ListAsync(token).ConfigureAwait(true);
            return rules.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogDebug(ex, "Could not list alert rules for the alert log");
            return new Dictionary<int, AlertRule>();
        }
    }

    /// <summary>Condition fields per rule so AlertFaultParser surfaces the triggering key value first (#677).</summary>
    private async Task LoadRuleConditionFieldsAsync(IReadOnlyList<AlertLogEntry> entries, CancellationToken token)
    {
        if (_ruleCache is null)
        {
            return;
        }

        foreach (var ruleId in entries.Select(e => e.RuleId).Distinct())
        {
            if (_ruleConditionFields.ContainsKey(ruleId))
            {
                continue;
            }

            try
            {
                _ruleConditionFields[ruleId] = await _ruleCache.GetConditionFieldsAsync(ruleId, token).ConfigureAwait(true);
            }
            catch (LibreNmsApiException ex) when (!token.IsCancellationRequested)
            {
                // Leave failed lookups uncached so a later refresh can retry once the server recovers.
                _logger.LogDebug(ex, "Could not read condition fields for alert rule {RuleId}", ruleId);
            }
        }
    }

    private void OnAlertRowExpandedChanged(int entryId, bool isExpanded)
    {
        if (isExpanded)
        {
            _expandedAlertIds.Add(entryId);
        }
        else
        {
            _expandedAlertIds.Remove(entryId);
        }
    }

    private void RefreshTypes()
    {
        var chosen = _selectedType;
        var types = EventLogFeed.Types(_events).Prepend(AnyType).ToList();
        if (!types.Contains(chosen))
        {
            types.Add(chosen);
        }

        MatchInPlace(TypeOptions, types);

        _selectedType = chosen;
        OnPropertyChanged(nameof(SelectedType));
    }

    /// <summary>
    /// Makes <paramref name="list"/> match <paramref name="wanted"/> by moving,
    /// inserting and removing, never clearing it. Clearing the list a ComboBox
    /// is bound to drops its selection, and raising SelectedItem again for the
    /// same item doesn't bring it back, so the filters showed blank (#298).
    /// </summary>
    internal static void MatchInPlace<T>(ObservableCollection<T> list, IReadOnlyList<T> wanted)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < list.Count && EqualityComparer<T>.Default.Equals(list[i], wanted[i]))
            {
                continue;
            }

            var existing = -1;
            for (var j = i + 1; j < list.Count; j++)
            {
                if (EqualityComparer<T>.Default.Equals(list[j], wanted[i]))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                list.Move(existing, i);
            }
            else
            {
                list.Insert(i, wanted[i]);
            }
        }

        while (list.Count > wanted.Count)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    /// <summary>Applies the filters that narrow what's loaded.</summary>
    private void Rebuild()
    {
        var selectedEventId = SelectedEvent?.Entry.Id;
        var selectedAlertId = SelectedAlert?.Entry.Id;
        var utc = _settings.Current.ServerTimestampsAreUtc;
        var since = _selectedRange.Span is { } span ? DateTime.Now - span : (DateTime?)null;

        Events.Clear();
        var events = EventLogFeed.Filter(_events, TypeFilter, SearchFilter, _eventLimit);
        foreach (var entry in events)
        {
            var local = ServerTime.ToLocal(entry.Timestamp, utc);
            if (since is { } from && (local is null || local < from))
            {
                continue;
            }

            Events.Add(new FleetEventRow(entry, NameOf(entry.DeviceId, entry.SysName, entry.Hostname), local));
        }

        Alerts.Clear();
        var search = SearchFilter;
        var presentAlertIds = new HashSet<int>();
        foreach (var entry in _alerts)
        {
            presentAlertIds.Add(entry.Id);
            if (_selectedState.State is { } state && entry.State != state)
            {
                continue;
            }

            var local = ServerTime.ToLocal(entry.TimeLogged, utc);
            if (since is { } from && (local is null || local < from))
            {
                continue;
            }

            var row = new FleetAlertRow(
                entry,
                NameOf(entry.DeviceId, entry.SysName, entry.Hostname),
                local,
                _rules.GetValueOrDefault(entry.RuleId),
                _ruleConditionFields.GetValueOrDefault(entry.RuleId),
                _expandedAlertIds.Contains(entry.Id),
                OnAlertRowExpandedChanged);
            if (search is not null && !row.MatchesSearch(search))
            {
                continue;
            }

            Alerts.Add(row);
        }

        _expandedAlertIds.IntersectWith(presentAlertIds);

        OnPropertyChanged(nameof(ShowsEmpty));
        SelectedEvent = Events.FirstOrDefault(e => e.Entry.Id == selectedEventId);
        SelectedAlert = Alerts.FirstOrDefault(a => a.Entry.Id == selectedAlertId);
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CanLoadMore));
        LoadMoreCommand.RaiseCanExecuteChanged();
    }

    private string NameOf(int deviceId, string? sysName, string? hostname) =>
        _devices.Get(deviceId)?.BestName
        ?? (string.IsNullOrWhiteSpace(sysName) ? null : sysName)
        ?? (string.IsNullOrWhiteSpace(hostname) ? $"device {deviceId}" : hostname!);

    private void OpenSelected()
    {
        if (ShowingEventLog && SelectedEvent is { } ev)
        {
            _windows.ShowDeviceEventLog(ev.Entry.DeviceId, ev.Entry.Id);
        }
        else if (ShowingAlertLog && SelectedAlert is { } alert)
        {
            _windows.ShowDeviceAlerts(alert.Entry.DeviceId, alert.Entry.Id);
        }
    }
}
