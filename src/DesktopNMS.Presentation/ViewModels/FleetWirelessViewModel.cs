using System.Globalization;
using DesktopNMS.Core.Alerting;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Devices;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>Which devices the Wireless page lists.</summary>
public enum WirelessFilter
{
    All,
    Down,

    /// <summary>Up, with a reading outside the limits LibreNMS has for it.</summary>
    OutsideLimits,
}

/// <summary>
/// Health → Wireless (#130): every controller, access point and radio link
/// with its APs, clients and signal in one table, and everything the chosen
/// one reports beside it. The same readings as the dashboard's Wireless
/// widget and each device's own Wireless section (#55).
/// </summary>
public sealed class FleetWirelessViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _devices;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly IWindowService _windows;
    private readonly ILogger _logger;
    private WirelessReader _reader;

    private string _searchText = string.Empty;
    private WirelessFilter _filter;
    private int _unread;
    private SingleGraphViewModel? _graph;
    private (int DeviceId, string Name)? _graphed;
    private CancellationTokenSource? _graphCts;

    public FleetWirelessViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings, IDeviceCache devices,
        IDeviceGroupMembershipService membership, IWindowService windows, ILogger<FleetWirelessViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _devices = devices;
        _membership = membership;
        _windows = windows;
        _logger = logger;
        _reader = new WirelessReader(client, logger);
        Scope = new DeviceScope(membership, ApplyFilter);

        DevicesView = new FilteredView(Devices)
        {
            Filter = item => item is WirelessDeviceItemViewModel device && Matches(device),
            Sort = FilteredView.ThenBy(
                FilteredView.By<WirelessDeviceItemViewModel, int>(d => d.StateOrder),
                FilteredView.By<WirelessDeviceItemViewModel, double>(d => d.Clients ?? -1, descending: true),
                FilteredView.By<WirelessDeviceItemViewModel, string>(d => d.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };

        Selection = new KeptSelection<WirelessDeviceItemViewModel>(DevicesView, d => d.DeviceId, OnSelectedChanged);

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is WirelessDeviceItemViewModel device)
            {
                _windows.ShowDeviceDetail(device.DeviceId);
            }
        });
        OpenWirelessCommand = new RelayCommand(parameter =>
        {
            if ((parameter as WirelessDeviceItemViewModel ?? Selected) is { } device)
            {
                _windows.ShowDeviceWireless(device.DeviceId);
            }
        });
        OpenGraphCommand = new RelayCommand(() => _windows.ShowDeviceGraph(Selected!.DeviceId, Selected.GraphName), () => Selected is not null);
        Csv = new CsvExport("wireless", ["State", "Device", "Location", "APs", "Clients", "Signal (dBm)"],
            () => DevicesView.OfItems<WirelessDeviceItemViewModel>().Select(d => CsvExport.Row(d.StateText, d.Name, d.Location,
                Number(d.Aps), Number(d.Clients), Number(d.Signal))));

        _membership.Changed += OnMembershipChanged;
    }

    public BatchObservableCollection<WirelessDeviceItemViewModel> Devices { get; } = new();

    /// <summary>Down devices first, then those outside their limits, then the ones with most clients.</summary>
    public FilteredView DevicesView { get; }

    public DeviceScope Scope { get; }

    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    /// <summary>Opens a device's own Wireless section: the row it's given, or else the chosen one.</summary>
    public RelayCommand OpenWirelessCommand { get; }

    /// <summary>Opens the graph beside the table full size, where its legend says which line is which.</summary>
    public RelayCommand OpenGraphCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public WirelessFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                OnPropertyChanged(nameof(ShowsAll));
                OnPropertyChanged(nameof(ShowsDown));
                OnPropertyChanged(nameof(ShowsOutsideLimits));
                ApplyFilter();
            }
        }
    }

    public bool ShowsAll => _filter == WirelessFilter.All;

    public bool ShowsDown => _filter == WirelessFilter.Down;

    public bool ShowsOutsideLimits => _filter == WirelessFilter.OutsideLimits;

    // Counted within the group and location, so each chip says how many rows it would show.
    public int AllCount => InScope.Count();

    public int DownCount => InScope.Count(d => d.State == WirelessFilter.Down);

    public int OutsideLimitsCount => InScope.Count(d => d.State == WirelessFilter.OutsideLimits);

    public bool HasAnyFilterApplied => _filter != WirelessFilter.All || Scope.IsActive || !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>The device whose readings the side pane shows.</summary>
    public WirelessDeviceItemViewModel? Selected
    {
        get => Selection.Chosen;
        set => Selection.Chosen = value;
    }

    /// <summary>What the grid's selection binds to.</summary>
    public KeptSelection<WirelessDeviceItemViewModel> Selection { get; }

    public bool HasSelection => Selected is not null;

    /// <summary>The chosen device's clients over the last day, or its first other reading when it doesn't count them.</summary>
    public SingleGraphViewModel? Graph
    {
        get => _graph;
        private set => SetProperty(ref _graph, value);
    }

    /// <summary>"4 wireless devices · 29 APs · 167 clients · 1 down · 1 outside its limits": the whole network, whatever the filters.</summary>
    public string SummaryText
    {
        get
        {
            if (Devices.Count == 0)
            {
                return "Access points, controllers and radio links, with their clients and signal";
            }

            var parts = new List<string> { Devices.Count == 1 ? "1 wireless device" : $"{Devices.Count:N0} wireless devices" };
            Add(Total(d => d.Aps), "AP", "APs");
            Add(Total(d => d.Clients), "client", "clients");
            parts.Add($"{Devices.Count(d => d.State == WirelessFilter.Down):N0} down");
            var outside = Devices.Count(d => d.State == WirelessFilter.OutsideLimits);
            parts.Add(outside == 1 ? "1 outside its limits" : $"{outside:N0} outside their limits");
            if (_unread > 0)
            {
                parts.Add($"{_unread:N0} couldn't be read");
            }

            return string.Join(" · ", parts);

            void Add(double? total, string one, string many)
            {
                if (total is { } count)
                {
                    parts.Add($"{count:N0} {(count == 1 ? one : many)}");
                }
            }
        }
    }

    /// <summary>Why the totals can be higher than the number of people: each device's own count is all LibreNMS has.</summary>
    public string? SummaryToolTip => Devices.Count(d => d.Clients is not null || d.Aps is not null) > 1
        ? "Adds up what each device reports. An access point or client is counted twice when both a controller and an access point, or two controllers, report it."
        : null;

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => LoadState.IsLoading || Devices.Count == 0 ? string.Empty
        : DevicesView.Count == Devices.Count ? $"{Devices.Count:N0} shown"
        : $"{DevicesView.Count:N0} of {Devices.Count:N0} shown";

    protected override bool HasRows => Devices.Count > 0;

    private IEnumerable<WirelessDeviceItemViewModel> InScope => Devices.Where(d => Scope.Includes(d.DeviceId, d.Location));

    public override void Dispose()
    {
        _membership.Changed -= OnMembershipChanged;
        CancelGraph();
        base.Dispose();
    }

    protected override async Task<Action> FetchAsync()
    {
        var reader = _reader;

        // Read afresh: the app's own copy can be minutes old, and wouldn't say a device has just gone down.
        var fleet = await _client.Devices.ListAsync().ConfigureAwait(true);
        var result = await reader.ReadAsync(fleet).ConfigureAwait(true);
        var style = Settings.Current.DeviceNameStyle;
        if (result.Error is { } error)
        {
            // Leaving the server cleared its rows, so any here are this one's.
            var unread = Unread(result.Unread, style).ToDictionary(d => d.DeviceId);
            var kept = Devices.Select(d => unread.GetValueOrDefault(d.DeviceId, d)).ToList();
            Selection.Keep(() => Devices.ReplaceAll(kept), Devices);
            throw error;
        }

        var items = result.Devices.Select(d => new WirelessDeviceItemViewModel(d.Device, d.Readings, style)).ToList();
        return () =>
        {
            _devices.UpdateFrom(fleet);
            _unread = result.Unread.Count;

            // One that didn't answer this time keeps its last readings, rather than vanish with its clients.
            items.AddRange(Unread(result.Unread, style));
            Scope.Sync(fleet);
            Selection.Keep(() => Devices.ReplaceAll(items), Devices);
        };
    }

    /// <summary>The rows shown for devices that didn't answer this time, now marked as such.</summary>
    private List<WirelessDeviceItemViewModel> Unread(IReadOnlyList<Device> devices, DeviceNameStyle style)
    {
        var shown = Devices.ToDictionary(d => d.DeviceId);
        return devices.Where(d => shown.ContainsKey(d.DeviceId))
            .Select(d => new WirelessDeviceItemViewModel(d, shown[d.DeviceId].Readings, style, isUnread: true))
            .ToList();
    }

    protected override void Clear()
    {
        // A new one rather than Forget: a refresh of the old server still running keeps the one it has.
        _reader = new WirelessReader(_client, _logger);
        _unread = 0;
        Devices.Clear();
        Selected = null;
        ClearFilters();
    }

    protected override void CompleteLoadState() => LoadState.CompleteLoad(Devices.Count, DevicesView.Count);

    protected override void RaiseCounts()
    {
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SummaryToolTip));
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(DownCount));
        OnPropertyChanged(nameof(OutsideLimitsCount));
        OnPropertyChanged(nameof(HasAnyFilterApplied));
    }

    private static string? Number(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture);

    private double? Total(Func<WirelessDeviceItemViewModel, double?> of)
    {
        var values = Devices.Select(of).OfType<double>().ToList();
        return values.Count > 0 ? values.Sum() : null;
    }

    private void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
        Filter = WirelessFilter.All;
    }

    /// <summary>Drawn again with each refresh. The old picture stays up meanwhile when it's of the same thing.</summary>
    private void ShowGraph()
    {
        CancelGraph();
        if (Selected is not { } device)
        {
            _graphed = null;
            Graph = null;
            return;
        }

        if (_graph is null || _graphed != (device.DeviceId, device.GraphName))
        {
            _graphed = (device.DeviceId, device.GraphName);
            Graph = new SingleGraphViewModel(device.DeviceId, device.GraphName, GraphTimeRange.LastDay, width: 246, height: 140, _client, _logger);
        }

        _graphCts = new CancellationTokenSource();
        _ = _graph!.LoadAsync(_graphCts.Token);
    }

    private void CancelGraph()
    {
        _graphCts?.Cancel();
        _graphCts?.Dispose();
        _graphCts = null;
    }

    private void OnMembershipChanged(object? sender, EventArgs e)
    {
        Scope.Sync(_devices.All);
        ApplyFilter();
    }

    private void OnSelectedChanged()
    {
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasSelection));
        OpenGraphCommand.RaiseCanExecuteChanged();
        ShowGraph();
    }

    private void ApplyFilter()
    {
        Selection.Keep(DevicesView.Refresh, Devices);

        // Before the first load finishes the table is still loading, not empty.
        if (HasRows)
        {
            LoadState.UpdateVisibleCount(DevicesView.Count);
        }

        RaiseCounts();
    }

    private bool Matches(WirelessDeviceItemViewModel device) =>
        (_filter == WirelessFilter.All || device.State == _filter)
        && Scope.Includes(device.DeviceId, device.Location)
        && (string.IsNullOrWhiteSpace(_searchText) || device.Matches(_searchText.Trim()));
}

