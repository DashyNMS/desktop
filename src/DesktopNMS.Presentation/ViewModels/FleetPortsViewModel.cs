using System.Diagnostics;
using System.Globalization;
using DesktopNMS.Core.Api;
using DesktopNMS.Core.Configuration;
using DesktopNMS.Core.Models;
using DesktopNMS.Core.Topology;
using DesktopNMS.Core.Services;
using DesktopNMS.Infrastructure;
using DesktopNMS.Services;
using Microsoft.Extensions.Logging;

namespace DesktopNMS.ViewModels;

/// <summary>
/// Ports → All ports (#129): every port on every device in one table, with its
/// status, traffic and errors, so "which ports are erroring, down or busy
/// right now" takes one look rather than a visit to each device. The chosen
/// port's graphs show underneath.
/// </summary>
public sealed class FleetPortsViewModel : RefreshingPageViewModel
{
    private readonly ILibreNmsClient _client;
    private readonly IDeviceCache _devices;
    private readonly IDeviceGroupMembershipService _membership;
    private readonly IWindowService _windows;
    private readonly IFleetLinks _links;
    private readonly ILogger _logger;
    private readonly PortDescriptionEdits _edits = new();

    private string _searchText = string.Empty;

    /// <summary>The shared links are kept for a while, so after a change of server they could still be the old one's.</summary>
    private bool _linksAreOld;

    public FleetPortsViewModel(ILibreNmsClient client, ISessionService session, ISettingsStore settings, IDeviceCache devices,
        IDeviceGroupMembershipService membership, IWindowService windows, IFleetLinks links, ILogger<FleetPortsViewModel> logger)
        : base(session, settings, logger)
    {
        _client = client;
        _devices = devices;
        _membership = membership;
        _windows = windows;
        _links = links;
        _logger = logger;
        Scope = new DeviceScope(membership, ApplyFilter);
        States = new PortStateFilter(ApplyFilter);

        PortsView = new FilteredView(Ports)
        {
            Filter = item => item is FleetPortItemViewModel port && Matches(port),
            Sort = FilteredView.ThenBy(
                FilteredView.By<FleetPortItemViewModel, int>(p => p.StatusOrder),
                FilteredView.By<FleetPortItemViewModel, double>(p => p.BusiestBps ?? -1, descending: true),
                FilteredView.By<FleetPortItemViewModel, string>(p => p.DeviceName, comparer: StringComparer.CurrentCultureIgnoreCase),
                FilteredView.By<FleetPortItemViewModel, string>(p => p.Name, comparer: StringComparer.CurrentCultureIgnoreCase)),
        };

        Selection = new KeptSelection<FleetPortItemViewModel>(PortsView, p => p.PortId, OnSelectedChanged);

        PortGraphs = new PortGraphsPanelViewModel(client, settings, logger);
        PortGraphs.OpenRequested += (_, request) =>
        {
            // From a window explored to under the table, the device shows the same one (#749).
            if (PortGraphs.TimeRange.IsExplored)
            {
                _windows.ShowDevicePortGraph(request.DeviceId, request.IfName, request.GraphType, PortGraphs.TimeRange.ToFixedRange());
            }
            else
            {
                _windows.ShowDevicePortGraph(request.DeviceId, request.IfName, request.GraphType);
            }
        };
        PortGraphs.EditDescriptionRequested += (_, portId) => EditDescription(portId);
        PortGraphs.AddToDashboardRequested += (_, request) => _windows.AddPortGraphToDashboard(request.DeviceId, request.IfName, request.GraphType, request.Title);

        ClearFiltersCommand = new RelayCommand(ClearFilters);
        OpenDeviceCommand = new RelayCommand(parameter =>
        {
            if (parameter is FleetPortItemViewModel port)
            {
                _windows.ShowDeviceDetail(port.DeviceId);
            }
        });
        OpenPortCommand = new RelayCommand(parameter =>
        {
            if (parameter is FleetPortItemViewModel port)
            {
                _windows.ShowDevicePort(port.DeviceId, port.PortId);
            }
        });
        OpenNeighbourCommand = new RelayCommand(parameter =>
        {
            if (parameter is FleetPortItemViewModel { Neighbour: { } neighbour })
            {
                _windows.ShowNeighbour(neighbour);
            }
        });
        Csv = new CsvExport("ports", ["Status", "Device", "Port", "Description", "Connected to", "Speed (bps)", "In (bps)", "Out (bps)", "Used (%)", "Errors in (/s)", "Errors out (/s)", "Location"],
            () => PortsView.OfItems<FleetPortItemViewModel>().Select(p => CsvExport.Row(p.StatusText, p.DeviceName, p.Name, p.Description, p.ConnectedNames,
                p.SpeedBps, Number(p.InBps), Number(p.OutBps), Number(p.UsedPercent), Number(p.ErrorsIn), Number(p.ErrorsOut), p.Location)));

        _membership.Changed += OnMembershipChanged;
    }