/// <summary>One device on the Wireless page, as it was at the last refresh.</summary>
public sealed class WirelessDeviceItemViewModel
{
    private const string None = "–";

    private readonly Device _device;
    private readonly WirelessControllerSummary _summary;
    private readonly WirelessSensor? _signal;

    public WirelessDeviceItemViewModel(Device device, IReadOnlyList<WirelessSensor> readings, DeviceNameStyle style, bool isUnread = false)
    {
        _device = device;
        Readings = readings;
        IsUnread = isUnread && device.Status;
        _summary = WirelessFleet.Summarise(device.DeviceId, readings);
        _signal = WeakestSignal(readings);
        Name = style.Resolve(device, device.Hostname);
        Classes = WirelessClassViewModel.Group(readings);
        State = !device.Status ? WirelessFilter.Down
            : IsUnread ? WirelessFilter.All
            : _summary.Severity is AlertSeverity.Critical or AlertSeverity.Warning ? WirelessFilter.OutsideLimits
            : WirelessFilter.All;
        StateText = State switch
        {
            WirelessFilter.Down => "Down",
            WirelessFilter.OutsideLimits => LimitText(readings.Where(r => WirelessFleet.Evaluate(r) == _summary.Severity)),
            _ => IsUnread ? "Not read" : "Up",
        };
    }

    public int DeviceId => _device.DeviceId;

    public IReadOnlyList<WirelessSensor> Readings { get; }

    /// <summary>It's up, but its readings are from an earlier refresh as this one couldn't get them.</summary>
    public bool IsUnread { get; }

    public string Name { get; }

    public string? Hostname => _device.Hostname;

    public string? Location => _device.Location?.Trim();

    /// <summary>"AP-515 · Office, Leeds".</summary>
    public string DetailText => string.Join(" · ", new[] { _device.Hardware?.Trim(), Location }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>Which chip lists it besides All; <see cref="WirelessFilter.All"/> when nothing is wrong.</summary>
    public WirelessFilter State { get; }

    /// <summary>"Down", "Below limit", "Up", or "Not read" when its readings are from an earlier refresh.</summary>
    public string StateText { get; }

    public bool IsDown => State == WirelessFilter.Down;

    public bool IsUp => State == WirelessFilter.All && !IsUnread;

    public bool IsOutsideLimits => State == WirelessFilter.OutsideLimits;

    /// <summary>Red for down and for past an alert limit; amber for past a warning one.</summary>
    public bool IsCritical => IsDown || (IsOutsideLimits && _summary.Severity == AlertSeverity.Critical);

    public bool IsWarning => IsOutsideLimits && !IsCritical;

    public int StateOrder => IsDown ? 0 : IsCritical ? 1 : IsWarning || IsUnread ? 2 : 3;

    public double? Aps => _summary.ApCount;

    public string ApsText => Aps is null ? None : WirelessSensorClasses.Format(WirelessSensorClasses.ApCount, Aps);

    public double? Clients => _summary.Clients;

    public string ClientsText => Clients is null ? None : WirelessSensorClasses.Format(WirelessSensorClasses.Clients, Clients);

    /// <summary>The weakest signal it reports, as that is the one in trouble.</summary>
    public double? Signal => _signal?.Current;

    public string SignalText => _signal is null ? None : WirelessSensorClasses.Format(_signal.SensorClass, _signal.Current);

    public string SignalToolTip => _signal is null ? "No signal reading"
        : string.IsNullOrWhiteSpace(_signal.Description) ? "The weakest signal it reports"
        : $"The weakest signal it reports: {_signal.Description.Trim()}";

    public IReadOnlyList<WirelessClassViewModel> Classes { get; }

    private WirelessClassViewModel GraphedClass => Classes.FirstOrDefault(c => c.SensorClass == WirelessSensorClasses.Clients) ?? Classes[0];

    public string GraphName => GraphedClass.GraphName;

    public string GraphTitle => $"{GraphedClass.Name}, last 24 hours";

    public string OpenName => $"Open {Name}";

    public bool Matches(string search) =>
        Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (Hostname?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
        || DetailText.Contains(search, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// LibreNMS files both what a radio receives and what it sends under
    /// "power" on some devices. Only a received level is a signal: it's always
    /// below 0 dBm, and one that is sent usually says so.
    /// </summary>
    private static WirelessSensor? WeakestSignal(IReadOnlyList<WirelessSensor> readings)
    {
        foreach (var sensorClass in new[] { "rssi", "rsrp", "power" })
        {
            var weakest = readings.Where(r => r.HasClass(sensorClass) && r.Current < 0 && !IsSent(r.Description)).MinBy(r => r.Current);
            if (weakest is not null)
            {
                return weakest;
            }
        }

        return null;
    }

    private static bool IsSent(string? description) =>
        description is not null && (description.Contains("tx", StringComparison.OrdinalIgnoreCase) || description.Contains("transmit", StringComparison.OrdinalIgnoreCase));

    private static string LimitText(IEnumerable<WirelessSensor> readings)
    {
        var below = readings.Select(r => r.Current < (r.LimitLowWarn ?? r.LimitLow) || r.Current < r.LimitLow).Distinct().ToList();
        return below.Count != 1 ? "Outside limits" : below[0] ? "Below limit" : "Above limit";
    }
}