    public BatchObservableCollection<FleetPortItemViewModel> Ports { get; } = new();

    /// <summary>Ports with errors first, then down ones, then the busiest.</summary>
    public FilteredView PortsView { get; }

    public DeviceScope Scope { get; }

    public PortStateFilter States { get; }

    /// <summary>The chosen port's graphs, as under the Neighbours table.</summary>
    public PortGraphsPanelViewModel PortGraphs { get; }

    public CsvExport Csv { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public RelayCommand OpenDeviceCommand { get; }

    public RelayCommand OpenPortCommand { get; }

    /// <summary>A port's "Connected to" link: that neighbour on the Neighbours page.</summary>
    public RelayCommand OpenNeighbourCommand { get; }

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

    public bool HasAnyFilterApplied => States.Selected != PortStateChoice.All || Scope.IsActive || !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>The port whose graphs show. A search that hides its row leaves them up until another is chosen.</summary>
    public FleetPortItemViewModel? Selected
    {
        get => Selection.Chosen;
        set => Selection.Chosen = value;
    }

    /// <summary>What the grid's selection binds to.</summary>
    public KeptSelection<FleetPortItemViewModel> Selection { get; }

    /// <summary>"98 ports on 24 devices · 77 up · 19 down · 1 with errors": the whole network, whatever the filters.</summary>
    public string SummaryText
    {
        get
        {
            if (Ports.Count == 0)
            {
                return "Status, traffic and errors on every device's ports";
            }

            var devices = Ports.Select(p => p.DeviceId).Distinct().Count();
            var parts = new List<string>
            {
                $"{PortStateFilter.Ports(Ports.Count)} on {DependencyText.Devices(devices)}",
                $"{Ports.Count(p => p.Condition == PortCondition.Up):N0} up",
                $"{Ports.Count(p => p.Condition == PortCondition.Down):N0} down",
                $"{Ports.Count(p => p.Condition == PortCondition.Errored):N0} with errors",
            };
            if (Ports.Count(p => p.Condition is PortCondition.ShutDown or PortCondition.NotMonitored or PortCondition.Unknown) is > 0 and var other)
            {
                parts.Add($"{other:N0} other");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Left-hand text of the main window's status bar.</summary>
    public string StatusBarText => LoadState.IsLoading || Ports.Count == 0 ? string.Empty
        : PortsView.Count == Ports.Count ? $"{Ports.Count:N0} shown"
        : $"{PortsView.Count:N0} of {Ports.Count:N0} shown";

    protected override bool HasRows => Ports.Count > 0;

    public override void Dispose()
    {
        _membership.Changed -= OnMembershipChanged;
        base.Dispose();
    }

    protected override async Task<Action> FetchAsync()
    {
        var started = Stopwatch.GetTimestamp();
        var ports = _client.Ports.ListAllStatusAsync();

        // The ports only carry a device's id; the device list has its name, location and whether it's up.
        // Read afresh, as the app's own copy can be minutes old and a port is only as up as its device.
        var devices = _client.Devices.ListAsync();
        var neighbours = ReadNeighboursAsync();
        await Task.WhenAll(ports, devices, neighbours).ConfigureAwait(true);

        var known = devices.Result.ToDictionary(d => d.DeviceId);
        var style = Settings.Current.DeviceNameStyle;
        var items = ports.Result.Where(p => !p.Deleted)
            .Select(p => new FleetPortItemViewModel(p, known.GetValueOrDefault(p.DeviceId), style, neighbours.Result?[p.PortId].ToList()))
            .ToList();

        return () =>
        {
            _edits.ApplyTo(ports.Result, started);
            _devices.UpdateFrom(devices.Result);
            Scope.Sync(devices.Result);
            Selection.Keep(() => Ports.ReplaceAll(items), Ports);
        };
    }

    /// <summary>What each port is connected to, or null if that couldn't be read: the ports are worth showing without it.</summary>
    private async Task<ILookup<int, Neighbour>?> ReadNeighboursAsync()
    {
        try
        {
            var links = await _links.GetAsync(refresh: _linksAreOld).ConfigureAwait(true);
            _linksAreOld = false;
            return Neighbours.FromLinks(links).ToLookup(n => n.SwitchPortId);
        }
        catch (LibreNmsApiException ex)
        {
            _logger.LogWarning(ex, "Could not load what ports are connected to");
            return null;
        }
    }

    protected override void Clear()
    {
        _linksAreOld = true;
        Ports.Clear();
        Selected = null;
        ClearFilters();
    }

    protected override void CompleteLoadState() => LoadState.CompleteLoad(Ports.Count, PortsView.Count);

    protected override void RaiseCounts()
    {
        States.Count(Ports.Where(p => Scope.Includes(p.DeviceId, p.Location)).Select(p => p.Condition).ToList());
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StatusBarText));
        OnPropertyChanged(nameof(HasAnyFilterApplied));
    }

    private static string? Number(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture);

    private void ClearFilters()
    {
        SearchText = string.Empty;
        Scope.Reset();
        States.ShowAll();
    }

    private void OnSelectedChanged()
    {
        OnPropertyChanged(nameof(Selected));
        if (Selected is { } port)
        {
            PortGraphs.Show(port.DeviceId, port.IfName, port.Name, Subtitle(port),
                "LibreNMS has no name for this port, so it can't draw its graphs.", port.PortId, port.NoCurrentValues, port);
        }
        else
        {
            PortGraphs.Clear();
        }
    }

    private static string Subtitle(FleetPortItemViewModel port)
        => $" on {port.DeviceName}" + (port.Description.Length > 0 ? $" · {port.Description}" : string.Empty);

    /// <summary>Changes the chosen port's description, then shows it without reading every port again (#839).</summary>
    private void EditDescription(int portId)
    {
        if (Selected is not { } port || port.PortId != portId
            || _windows.ShowEditPortDescriptionDialog(portId, port.Name, port.DeviceName) is not { } edit)
        {
            return;
        }

        _edits.Add(portId, edit);

        // A refresh may have replaced the row while the dialog was open.
        if (Ports.FirstOrDefault(p => p.PortId == portId) is { } current)
        {
            current.SetDescription(edit.Text);
            if (Selected?.PortId == portId)
            {
                PortGraphs.Subtitle = Subtitle(current);
            }

            // The search looks at descriptions.
            ApplyFilter();
        }
    }

    private void OnMembershipChanged(object? sender, EventArgs e)
    {
        Scope.Sync(_devices.All);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Selection.Keep(PortsView.Refresh, Ports);

        // Before the first load finishes the table is still loading, not empty.
        if (HasRows)
        {
            LoadState.UpdateVisibleCount(PortsView.Count);
        }

        RaiseCounts();
    }

    private bool Matches(FleetPortItemViewModel port) =>
        States.Matches(port.Condition)
        && Scope.Includes(port.DeviceId, port.Location)
        && (string.IsNullOrWhiteSpace(_searchText) || port.Matches(_searchText.Trim()));
}

/// <summary>One port in the network-wide table, as it was at the last refresh.</summary>
public sealed class FleetPortItemViewModel : ObservableObject
{
    internal const string None = "–";

    private readonly Port _port;
    private readonly Device? _device;
    private readonly PortStatus _status;
    private readonly bool _isDeviceDown;
    private readonly IReadOnlyList<Neighbour> _neighbours;
    private readonly bool _isNeighbourGone;
    private readonly bool _areNeighboursUnknown;

    /// <param name="device">The port's device, or null when it isn't in the app's list yet.</param>
    /// <param name="neighbours">What LibreNMS has seen on the port over LLDP or CDP, or null when that couldn't be read.</param>
    public FleetPortItemViewModel(Port port, Device? device, DeviceNameStyle style, IReadOnlyList<Neighbour>? neighbours)
    {
        // What was there before is worth knowing on a port with nothing on it now, and only noise otherwise.
        var current = neighbours?.Where(n => n.Active).ToList() ?? [];
        _isNeighbourGone = current.Count == 0;
        _areNeighboursUnknown = neighbours is null;
        _neighbours = current.Count > 0 ? current : neighbours ?? [];
        _port = port;
        _device = device;
        DeviceName = device is null ? $"Device {port.DeviceId}" : style.Resolve(device, device.Hostname);
        var status = PortStatus.Of(port);

        // LibreNMS keeps what it last read of a device that has stopped answering, or that it no
        // longer polls, so a port there would go on being up and busy.
        if (device is { Disabled: true })
        {
            status = status with { Condition = PortCondition.NotMonitored };
        }
        else if (device is { Status: false } && status.Condition is not (PortCondition.ShutDown or PortCondition.NotMonitored))
        {
            _isDeviceDown = true;
            status = status with { Condition = PortCondition.Down };
        }

        _status = status;
    }

    public int PortId => _port.PortId;

    public int DeviceId => _port.DeviceId;

    public string DeviceName { get; }

    public string? DeviceToolTip => _device?.Hostname;

    public string? Location => _device?.Location?.Trim();

    /// <summary>What LibreNMS's graphs know the port by.</summary>
    public string? IfName => _port.IfName;

    /// <summary>The short name ("Gi1/0/48") where there is one: the table is mostly names, and the long one is in the tooltip.</summary>
    public string Name => string.IsNullOrWhiteSpace(_port.IfName) ? _port.DisplayName : _port.IfName;

    public string NameToolTip => _port.DisplayName;

    /// <summary>The description set on the device, unless it only repeats the port's name.</summary>
    public string Description => _port.IfAlias?.Trim() is { Length: > 0 } alias
        && !string.Equals(alias, Name, StringComparison.OrdinalIgnoreCase) && !string.Equals(alias, _port.DisplayName, StringComparison.OrdinalIgnoreCase) ? alias : string.Empty;

    /// <summary>Shows a description that was just changed in LibreNMS, or null for one that was cleared (#839).</summary>
    public void SetDescription(string? description)
    {
        _port.IfAlias = description;
        OnPropertyChanged(nameof(Description));
    }

    /// <summary>What the "Connected to" link opens: the only neighbour, or the first of several.</summary>
    public Neighbour? Neighbour => _neighbours.Count > 0 ? _neighbours[0] : null;

    public bool HasNeighbour => Neighbour is not null;

    /// <summary>"dist-sw-01", "dist-sw-01 +2" or "Was dist-sw-01"; empty when LibreNMS has seen nothing there.</summary>
    public string ConnectedText => Neighbour is not { } first ? string.Empty
        : (_isNeighbourGone ? "Was " : string.Empty) + first.Name + (_neighbours.Count > 1 ? $" +{_neighbours.Count - 1}" : string.Empty);

    /// <summary>In place of the link when the neighbours couldn't be read, so an empty cell always means there are none.</summary>
    public string ConnectedNote => _areNeighboursUnknown ? "Unknown" : string.Empty;

    public string? ConnectedNoteToolTip => _areNeighboursUnknown ? "DashyNMS couldn't read what ports are connected to" : null;

    /// <summary>Every neighbour on the port, one to a line, with the port it announces.</summary>
    public string? ConnectedToolTip => _neighbours.Count == 0 ? null
        : (_isNeighbourGone ? "LibreNMS no longer sees this here:\n" : string.Empty)
            + string.Join('\n', _neighbours.Select(n => string.IsNullOrWhiteSpace(n.RemotePort) ? n.Name : $"{n.Name} · {n.RemotePort}"));

    /// <summary>Every neighbour's name, for an export: only ones LibreNMS still sees.</summary>
    public string ConnectedNames => _areNeighboursUnknown ? ConnectedNote : _isNeighbourGone ? string.Empty : string.Join("; ", _neighbours.Select(n => n.Name));

    public string OpenNeighbourName => $"{(_isNeighbourGone ? "No longer connected to" : "Connected to")} {string.Join(", ", _neighbours.Select(n => n.Name))}, open in Neighbours";

    public PortCondition Condition => _status.Condition;

    public string StatusText => _isDeviceDown ? "Device down"
        : Condition == PortCondition.Up ? "Up"
        : _status.Label;

    /// <summary>What the status leaves unsaid; null when it says it all.</summary>
    public string? StatusToolTip => _isDeviceDown ? "The device isn't answering LibreNMS, so nothing is known about its ports"
        : _device is { Disabled: true } ? "LibreNMS doesn't poll this device"
        : Condition switch
        {
            PortCondition.Up when !_status.ErrorsKnown => "LibreNMS has no error readings for this port",
            PortCondition.ShutDown => "Switched off in the device's configuration",
            PortCondition.NotMonitored => "LibreNMS is set to ignore this port or not to poll it",
            _ => null,
        };

    /// <summary>Errors, down, up, then the rest. A device that is down comes after ports that are down alone: it's one fault, however many ports it has.</summary>
    public int StatusOrder => (_status.Rank * 2) + (_isDeviceDown ? 1 : 0);

    public bool IsUp => _status.Tone == AlertSeverity.Ok;

    public bool IsErrored => _status.Tone == AlertSeverity.Critical;

    public bool IsDown => _status.Tone == AlertSeverity.Warning;

    /// <summary>Why the values under its graphs aren't shown: LibreNMS would give the last ones it read as if they were current.</summary>
    public string? NoCurrentValues => _device is { Disabled: true } || Condition == PortCondition.NotMonitored ? "LibreNMS isn't monitoring this port."
        : _device is { Status: false } ? "The device is down, so there are no current values."
        : null;

    private bool IsPolled => _device is not { Status: false } && Condition is not PortCondition.NotMonitored;

    private bool HasTraffic => IsPolled && _port.IsUp;

    public long? SpeedBps => _port.IfSpeed is > 0 ? _port.IfSpeed : null;

    public string SpeedText => Rate(SpeedBps);

    public double? InBps => HasTraffic ? Bits(_port.IfInOctetsRate) : null;

    public string InText => Rate(InBps);

    public double? OutBps => HasTraffic ? Bits(_port.IfOutOctetsRate) : null;

    public string OutText => Rate(OutBps);

    /// <summary>The busier direction, which is the one that fills a link.</summary>
    public double? BusiestBps => InBps is { } rateIn && OutBps is { } rateOut ? Math.Max(rateIn, rateOut) : InBps ?? OutBps;

    public double? UsedPercent => BusiestBps is { } busiest && SpeedBps is { } speed ? busiest / speed * 100 : null;

    public string UsedText => UsedPercent is not { } used ? None
        : used is > 0 and < 0.1 ? "<0.1%"
        : used.ToString(used < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + "%";

    public double? ErrorsIn => IsPolled ? Valid(_port.IfInErrorsRate) : null;

    public double? ErrorsOut => IsPolled ? Valid(_port.IfOutErrorsRate) : null;

    public double? ErrorsPerSecond => ErrorsIn is null && ErrorsOut is null ? null : (ErrorsIn ?? 0) + (ErrorsOut ?? 0);

    /// <summary>The share is of the port's speed, whose own column starts hidden.</summary>
    public string UsedToolTip => SpeedBps is null ? "LibreNMS has no speed for this port" : $"Of {SpeedText}";

    public string ErrorsText => PerSecond(ErrorsPerSecond);

    public string ErrorsToolTip => ErrorsPerSecond is null ? "No error readings" : $"In {PerSecond(ErrorsIn)}, out {PerSecond(ErrorsOut)}";

    public string OpenDeviceName => $"Open {DeviceName}";

    public string OpenPortName => $"Open port {Name} on {DeviceName}";

    public string RemoveName => $"Remove {Name} on {DeviceName} from the group";

    public bool Matches(string search) =>
        DeviceName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (_device?.Hostname?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
        || Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || _port.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(search, StringComparison.OrdinalIgnoreCase)
        || _neighbours.Any(n => n.Name.Contains(search, StringComparison.OrdinalIgnoreCase));

    private static double? Valid(double? value) => value is { } v && double.IsFinite(v) && v >= 0 ? v : null;

    private static double? Bits(double? octets) => Valid(octets) * 8;

    /// <summary>"556 Mbps", "4.21 Gbps": three figures, so a column of them reads down at a glance.</summary>
    internal static string Rate(double? bps)
    {
        if (bps is not { } value)
        {
            return None;
        }

        string[] units = ["bps", "kbps", "Mbps", "Gbps", "Tbps"];
        var unit = 0;
        while (value >= 999.5 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        var format = unit == 0 || value >= 99.95 ? "0" : value >= 9.995 ? "0.#" : "0.##";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + units[unit];
    }

    internal static string PerSecond(double? value) => value switch
    {
        null => None,
        0 => "0",
        < 0.1 => "<0.1/s",
        < 10 => value.Value.ToString("0.#", CultureInfo.CurrentCulture) + "/s",
        _ => value.Value.ToString("N0", CultureInfo.CurrentCulture) + "/s",
    };
}
